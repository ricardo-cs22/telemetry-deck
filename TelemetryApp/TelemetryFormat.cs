using System.Globalization;

namespace TelemetryApp;

/// <summary>Regras de exibição iguais no celular e no relógio. Este arquivo é compilado nos dois apps.</summary>
internal static class TelemetryFormat
{
    public const string Missing = "--";
    public const int ThermalAlertCelsius = 80;

    /// <summary>A ventoinha nunca é pedida abaixo disto; o servidor também recusa.</summary>
    public const int MinFanPercent = 20;
    public const int MaxFanPercent = 100;

    /// <summary>Depois de soltar o controle, tempo para a rotação real alcançar o valor pedido.</summary>
    public static readonly TimeSpan FanSettleTime = TimeSpan.FromSeconds(4);

    public static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string Tokens(long count) => count switch
    {
        >= 1_000_000_000 => (count / 1_000_000_000.0).ToString("0.##", Culture) + "B",
        >= 1_000_000 => (count / 1_000_000.0).ToString("0.#", Culture) + "M",
        >= 1_000 => (count / 1_000.0).ToString("0.#", Culture) + "K",
        _ => count.ToString(Culture)
    };

    public static string Dollars(double value) => "$" + value.ToString("0.00", Culture);
}
