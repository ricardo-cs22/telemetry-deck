using System.Text.Json;
using Android.Content;
using Android.Gms.Common.Apis;
using Android.Gms.Wearable;
using TelemetryApp;

namespace TelemetryWatch;

public enum LinkState
{
    Connecting,

    /// <summary>Nenhum celular ao alcance do Bluetooth.</summary>
    NoPhone,

    /// <summary>Celular ao alcance, mas o Telemetry Deck não está aberto nele.</summary>
    AppClosed,

    /// <summary>O celular responde, mas está sem dados do PC.</summary>
    NoPc,

    Live
}

/// <summary>Canal com o app do celular pela Data Layer do Wear OS. Os eventos chegam na thread de interface.</summary>
public sealed class PhoneLink : Java.Lang.Object, MessageClient.IOnMessageReceivedListener
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(6);

    private readonly MessageClient _messages;
    private readonly NodeClient _nodes;
    private CancellationTokenSource? _running;
    private DateTime _lastReply;

    public PhoneLink(Context context)
    {
        _messages = WearableClass.GetMessageClient(context);
        _nodes = WearableClass.GetNodeClient(context);
    }

    public LinkState State { get; private set; } = LinkState.Connecting;

    public event Action<LinkState>? StateChanged;
    public event Action<TelemetrySnapshot>? SnapshotReceived;

    public void Start()
    {
        if (_running is not null)
            return;

        _running = new CancellationTokenSource();
        _lastReply = DateTime.UtcNow;
        SetState(LinkState.Connecting);
        _messages.AddListener(this);
        _ = KeepAliveAsync(_running.Token);
    }

    public void Stop()
    {
        _running?.Cancel();
        _running = null;
        _messages.RemoveListener(this);
    }

    public Task SendAsync(DeckCommand command) =>
        SendToPhoneAsync(WatchProtocol.Command, JsonSerializer.SerializeToUtf8Bytes(command, TelemetryJson.Default.DeckCommand));

    public void OnMessageReceived(IMessageEvent message)
    {
        if (_running is null)
            return;

        switch (message.Path)
        {
            case WatchProtocol.Snapshot when message.GetData() is { } payload:
                try
                {
                    if (JsonSerializer.Deserialize(payload, TelemetryJson.Default.TelemetrySnapshot) is { } snapshot)
                    {
                        _lastReply = DateTime.UtcNow;
                        SetState(LinkState.Live);
                        SnapshotReceived?.Invoke(snapshot);
                    }
                }
                catch (JsonException)
                {
                    // Versões diferentes nos dois aparelhos: sem resposta válida, o estado cai sozinho.
                }
                break;

            case WatchProtocol.Offline:
                _lastReply = DateTime.UtcNow;
                SetState(LinkState.NoPc);
                break;
        }
    }

    private async Task KeepAliveAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            var phoneInRange = await SendToPhoneAsync(WatchProtocol.Hello, []);
            if (cancellation.IsCancellationRequested)
                return;

            if (!phoneInRange)
                SetState(LinkState.NoPhone);
            else if (DateTime.UtcNow - _lastReply > ReplyTimeout)
                SetState(LinkState.AppClosed);

            await Task.Delay(WatchProtocol.HelloInterval, cancellation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
    }

    /// <returns>Falso se não houver celular conectado.</returns>
    private async Task<bool> SendToPhoneAsync(string path, byte[] payload)
    {
        try
        {
            if (await _nodes.GetConnectedNodesAsync() is not { Count: > 0 } nodes)
                return false;

            foreach (var id in nodes.Select(node => node?.Id).OfType<string>())
                await _messages.SendMessageAsync(id, path, payload);
            return true;
        }
        catch (ApiException)
        {
            // O celular saiu do alcance entre a consulta e o envio.
            return false;
        }
    }

    private void SetState(LinkState state)
    {
        if (State == state)
            return;

        State = state;
        StateChanged?.Invoke(state);
    }
}
