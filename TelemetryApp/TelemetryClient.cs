using System.Net.WebSockets;
using System.Text.Json;

namespace TelemetryApp;

/// <summary>Conexão com o TelemetryServer que se refaz sozinha. Os eventos chegam fora da thread de interface.</summary>
public sealed class TelemetryClient(Uri endpoint)
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);

    // O servidor envia a cada segundo; silêncio maior que isto é conexão morta, mesmo com o socket ainda "aberto".
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private volatile ClientWebSocket? _socket;
    private volatile bool _connected;
    private volatile CancellationTokenSource _switching = new();

    public Uri Endpoint { get; private set; } = endpoint;

    /// <summary>Verdadeiro enquanto a telemetria está chegando.</summary>
    public bool IsConnected => _connected;

    public event Action<bool>? ConnectionChanged;
    public event Action<TelemetrySnapshot>? SnapshotReceived;

    /// <summary>Passa a usar outro PC: derruba a conexão atual e tenta a nova sem esperar.</summary>
    public void SwitchTo(Uri endpoint)
    {
        Endpoint = endpoint;
        Interlocked.Exchange(ref _switching, new CancellationTokenSource()).Cancel();
    }

    /// <param name="isWanted">Consultado a cada leitura e a cada tentativa; enquanto for falso, a conexão fica em pausa.</param>
    public async Task RunAsync(Func<bool> isWanted, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            // Criado antes de ler Endpoint: uma troca feita daqui em diante cancela esta tentativa.
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stopping, _switching.Token);
            if (isWanted())
                await ConnectAsync(isWanted, attempt.Token).ConfigureAwait(false);

            await Task.Delay(ReconnectDelay, attempt.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ConnectAsync(Func<bool> isWanted, CancellationToken cancellation)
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
            await ReceiveAsync(socket, isWanted, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or JsonException)
        {
            // Cabo removido, servidor fechado, túnel adb ausente ou VPN desligada: RunAsync tenta de novo.
        }
        finally
        {
            _socket = null;
            _connected = false;
            ConnectionChanged?.Invoke(false);
        }
    }

    /// <summary>Endereço da capa no mesmo PC de onde vem a telemetria.</summary>
    public Uri ArtworkUri(string id) =>
        new UriBuilder(Endpoint) { Scheme = Endpoint.Scheme == "wss" ? "https" : "http", Path = $"/art/{id}" }.Uri;

    public async Task SendAsync(DeckCommand command)
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_socket is not { State: WebSocketState.Open } socket)
                return;

            using var timeout = new CancellationTokenSource(ConnectTimeout);
            var payload = JsonSerializer.SerializeToUtf8Bytes(command, TelemetryJson.Default.DeckCommand);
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

    private async Task ReceiveAsync(ClientWebSocket socket, Func<bool> isWanted, CancellationToken cancellation)
    {
        var buffer = new byte[16 * 1024];

        while (isWanted())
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
