using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TelemetryServer;

/// <summary>
/// Acompanha os logs .jsonl do Claude Code lendo só o que foi acrescentado desde a última passada.
/// <para>
/// O log repete a mesma resposta em várias linhas (uma por bloco de conteúdo), todas com o mesmo <c>usage</c>.
/// Por isso as entradas são indexadas por mensagem + requisição, senão tokens e custo sairiam multiplicados.
/// </para>
/// </summary>
public sealed class ClaudeLogService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Horizon = TimeSpan.FromHours(24);

    private const int HistoryDays = 30;
    private const int WeekDays = 7;

    // O histórico passa de 1 GB: é lido aos poucos, para não atrasar os números da sessão atual.
    private static readonly TimeSpan HistoryBudget = TimeSpan.FromSeconds(1);

    // Com várias sessões abertas, evita que o painel fique alternando entre elas a cada segundo.
    private static readonly TimeSpan SessionStickiness = TimeSpan.FromSeconds(30);

    private readonly ClaudeOptions _options;
    private readonly ILogger<ClaudeLogService> _logger;
    private readonly string _root;
    private readonly Dictionary<string, LogFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _unpricedModels = [];
    private string? _currentSession;
    private DateOnly _totalsDay;
    private bool _totalsOutdated = true;
    private (UsageTotal Today, UsageTotal Week) _totals;
    private volatile ClaudeInfo _current;

    public ClaudeLogService(IOptions<ClaudeOptions> options, ILogger<ClaudeLogService> logger)
    {
        _options = options.Value;
        _logger = logger;
        _root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Environment.ExpandEnvironmentVariables(_options.LogsPath)));
        _current = Empty(resetIn: null);
    }

    public ClaudeInfo Current => _current;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        _logger.LogInformation("Logs do Claude Code: {Path}{Missing}", _root, Directory.Exists(_root) ? "" : " (pasta não existe)");

        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            do
            {
                try
                {
                    _current = Poll(DateTime.UtcNow, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Falha ao ler os logs do Claude; mantendo os últimos valores.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    internal ClaudeInfo Poll(DateTime nowUtc, CancellationToken cancellation = default)
    {
        var info = PollSession(nowUtc, cancellation);
        if (!ReadHistory(nowUtc, cancellation))
            return info;

        var (today, week) = Totals(DateOnly.FromDateTime(nowUtc.ToLocalTime()));
        return info with { Today = today, Week = week };
    }

    private ClaudeInfo PollSession(DateTime nowUtc, CancellationToken cancellation)
    {
        if (!Directory.Exists(_root))
            return Empty(resetIn: null);

        var onDisk = LogsOnDisk();
        var newestSession = onDisk.Where(f => IsSession(f.FullName)).MaxBy(f => f.LastWriteTimeUtc);
        var recent = onDisk
            .Where(f => nowUtc - f.LastWriteTimeUtc < Horizon || f == newestSession)
            .Select(f => f.FullName)
            .ToList();

        foreach (var path in recent)
        {
            cancellation.ThrowIfCancellationRequested();
            ReadAppended(path);
        }

        var resetIn = FormatReset(nowUtc, recent);
        var session = SelectSession(nowUtc, recent);
        if (session?.Context is not { } context)
            return Empty(resetIn);

        // Subagentes gravam em <projeto>/<sessão>/subagents/*.jsonl e também custam.
        var subagentPrefix = Path.ChangeExtension(session.Path, null) + Path.DirectorySeparatorChar;
        var requests = session.Requests.Values.ToList();
        foreach (var file in onDisk.Where(f => f.FullName.StartsWith(subagentPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            ReadAppended(file.FullName);
            requests.AddRange(_files[file.FullName].Requests.Values);
        }

        var limit = session.PeakContext > _options.ContextLimit
            ? Math.Max(_options.ExtendedContextLimit, _options.ContextLimit)
            : _options.ContextLimit;

        return new ClaudeInfo(
            ModelFamily(context.Model),
            context.Input + context.CacheWrite5m + context.CacheWrite1h,
            context.Output,
            context.CacheRead,
            context.Total,
            limit,
            limit > 0 ? (int)Math.Clamp(Math.Round(100.0 * context.Total / limit), 0, 100) : 0,
            requests.Sum(r => r.Total),
            Math.Round(requests.Sum(Cost), 2),
            resetIn);
    }

    /// <summary>Lê os logs antigos que ainda faltam. Devolve falso se o tempo da passada acabar antes.</summary>
    private bool ReadHistory(DateTime nowUtc, CancellationToken cancellation)
    {
        if (!Directory.Exists(_root))
            return true;

        var elapsed = Stopwatch.StartNew();
        var pending = LogsOnDisk()
            .Where(f => !_files.ContainsKey(f.FullName) && nowUtc - f.LastWriteTimeUtc < TimeSpan.FromDays(HistoryDays + 1))
            .OrderByDescending(f => f.LastWriteTimeUtc);
        foreach (var file in pending)
        {
            cancellation.ThrowIfCancellationRequested();
            if (elapsed.Elapsed > HistoryBudget)
                return false;

            ReadAppended(file.FullName);
        }

        return true;
    }

    private (UsageTotal Today, UsageTotal Week) Totals(DateOnly today)
    {
        if (!_totalsOutdated && _totalsDay == today)
            return _totals;

        // Uma sessão retomada copia as mensagens antigas para o arquivo novo: sem isto, contariam duas vezes.
        var unique = new Dictionary<string, Usage>();
        foreach (var (key, usage) in _files.Values.SelectMany(f => f.Requests))
        {
            if (!unique.TryGetValue(key, out var known) || usage.Total > known.Total)
                unique[key] = usage;
        }

        // Posição 0 é hoje, 1 é ontem e assim por diante.
        var tokens = new long[HistoryDays];
        var costs = new double[HistoryDays];
        foreach (var usage in unique.Values)
        {
            var age = today.DayNumber - DateOnly.FromDateTime(usage.Timestamp.ToLocalTime()).DayNumber;
            if (age is < 0 or >= HistoryDays)
                continue;

            tokens[age] += usage.Total;
            costs[age] += Cost(usage);
        }

        _totals = (Total(1), Total(WeekDays));
        _totalsDay = today;
        _totalsOutdated = false;
        return _totals;

        UsageTotal Total(int days)
        {
            var cost = costs.Take(days).Sum();
            var highest = Enumerable.Range(0, HistoryDays - days + 1).Max(start => costs.Skip(start).Take(days).Sum());
            var percent = highest > 0 ? (int)Math.Round(100 * cost / highest) : 0;
            return new UsageTotal(tokens.Take(days).Sum(), Math.Round(cost, 2), percent);
        }
    }

    private List<FileInfo> LogsOnDisk() =>
        new DirectoryInfo(_root)
            .EnumerateFiles("*.jsonl", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .ToList();

    private LogFile? SelectSession(DateTime nowUtc, IEnumerable<string> recent)
    {
        if (_currentSession is not null
            && _files.TryGetValue(_currentSession, out var current)
            && current.Context is { } context
            && nowUtc - context.Timestamp < SessionStickiness)
        {
            return current;
        }

        var latest = recent
            .Where(IsSession)
            .Select(path => _files[path])
            .Where(f => f.Context is not null)
            .MaxBy(f => f.Context!.Timestamp);
        _currentSession = latest?.Path;
        return latest;
    }

    /// <summary>
    /// Estimativa: a janela abre na hora cheia da primeira requisição e dura <c>UsageWindowHours</c>.
    /// O horário oficial não é gravado nos logs.
    /// </summary>
    private string? FormatReset(DateTime nowUtc, IEnumerable<string> recent)
    {
        var length = TimeSpan.FromHours(_options.UsageWindowHours);
        DateTime? start = null;
        foreach (var time in recent.SelectMany(path => _files[path].Requests.Values).Select(r => r.Timestamp).Order())
        {
            if (start is null || time >= start + length)
                start = new DateTime(time.Year, time.Month, time.Day, time.Hour, 0, 0, DateTimeKind.Utc);
        }

        if (start + length - nowUtc is not { } remaining || remaining <= TimeSpan.Zero)
            return null;

        return $"{(int)remaining.TotalHours}h {remaining.Minutes:00}m";
    }

    private double Cost(Usage usage)
    {
        var price = FindPrice(usage.Model);
        if (price is null)
            return 0;

        var prompt = usage.Total - usage.Output;
        if (price.LongPrompt is { } longPrompt && prompt > price.LongPromptThreshold)
            price = longPrompt;

        var cost = (usage.Input * price.Input
            + usage.Output * price.Output
            + usage.CacheRead * price.CacheRead
            + usage.CacheWrite5m * price.CacheWrite5m
            + usage.CacheWrite1h * price.CacheWrite1h) / 1_000_000;
        return usage.Fast ? cost * _options.FastModeMultiplier : cost;
    }

    private ModelPrice? FindPrice(string model)
    {
        var key = _options.Prices.Keys
            .Where(k => model.StartsWith(k, StringComparison.OrdinalIgnoreCase))
            .MaxBy(k => k.Length);
        if (key is not null)
            return _options.Prices[key];

        if (_unpricedModels.Add(model))
            _logger.LogWarning("Modelo sem tarifa em Claude:Prices, custo contado como zero: {Model}", model);
        return null;
    }

    private void ReadAppended(string path)
    {
        if (!_files.TryGetValue(path, out var file))
            _files[path] = file = new LogFile(path);

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            if (stream.Length == file.Offset)
                return;
            if (stream.Length < file.Offset)
                file.Clear();

            _totalsOutdated = true;
            stream.Position = file.Offset;
            ReadLines(stream, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Log inacessível nesta passada: {Path}", path);
        }
    }

    private static void ReadLines(FileStream stream, LogFile file)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            var count = 0;
            int read;
            while ((read = stream.Read(buffer, count, buffer.Length - count)) > 0)
            {
                var scanFrom = count;
                var lineStart = 0;
                count += read;

                int newline;
                while ((newline = buffer.AsSpan(scanFrom, count - scanFrom).IndexOf((byte)'\n')) >= 0)
                {
                    var lineEnd = scanFrom + newline;
                    ParseLine(buffer.AsMemory(lineStart, lineEnd - lineStart), file);
                    lineStart = scanFrom = lineEnd + 1;
                }

                // Uma linha ainda sem '\n' fica para a próxima leitura, porque pode estar sendo escrita agora.
                file.Offset += lineStart;
                count -= lineStart;
                buffer.AsSpan(lineStart, count).CopyTo(buffer);

                if (count == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    buffer.AsSpan(0, count).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ParseLine(ReadOnlyMemory<byte> line, LogFile file)
    {
        if (line.Span.IndexOf("\"usage\""u8) < 0)
            return;

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (Text(root, "type") != "assistant"
                || Child(root, "message") is not { } message
                || Child(message, "usage") is not { } usage
                || Text(message, "model") is not { } model
                || !DateTimeOffset.TryParse(Text(root, "timestamp"), out var timestamp))
            {
                return;
            }

            var cacheWrite = Number(usage, "cache_creation_input_tokens");
            var cacheWrite1h = Child(usage, "cache_creation") is { } detail ? Number(detail, "ephemeral_1h_input_tokens") : 0;
            var entry = new Usage(
                timestamp.UtcDateTime,
                model,
                Number(usage, "input_tokens"),
                Number(usage, "output_tokens"),
                Number(usage, "cache_read_input_tokens"),
                Math.Max(0, cacheWrite - cacheWrite1h),
                cacheWrite1h,
                Text(usage, "speed") == "fast");

            // Mensagens sintéticas (erros locais, por exemplo) vêm zeradas.
            if (entry.Total == 0)
                return;

            var key = $"{Text(message, "id")}|{Text(root, "requestId")}";
            file.Requests[key] = entry;

            var isSidechain = root.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True;
            if (!isSidechain)
            {
                file.Context = entry;
                file.PeakContext = Math.Max(file.PeakContext, entry.Total);
            }
        }
        catch (JsonException)
        {
            // Linha corrompida: ignora e segue.
        }
    }

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number)
            ? number
            : 0;

    /// <summary>Sessões ficam em <c>raiz/projeto/*.jsonl</c>; o que estiver mais fundo é de subagente.</summary>
    private bool IsSession(string path) =>
        string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(path)), _root, StringComparison.OrdinalIgnoreCase)
        && !Path.GetFileName(path).StartsWith("agent-", StringComparison.OrdinalIgnoreCase);

    /// <summary>"claude-sonnet-5-5" vira "SONNET".</summary>
    private static string ModelFamily(string model)
    {
        var family = model.Split('-').FirstOrDefault(part =>
            part.Length > 0 && !part.Equals("claude", StringComparison.OrdinalIgnoreCase) && !char.IsDigit(part[0]));
        return (family ?? model).ToUpperInvariant();
    }

    private ClaudeInfo Empty(string? resetIn) => new(null, 0, 0, 0, 0, _options.ContextLimit, 0, 0, 0, resetIn);

    private sealed record Usage(
        DateTime Timestamp,
        string Model,
        long Input,
        long Output,
        long CacheRead,
        long CacheWrite5m,
        long CacheWrite1h,
        bool Fast)
    {
        public long Total => Input + Output + CacheRead + CacheWrite5m + CacheWrite1h;
    }

    private sealed class LogFile(string path)
    {
        public string Path { get; } = path;
        public long Offset { get; set; }
        public Dictionary<string, Usage> Requests { get; } = [];

        /// <summary>Última requisição da conversa principal: é ela que diz quanto da janela está ocupado.</summary>
        public Usage? Context { get; set; }
        public long PeakContext { get; set; }

        public void Clear()
        {
            Offset = 0;
            Requests.Clear();
            Context = null;
            PeakContext = 0;
        }
    }
}
