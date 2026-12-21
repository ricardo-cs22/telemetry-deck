using System.Text.Json;
using System.Text.Json.Serialization;

namespace TelemetryApp;

// Espelho do contrato JSON do TelemetryServer. Valores nulos significam "sensor inexistente no PC".
// Remote: o PC está sendo visto de longe e recusa comandos de ventoinha.

public sealed record TelemetrySnapshot(
    DateTime Timestamp,
    int Fps,
    CpuInfo Cpu,
    GpuInfo Gpu,
    RamInfo Ram,
    ClaudeInfo Claude,
    bool Remote = false);

public sealed record CpuInfo(string? Name, int Load, int? Temp, double? ClockGhz, int? FanRpm, int? FanPct);

public sealed record GpuInfo(
    string? Name,
    int Load,
    int? Temp,
    double? ClockGhz,
    int? PowerW,
    double? VramUsedGb,
    double? VramTotalGb,
    int? FanRpm,
    int? FanPct);

public sealed record RamInfo(double UsedGb, double TotalGb, int Percent, int? Mhz);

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

/// <summary>Uso somado de todas as sessões; o percentual compara com o maior período igual dos últimos 30 dias.</summary>
public sealed record UsageTotal(long Tokens, double CostUsd, int Percent);

public sealed record FanCommand(string Action, string? Target = null, int? Value = null);

// Gerado em compilação: o build Release do Android remove código não usado e quebraria a serialização por reflexão.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TelemetrySnapshot))]
[JsonSerializable(typeof(FanCommand))]
internal sealed partial class TelemetryJson : JsonSerializerContext;
