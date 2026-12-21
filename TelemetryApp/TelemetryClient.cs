using System.Net.WebSockets;
using System.Text.Json;

namespace TelemetryApp;

/// <summary>Conexão com o TelemetryServer que se refaz sozinha. Os eventos chegam fora da thread de interface.</summary>
public sealed class TelemetryClient(Uri endpoint)
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    // O servidor envia a cada segundo; silêncio maior que isto é conexão morta, mesmo com o socket ainda "aberto".
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private volatile ClientWebSocket? _socket;
    private volatile bool _connected;

    public Uri Endpoint { get; } = endpoint;

    /// <summary>Verdadeiro enquanto a telemetria está chegando.</summary>
    public bool IsConnected => _connected;

    public event Action<bool>? ConnectionChanged;
    public event Action<TelemetrySnapshot>? SnapshotReceived;

    public async Task RunAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    timeout.CancelAfter(ConnectTimeout);
                    await socket.ConnectAsync(Endpoint, timeout.Token).ConfigureAwait(false);
                }

                _socket = socket;
                await ReceiveAsync(socket, cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or JsonException)
            {
                // Cabo removido, servidor fechado ou túnel adb ausente: tenta de novo abaixo.
            }
            finally
            {
                _socket = null;
                _connected = false;
                ConnectionChanged?.Invoke(false);
            }

            await Task.Delay(ReconnectDelay, cancellation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public Task SetFanAsync(string target, int percent) => SendAsync(new FanCommand("set_fan", target, percent));

    public Task ResetFansAsync() => SendAsync(new FanCommand("reset_fan"));

    private async Task SendAsync(FanCommand command)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_socket is not { State: WebSocketState.Open } socket)
                return;

            using var timeout = new CancellationTokenSource(ConnectTimeout);
            var payload = JsonSerializer.SerializeToUtf8Bytes(command, TelemetryJson.Default.FanCommand);
            await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            // A queda é tratada pelo laço de recepção.
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken cancellation)
    {
        var buffer = new byte[16 * 1024];

        while (true)
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            silence.CancelAfter(SilenceTimeout);

            var length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                    Array.Resize(ref buffer, buffer.Length * 2);

                result = await socket.ReceiveAsync(buffer.AsMemory(length), silence.Token).ConfigureAwait(false);
                length += result.Count;
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Close)
                return;

            var snapshot = JsonSerializer.Deserialize(buffer.AsSpan(0, length), TelemetryJson.Default.TelemetrySnapshot);
            if (snapshot is null)
                continue;

            // Só vale como conectado quando chega telemetria: com o servidor fechado, o adb ainda aceita a conexão.
            if (!_connected)
            {
                _connected = true;
                ConnectionChanged?.Invoke(true);
            }

            SnapshotReceived?.Invoke(snapshot);
        }
    }
}
