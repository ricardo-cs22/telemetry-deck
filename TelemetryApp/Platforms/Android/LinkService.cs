using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Gms.Common.Apis;
using Android.Gms.Wearable;
using Android.OS;
using AndroidX.Core.App;
using AndroidX.Core.Content;

namespace TelemetryApp;

/// <summary>
/// Mantém a conexão com o PC e a repassa ao relógio por Bluetooth.
/// É um serviço em primeiro plano para o relógio seguir recebendo com a tela do celular apagada ou outro app aberto.
/// Termina quando o app é tirado da lista de recentes, ou sozinho se ficar em segundo plano sem o PC.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class LinkService : Service, MessageClient.IOnMessageReceivedListener
{
    private const string ChannelId = "link";
    private const int NotificationId = 1;
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);

    private readonly CancellationTokenSource _stopping = new();
    private MessageClient? _messages;
    private volatile string? _watchNode;
    private long _watchSeen;
    private long _pcSeen;
    private int _sending;

    /// <summary>A conexão com o PC, compartilhada com a tela do app.</summary>
    public static TelemetryClient Client { get; } = new(PcSource.Endpoint);

    /// <summary>Com o app na tela, o serviço espera pelo PC o tempo que for preciso.</summary>
    public static bool IsAppVisible { get; set; }

    public static void Start()
    {
        var context = Android.App.Application.Context;
        ContextCompat.StartForegroundService(context, new Intent(context, typeof(LinkService)));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        ShowNotification();

        _pcSeen = System.Environment.TickCount64;
        Client.SnapshotReceived += OnSnapshot;
        Client.ConnectionChanged += OnConnectionChanged;
        _messages = WearableClass.GetMessageClient(this);
        _messages.AddListener(this);

        var cancellation = _stopping.Token;
        _ = Task.Run(() => Client.RunAsync(IsWanted, cancellation), cancellation);
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        // O Android exige esta chamada a cada início, mesmo com o serviço já rodando.
        ShowNotification();
        return StartCommandResult.NotSticky;
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        StopSelf();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        _stopping.Cancel();
        Client.SnapshotReceived -= OnSnapshot;
        Client.ConnectionChanged -= OnConnectionChanged;
        _messages?.RemoveListener(this);
        base.OnDestroy();
    }

    public async void OnMessageReceived(IMessageEvent message)
    {
        switch (message.Path)
        {
            case WatchProtocol.Hello:
                _watchNode = message.SourceNodeId;
                Interlocked.Exchange(ref _watchSeen, System.Environment.TickCount64);
                if (!Client.IsConnected)
                    await SendToWatchAsync(WatchProtocol.Offline, []);
                break;

            case WatchProtocol.Command when message.GetData() is { } payload:
                await ExecuteAsync(payload);
                break;
        }
    }

    private static async Task ExecuteAsync(byte[] payload)
    {
        try
        {
            switch (JsonSerializer.Deserialize(payload, TelemetryJson.Default.FanCommand))
            {
                case { Action: "set_fan", Target: { } target, Value: { } percent }:
                    await Client.SetFanAsync(target, percent);
                    break;
                case { Action: "reset_fan" }:
                    await Client.ResetFansAsync();
                    break;
            }
        }
        catch (JsonException)
        {
            // Versões diferentes nos dois aparelhos.
        }
    }

    private async void OnSnapshot(TelemetrySnapshot snapshot)
    {
        Interlocked.Exchange(ref _pcSeen, System.Environment.TickCount64);
        if (IsWatchListening)
            await SendToWatchAsync(WatchProtocol.Snapshot, JsonSerializer.SerializeToUtf8Bytes(snapshot, TelemetryJson.Default.TelemetrySnapshot));
    }

    // Sem PC o cliente avisa a cada nova tentativa, então serve também de relógio para o limite de espera.
    private async void OnConnectionChanged(bool connected)
    {
        if (connected)
            return;

        if (!IsAppVisible && Elapsed(ref _pcSeen) > IdleLimit)
            StopSelf();
        else if (IsWatchListening)
            await SendToWatchAsync(WatchProtocol.Offline, []);
    }

    // Pelo cabo os dados são de graça. De longe gastam a internet móvel, então só vêm com alguém olhando.
    private bool IsWanted()
    {
        if (!PcSource.IsHome || IsAppVisible || IsWatchListening)
            return true;

        // Pausa proposital não conta como falta de PC, senão o serviço se encerraria ao voltar dela.
        Interlocked.Exchange(ref _pcSeen, System.Environment.TickCount64);
        return false;
    }

    private bool IsWatchListening => _watchNode is not null && Elapsed(ref _watchSeen) < WatchProtocol.HelloTimeout;

    private async Task SendToWatchAsync(string path, byte[] payload)
    {
        // Com o Bluetooth lento, pula em vez de enfileirar: só a leitura mais nova interessa.
        if (_messages is not { } messages || _watchNode is not { } node || Interlocked.Exchange(ref _sending, 1) == 1)
            return;

        try
        {
            await messages.SendMessageAsync(node, path, payload);
        }
        catch (ApiException)
        {
            // Relógio fora de alcance: volta a receber no próximo aviso dele.
            _watchNode = null;
        }
        finally
        {
            Interlocked.Exchange(ref _sending, 0);
        }
    }

    private void ShowNotification()
    {
        var channel = new NotificationChannelCompat.Builder(ChannelId, NotificationManagerCompat.ImportanceLow)
            .SetName("Conexão com o PC")!
            .Build();
        NotificationManagerCompat.From(this)!.CreateNotificationChannel(channel!);

        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var notification = new NotificationCompat.Builder(this, ChannelId)
            .SetSmallIcon(Android.Resource.Drawable.StatSysDataBluetooth)!
            .SetContentTitle("Telemetry Deck")!
            .SetContentText("Recebendo do PC e enviando ao relógio")!
            .SetContentIntent(open)!
            .SetOngoing(true)!
            .Build()!;
        var type = OperatingSystem.IsAndroidVersionAtLeast(29) ? (int)ForegroundService.TypeConnectedDevice : 0;
        ServiceCompat.StartForeground(this, NotificationId, notification, type);
    }

    private static TimeSpan Elapsed(ref long since) =>
        TimeSpan.FromMilliseconds(System.Environment.TickCount64 - Interlocked.Read(ref since));
}
