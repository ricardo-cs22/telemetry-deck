namespace TelemetryServer;

// Contrato JSON do WebSocket. Valores nulos significam "sensor inexistente nesta máquina".

/// <param name="Fps">Zero quando não há como saber, como no serviço do Windows, que não enxerga o monitor.</param>
/// <param name="Media">O que está tocando no PC; nulo se não houver nada.</param>
/// <param name="Remote">Quem recebe está conectado de longe: os comandos são recusados.</param>
public sealed record TelemetrySnapshot(
    DateTime Timestamp,
    int Fps,
    CpuInfo Cpu,
    GpuInfo Gpu,
    RamInfo Ram,
    ClaudeInfo Claude,
    MediaInfo? Media = null,
    bool Remote = false);

public sealed record CpuInfo(string Name, int Load, int? Temp, double? ClockGhz, int? FanRpm, int? FanPct);

public sealed record GpuInfo(
    string Name,
    int Load,
    int? Temp,
    double? ClockGhz,
    int? PowerW,
    double? VramUsedGb,
    double? VramTotalGb,
    int? FanRpm,
    int? FanPct);

public sealed record RamInfo(double UsedGb, double TotalGb, int Percent, int? Mhz);

/// <param name="InputTokens">Entrada da última requisição, incluindo o que foi gravado em cache.</param>
/// <param name="TotalTokens">Ocupação atual da janela de contexto (input + output + cache da última requisição).</param>
/// <param name="SessionTokens">Total acumulado de todas as requisições da sessão, subagentes incluídos.</param>
/// <param name="CostUsd">Custo estimado da sessão inteira, subagentes incluídos.</param>
/// <param name="ResetIn">Tempo até a janela de uso renovar; nulo se não houver janela aberta.</param>
/// <param name="Today">Uso de hoje em todas as sessões; nulo enquanto o histórico ainda está sendo lido.</param>
/// <param name="Week">Uso dos últimos 7 dias, hoje incluído; nulo enquanto o histórico ainda está sendo lido.</param>
public sealed record ClaudeInfo(
    string? Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long TotalTokens,
    long ContextLimit,
    int Percent,
    long SessionTokens,
    double CostUsd,
    string? ResetIn,
    UsageTotal? Today = null,
    UsageTotal? Week = null);

/// <param name="Percent">Custo em relação ao maior período de mesma duração dos últimos 30 dias.</param>
public sealed record UsageTotal(long Tokens, double CostUsd, int Percent);

/// <param name="ArtworkId">A capa fica em <c>/art/{id}</c>, fora do JSON, para não ser enviada a cada segundo.</param>
/// <param name="Volume">Volume geral do Windows; nulo se o PC estiver sem saída de som.</param>
public sealed record MediaInfo(
    string Title,
    string? Artist,
    bool Playing,
    bool CanPrevious,
    bool CanNext,
    string? ArtworkId,
    int? Volume,
    bool Muted);

public sealed record DeckCommand(string? Action, string? Target, double? Value);

public sealed class HardwareOptions
{
    public string? CpuFanName { get; set; }
    public string? CpuFanControlName { get; set; }
}

public sealed class ClaudeOptions
{
    public string LogsPath { get; set; } = @"%USERPROFILE%\.claude\projects";
    public long ContextLimit { get; set; } = 200_000;
    public long ExtendedContextLimit { get; set; } = 1_000_000;
    public double UsageWindowHours { get; set; } = 5;
    public double FastModeMultiplier { get; set; } = 2;
    public Dictionary<string, ModelPrice> Prices { get; set; } = [];
}

/// <summary>Tarifas em USD por milhão de tokens.</summary>
public sealed class ModelPrice
{
    public double Input { get; set; }
    public double Output { get; set; }
    public double CacheRead { get; set; }
    public double CacheWrite5m { get; set; }
    public double CacheWrite1h { get; set; }
    public long? LongPromptThreshold { get; set; }
    public ModelPrice? LongPrompt { get; set; }
}
