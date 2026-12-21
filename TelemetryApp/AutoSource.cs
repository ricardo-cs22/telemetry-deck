using System.Net.WebSockets;

namespace TelemetryApp;

/// <summary>
/// Troca de PC sozinha: o do cabo assim que ele responde, o de casa quando o cabo some.
/// Só age com o endereço de casa informado. Uma escolha feita à mão vale até o cabo mudar de estado.
/// </summary>
public static class AutoSource
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(3);

    // Tempo sem dados pelo cabo antes de ir para casa: cobre a reconexão do túnel adb sem piscar.
    private static readonly TimeSpan UsbGraceTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly Uri Usb = new("ws://127.0.0.1:5000/ws");

    private static volatile bool _manual;
    private static long _usbSeen = Environment.TickCount64;

    /// <summary>Avisa que o PC mudou sem toque na tela; chega fora da thread de interface.</summary>
    public static event Action? Switched;

    /// <summary>Chamado quando a pessoa toca para trocar: a troca automática espera o cabo mudar de estado.</summary>
    public static void ChoseManually() => _manual = true;

    public static async Task RunAsync(TelemetryClient client, Func<bool> isWanted, CancellationToken stopping)
    {
        bool? usbWasUp = null;

        while (!stopping.IsCancellationRequested)
        {
            await Task.Delay(CheckInterval, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stopping.IsCancellationRequested || PcSource.HomeAddress.Length == 0)
                continue;

            bool usbUp;
            if (!PcSource.IsHome)
            {
                if (client.IsConnected)
                    Interlocked.Exchange(ref _usbSeen, Environment.TickCount64);
                usbUp = Environment.TickCount64 - Interlocked.Read(ref _usbSeen) < UsbGraceTime.TotalMilliseconds;
            }
            else if (isWanted())
            {
                // De longe a conexão pausa com ninguém olhando; o teste do cabo pausa junto.
                usbUp = await ProbeUsbAsync(stopping).ConfigureAwait(false);
            }
            else
            {
                continue;
            }

            if (usbWasUp is { } before && before != usbUp)
                _manual = false;
            usbWasUp = usbUp;

            if (_manual || usbUp == !PcSource.IsHome)
                continue;

            PcSource.IsHome = !usbUp;
            if (usbUp)
                Interlocked.Exchange(ref _usbSeen, Environment.TickCount64);
            client.SwitchTo(PcSource.Endpoint);
            Switched?.Invoke();
        }
    }

    /// <summary>Verdadeiro se chega telemetria pelo cabo. Sem o túnel adb a conexão é recusada na hora.</summary>
    private static async Task<bool> ProbeUsbAsync(CancellationToken stopping)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(ProbeTimeout);
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(Usb, timeout.Token).ConfigureAwait(false);

            // Com o túnel ativo e o servidor fechado o adb ainda aceita a conexão: só vale se vier uma leitura.
            var buffer = new byte[1024];
            var result = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
            return result.MessageType == WebSocketMessageType.Text && result.Count > 0;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            return false;
        }
    }
}
