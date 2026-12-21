namespace TelemetryApp;

/// <summary>Mensagens trocadas entre celular e relógio. Este arquivo é compilado nos dois apps.</summary>
internal static class WatchProtocol
{
    /// <summary>Relógio → celular, repetido enquanto o painel está visível. Sem ele o celular para de enviar.</summary>
    public const string Hello = "/telemetry/hello";

    /// <summary>Relógio → celular: um <see cref="DeckCommand"/> em JSON.</summary>
    public const string Command = "/telemetry/command";

    /// <summary>Celular → relógio: um <see cref="TelemetrySnapshot"/> em JSON.</summary>
    public const string Snapshot = "/telemetry/snapshot";

    /// <summary>Celular → relógio: o celular está respondendo, mas sem dados do PC.</summary>
    public const string Offline = "/telemetry/offline";

    public static readonly TimeSpan HelloInterval = TimeSpan.FromSeconds(4);

    /// <summary>Tolera a perda de duas mensagens seguidas antes de dar o outro lado como ausente.</summary>
    public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(13);
}
