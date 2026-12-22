using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace TelemetryServer;

/// <summary>Lê os sensores e controla as ventoinhas. A LHM não é thread-safe: todo acesso passa por <see cref="_gate"/>.</summary>
public sealed partial class HardwareService : IDisposable
{
    public const int MinFanPercent = 20;
    public const int MaxFanPercent = 100;

    private readonly Lock _gate = new();
    private readonly IComputer _computer;
    private readonly ILogger<HardwareService> _logger;

    private readonly IHardware? _cpu;
    private readonly IHardware? _gpu;
    private readonly IHardware? _ram;
    private readonly ISensor? _cpuFan;
    private readonly ISensor? _cpuFanControl;
    private readonly string _cpuName;
    private readonly string _gpuName;
    private readonly int? _ramMhz;

    // A taxa do monitor só muda ao trocar de monitor ou de modo: é relida a cada 30 s.
    private static readonly TimeSpan RefreshRateLifetime = TimeSpan.FromSeconds(30);
    private int _refreshRate;
    private long? _refreshRateRead;
    private bool _disposed;

    public HardwareService(IOptions<HardwareOptions> options, ILogger<HardwareService> logger)
        : this(OpenComputer(), options.Value, logger)
    {
    }

    internal HardwareService(IComputer computer, HardwareOptions options, ILogger<HardwareService> logger)
    {
        _computer = computer;
        _logger = logger;

        // Alguns sensores só passam a existir depois da primeira leitura.
        UpdateAll();

        _cpu = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Cpu);
        _ram = computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Memory && h.Name == "Total Memory")
            ?? computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Memory);
        _gpu = SelectGpu(computer.Hardware);

        var boardSensors = computer.Hardware
            .Where(h => h.HardwareType == HardwareType.Motherboard)
            .SelectMany(AllSensors)
            .ToList();
        _cpuFan = FindCpuFan(boardSensors, SensorType.Fan, options.CpuFanName);
        _cpuFanControl = FindCpuFan(boardSensors, SensorType.Control, options.CpuFanControlName);

        _cpuName = SimplifyCpuName(_cpu?.Name);
        _gpuName = SimplifyGpuName(_gpu?.Name);
        _ramMhz = ReadRamMhz();

        LogDiscovery(boardSensors);
    }

    public (int Fps, CpuInfo Cpu, GpuInfo Gpu, RamInfo Ram) Read()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            UpdateAll();
            return (ReadFps(), ReadCpu(), ReadGpu(), ReadRam());
        }
    }

    /// <returns>Percentual aplicado, já limitado à faixa segura, ou nulo se não houver controle para o alvo.</returns>
    public int? SetFan(string? target, double percent)
    {
        if (!double.IsFinite(percent))
            return null;

        lock (_gate)
        {
            if (_disposed)
                return null;

            var controls = target?.ToLowerInvariant() switch
            {
                "cpu" => CpuControls(),
                "gpu" => GpuControls(),
                _ => []
            };

            if (controls.Count == 0)
            {
                _logger.LogWarning("set_fan ignorado: nenhum controle de ventoinha para o alvo '{Target}'.", target);
                return null;
            }

            var applied = (int)Math.Round(Math.Clamp(percent, MinFanPercent, MaxFanPercent));
            foreach (var control in controls)
            {
                // Há placas de vídeo cujo mínimo é maior que 20%.
                var floor = Math.Clamp(control.MinSoftwareValue, MinFanPercent, MaxFanPercent);
                applied = (int)Math.Max(applied, Math.Ceiling(floor));
                control.SetSoftware(applied);
            }

            _logger.LogInformation("Ventoinha {Target} em {Percent}% (manual).", target, applied);
            return applied;
        }
    }

    public void ResetFans()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            IReadOnlyList<IControl> controls = [.. CpuControls(), .. GpuControls()];
            foreach (var control in controls)
            {
                try
                {
                    control.SetDefault();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Falha ao devolver {Control} ao modo automático.", control.Identifier);
                }
            }

            if (controls.Count > 0)
                _logger.LogInformation("Ventoinhas em controle automático.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            ResetFans();
            _disposed = true;
            (_computer as Computer)?.Close();
        }
    }

    private CpuInfo ReadCpu()
    {
        var temp = Value(_cpu, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Core Max");
        var clocks = Sensors(_cpu, SensorType.Clock)
            .Where(s => s.Value > 0 && CoreClockName().IsMatch(s.Name))
            .Select(s => s.Value!.Value)
            .ToList();

        return new CpuInfo(
            _cpuName,
            Percent(Value(_cpu, SensorType.Load, "CPU Total")) ?? 0,
            Round(temp),
            clocks.Count > 0 ? Math.Round(clocks.Max() / 1000.0, 1) : null,
            Round(_cpuFan?.Value),
            Percent(_cpuFanControl?.Value));
    }

    private GpuInfo ReadGpu()
    {
        var clockMhz = Value(_gpu, SensorType.Clock, "GPU Core");
        var power = Value(_gpu, SensorType.Power, "GPU Package", "GPU PPT", "GPU Core", "GPU Power");
        var (usedMb, totalMb) = ReadVram(_gpu);

        return new GpuInfo(
            _gpuName,
            Percent(Value(_gpu, SensorType.Load, "GPU Core", "D3D 3D")) ?? 0,
            Round(Value(_gpu, SensorType.Temperature, "GPU Core", "GPU Hot Spot")),
            clockMhz > 0 ? Math.Round(clockMhz.Value / 1000.0, 1) : null,
            power > 0 ? Round(power) : null,
            ToGb(usedMb),
            ToGb(totalMb),
            Round(Sensors(_gpu, SensorType.Fan).Max(s => s.Value)),
            Percent(Sensors(_gpu, SensorType.Control).Max(s => s.Value)));
    }

    private RamInfo ReadRam()
    {
        var used = Value(_ram, SensorType.Data, "Memory Used") ?? 0;
        var total = used + (Value(_ram, SensorType.Data, "Memory Available") ?? 0);
        return new RamInfo(
            Math.Round(used, 1),
            Math.Round(total, 1),
            total > 0 ? (int)Math.Round(used / total * 100) : 0,
            _ramMhz);
    }

    /// <summary>FPS do jogo quando o driver AMD informa; nos demais casos, a taxa de atualização do monitor principal.</summary>
    private int ReadFps()
    {
        var game = Value(_gpu, SensorType.Factor, "Fullscreen FPS");
        if (game > 0)
            return (int)Math.Round(game.Value);

        return WindowsServiceHelpers.IsWindowsService() ? CachedServiceRefreshRate() : PrimaryDisplayRefreshRate();
    }

    private int CachedServiceRefreshRate()
    {
        var now = Environment.TickCount64;
        if (_refreshRateRead is not { } read || now - read >= RefreshRateLifetime.TotalMilliseconds)
        {
            _refreshRate = ReadServiceRefreshRate();
            _refreshRateRead = now;
        }

        return _refreshRate;
    }

    /// <summary>
    /// Um serviço roda em uma sessão sem monitor, onde nem o Windows nem o WMI sabem a taxa dele.
    /// O driver grava cada combinação de monitores no registro; a mais recente é a que está em uso.
    /// Com mais de um monitor, vale o mais rápido.
    /// </summary>
    private int ReadServiceRefreshRate()
    {
        try
        {
            using var configurations = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers\Configuration");
            if (configurations is null)
                return 0;

            var current = configurations.GetSubKeyNames()
                .Select(name => (Name: name, Written: configurations.OpenSubKey(name)?.GetValue("Timestamp") is long stamp ? stamp : 0))
                .MaxBy(c => c.Written);
            if (current.Written == 0)
                return 0;

            using var configuration = configurations.OpenSubKey(current.Name);
            var best = 0.0;
            foreach (var source in configuration!.GetSubKeyNames())
            {
                using var target = configuration.OpenSubKey($@"{source}\00");
                if (target?.GetValue("VSyncFreq.Numerator") is int numerator && target.GetValue("VSyncFreq.Denominator") is int denominator
                    && numerator > 0 && denominator > 0)
                    best = Math.Max(best, (double)numerator / denominator);
            }

            return (int)Math.Round(best);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Taxa do monitor indisponível no registro.");
            return 0;
        }
    }

    private static (float? UsedMb, float? TotalMb) ReadVram(IHardware? gpu)
    {
        // Vídeo integrado não tem memória dedicada: aí vale a memória compartilhada.
        foreach (var prefix in new[] { "GPU Memory", "D3D Dedicated Memory", "D3D Shared Memory" })
        {
            var total = Value(gpu, SensorType.SmallData, prefix + " Total");
            if (total > 0)
                return (Value(gpu, SensorType.SmallData, prefix + " Used") ?? 0, total);
        }

        return (null, null);
    }

    private static IHardware? SelectGpu(IEnumerable<IHardware> hardware) => hardware
        .Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
        .OrderByDescending(h => h.HardwareType switch
        {
            HardwareType.GpuNvidia => 2,
            HardwareType.GpuAmd => 1,
            _ => 0
        })
        .ThenByDescending(h => Value(h, SensorType.SmallData, "GPU Memory Total", "D3D Dedicated Memory Total") ?? 0)
        .FirstOrDefault();

    /// <summary>
    /// Sem nome configurado, só aceita sensores cujo nome cite a CPU. Usar o primeiro "Fan #n" arriscaria
    /// mudar a velocidade da ventoinha errada.
    /// </summary>
    private static ISensor? FindCpuFan(IReadOnlyCollection<ISensor> sensors, SensorType type, string? configuredName)
    {
        var candidates = sensors.Where(s => s.SensorType == type);
        if (!string.IsNullOrWhiteSpace(configuredName))
            return candidates.FirstOrDefault(s => s.Name.Equals(configuredName.Trim(), StringComparison.OrdinalIgnoreCase));

        return candidates
            .Where(s => s.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase)
                && !s.Name.Contains("Pump", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name.Contains("Optional", StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.Index)
            .FirstOrDefault();
    }

    private IReadOnlyList<IControl> CpuControls() => _cpuFanControl?.Control is { } control ? [control] : [];

    private IReadOnlyList<IControl> GpuControls() =>
        [.. Sensors(_gpu, SensorType.Control).Select(s => s.Control).OfType<IControl>()];

    private void UpdateAll()
    {
        foreach (var hardware in _computer.Hardware)
            Update(hardware);

        void Update(IHardware hardware)
        {
            try
            {
                hardware.Update();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Falha ao atualizar {Hardware}.", hardware.Name);
            }

            foreach (var sub in hardware.SubHardware)
                Update(sub);
        }
    }

    private static IEnumerable<ISensor> AllSensors(IHardware hardware) =>
        hardware.Sensors.Concat(hardware.SubHardware.SelectMany(AllSensors));

    private static IEnumerable<ISensor> Sensors(IHardware? hardware, SensorType type) =>
        hardware?.Sensors.Where(s => s.SensorType == type) ?? [];

    /// <summary>Primeiro sensor com valor, na ordem de preferência dos nomes.</summary>
    private static float? Value(IHardware? hardware, SensorType type, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            var value = Sensors(hardware, type).FirstOrDefault(s => s.Name == name)?.Value;
            if (value is { } v && float.IsFinite(v))
                return v;
        }

        return null;
    }

    private static int? Round(float? value) => value is { } v && float.IsFinite(v) ? (int)Math.Round(v) : null;

    private static int? Percent(float? value) => Round(value) is { } v ? Math.Clamp(v, 0, 100) : null;

    private static double? ToGb(float? megabytes) => megabytes is { } mb ? Math.Round(mb / 1024.0, 1) : null;

    /// <summary>Só o modelo: "AMD Ryzen 5 3600X 6-Core Processor" vira "Ryzen 5 3600X".</summary>
    internal static string SimplifyCpuName(string? name) => SimplifyName(name, CpuNoise(), "CPU");

    /// <summary>Sem o fabricante: "NVIDIA GeForce RTX 4070" vira "GeForce RTX 4070".</summary>
    internal static string SimplifyGpuName(string? name) => SimplifyName(name, GpuNoise(), "GPU");

    private static string SimplifyName(string? name, Regex noise, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        var simple = Spaces().Replace(noise.Replace(name, " "), " ").Trim(' ', '-');
        return simple.Length > 0 ? simple : name.Trim();
    }

    // Marcas registradas, fabricante, número de núcleos, gráfico integrado e clock nominal.
    [GeneratedRegex(@"\((R|TM|C)\)|®|™|\b(AMD|Intel|CPU|Processor)\b|\b\d+-Core\b|\b\d+th Gen\b|\b(with|w/) Radeon.*$|@.*$", RegexOptions.IgnoreCase)]
    private static partial Regex CpuNoise();

    [GeneratedRegex(@"\((R|TM)\)|®|™|\b(AMD|NVIDIA|Intel)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GpuNoise();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // Intel: "CPU Core #1"; AMD: "Core #1". Descarta médias, clock efetivo e barramento.
    [GeneratedRegex(@"Core #\d+$")]
    private static partial Regex CoreClockName();

    private int? ReadRamMhz()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed FROM Win32_PhysicalMemory");
            using var modules = searcher.Get();
            var speeds = modules.Cast<ManagementBaseObject>()
                .Select(m => Convert.ToInt32(m["ConfiguredClockSpeed"] ?? m["Speed"] ?? 0))
                .Where(mhz => mhz > 0)
                .ToList();
            return speeds.Count > 0 ? speeds.Min() : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Frequência da RAM indisponível.");
            return null;
        }
    }

    private void LogDiscovery(IReadOnlyCollection<ISensor> boardSensors)
    {
        _logger.LogInformation("CPU: {Cpu} | GPU: {Gpu}", _cpu?.Name ?? "não encontrada", _gpu?.Name ?? "não encontrada");

        if (!Environment.IsPrivilegedProcess)
            _logger.LogWarning("Sem privilégio de Administrador: temperatura, clock e ventoinhas podem ficar indisponíveis.");
        if (!PawnIo.IsInstalled)
            _logger.LogWarning("Driver PawnIO não instalado: sem ele não há temperatura/clock de CPU nem ventoinhas da placa-mãe. Veja https://pawnio.eu");

        _logger.LogInformation(
            "CPU Fan: leitura = {Fan}, controle = {Control} | GPU Fan: {GpuControls} controle(s)",
            _cpuFan?.Name ?? "nenhuma", _cpuFanControl?.Name ?? "nenhum", GpuControls().Count);

        if (_cpuFan is null || _cpuFanControl is null)
        {
            var names = boardSensors
                .Where(s => s.SensorType is SensorType.Fan or SensorType.Control)
                .Select(s => $"{s.SensorType}: \"{s.Name}\" = {s.Value:0}")
                .ToList();
            _logger.LogInformation(
                "Ventoinhas vistas na placa-mãe (use em Hardware:CpuFanName / CpuFanControlName): {Names}",
                names.Count > 0 ? string.Join(", ", names) : "nenhuma");
        }
    }

    private static Computer OpenComputer()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true
        };
        computer.Open();
        return computer;
    }

    private static int PrimaryDisplayRefreshRate()
    {
        const int VRefresh = 116;
        var dc = GetDC(0);
        if (dc == 0)
            return 0;

        try
        {
            return GetDeviceCaps(dc, VRefresh);
        }
        finally
        {
            _ = ReleaseDC(0, dc);
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint dc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(nint dc, int index);
}
