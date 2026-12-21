using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using TelemetryServer;

// Elevado pelo UAC, o processo nasce em System32: sem isto o appsettings.json não seria encontrado.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

// O start-usb.ps1 informa o perfil de quem o chamou, porque a elevação pode ter usado outra conta.
if (builder.Configuration["UserProfile"] is { Length: > 0 } userProfile)
    Environment.SetEnvironmentVariable("USERPROFILE", userProfile);

// Sem efeito quando aberto pelo start-usb.ps1; só age se o Windows iniciar o processo como serviço.
builder.Services.AddWindowsService(options => options.ServiceName = "TelemetryDeck");

builder.Services.Configure<HardwareOptions>(builder.Configuration.GetSection("Hardware"));
builder.Services.Configure<ClaudeOptions>(builder.Configuration.GetSection("Claude"));
builder.Services.AddSingleton<HardwareService>();
builder.Services.AddSingleton<ClaudeLogService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ClaudeLogService>());
builder.Services.AddSingleton<MediaService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MediaService>());
builder.Services.AddSingleton<TelemetryHub>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryHub>());

var app = builder.Build();
var hardware = app.Services.GetRequiredService<HardwareService>();

// As ventoinhas nunca podem ficar presas em velocidade manual depois que o servidor sai.
app.Lifetime.ApplicationStopping.Register(hardware.ResetFans);

// Fechar a janela do console chega como SIGHUP, que o host não trata, e o Windows mata o processo logo em seguida.
using var closeSignal = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ =>
{
    hardware.ResetFans();
    app.Lifetime.StopApplication();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

app.Use(async (context, next) =>
{
    // Só navegadores enviam os dois primeiros: sem este bloqueio, qualquer site aberto no PC poderia mexer nas ventoinhas.
    // O terceiro vem do Funnel, que publica na internet aberta. O painel não tem senha, então só atende a rede privada.
    var headers = context.Request.Headers;
    if (headers.ContainsKey("Origin") || headers.ContainsKey("Sec-Fetch-Site") || headers.ContainsKey("Tailscale-Funnel-Request"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    await next(context);
});

app.MapGet("/art/{id}", (string id, MediaService media) =>
    media.Artwork is { } art && art.Id == id ? Results.Bytes(art.Data, art.ContentType) : Results.NotFound());

app.Map("/ws", async (HttpContext context, TelemetryHub hub) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await hub.HandleClientAsync(socket, IsRemote(context.Request));
});

app.Run();

// O "tailscale serve" chega por 127.0.0.1 como o cabo, mas acrescenta X-Forwarded-For e mantém o nome público em Host.
static bool IsRemote(HttpRequest request) =>
    request.Headers.ContainsKey("X-Forwarded-For") || request.Host.Host is not ("127.0.0.1" or "localhost");

/// <summary>Mantém os clientes conectados, transmite a telemetria a cada segundo e executa os comandos recebidos.</summary>
internal sealed class TelemetryHub(
    HardwareService hardware,
    ClaudeLogService claude,
    MediaService media,
    IHostApplicationLifetime lifetime,
    ILogger<TelemetryHub> logger) : BackgroundService
{
    private const int MaxCommandBytes = 4096;
    private static readonly TimeSpan BroadcastInterval = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(3);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<Guid, Client> _clients = new();

    /// <param name="remote">Conexão vinda de fora do PC e do cabo USB: recebe a telemetria, mas não controla nada.</param>
    public async Task HandleClientAsync(WebSocket socket, bool remote)
    {
        var id = Guid.NewGuid();
        _clients[id] = new Client(socket, remote);
        logger.LogInformation("Cliente {Origin} conectado ({Count} no total).", remote ? "remoto" : "local", _clients.Count);

        try
        {
            await ReceiveCommandsAsync(socket, remote, lifetime.ApplicationStopping);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Cabo removido ou servidor encerrando.
        }
        finally
        {
            _clients.TryRemove(id, out _);
            logger.LogInformation("Cliente desconectado ({Count} no total).", _clients.Count);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(BroadcastInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (_clients.IsEmpty)
                    continue;

                try
                {
                    var snapshot = BuildSnapshot();
                    var local = JsonSerializer.SerializeToUtf8Bytes(snapshot, Json);
                    var remote = JsonSerializer.SerializeToUtf8Bytes(snapshot with { Remote = true }, Json);
                    await Task.WhenAll(_clients.Values.Select(client => SendAsync(client.Socket, client.Remote ? remote : local, stoppingToken)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Falha ao montar ou enviar a telemetria.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    private TelemetrySnapshot BuildSnapshot()
    {
        var (fps, cpu, gpu, ram) = hardware.Read();
        return new TelemetrySnapshot(DateTime.UtcNow, fps, cpu, gpu, ram, claude.Current, media.Current);
    }

    private static async Task SendAsync(WebSocket socket, byte[] payload, CancellationToken stoppingToken)
    {
        if (socket.State != WebSocketState.Open)
            return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Aborta para que a recepção também termine e o cliente saia da lista.
            socket.Abort();
        }
    }

    private async Task ReceiveCommandsAsync(WebSocket socket, bool remote, CancellationToken cancellation)
    {
        var buffer = new byte[MaxCommandBytes];
        while (socket.State == WebSocketState.Open)
        {
            var length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Comando grande demais", cancellation);
                    return;
                }

                result = await socket.ReceiveAsync(buffer.AsMemory(length), cancellation);
                length += result.Count;
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cancellation);
                return;
            }

            if (remote)
                logger.LogWarning("Comando recusado: a conexão remota é só leitura.");
            else
                await ExecuteAsync(buffer.AsMemory(0, length));
        }
    }

    private async Task ExecuteAsync(ReadOnlyMemory<byte> message)
    {
        try
        {
            var command = JsonSerializer.Deserialize<DeckCommand>(message.Span, Json);
            switch (command)
            {
                case { Action: "set_fan", Value: { } value }:
                    hardware.SetFan(command.Target, value);
                    break;
                case { Action: "reset_fan" }:
                    hardware.ResetFans();
                    break;
                case { Action: "media_previous" or "media_toggle" or "media_next" }:
                    await media.SendAsync(command.Action);
                    break;
                case { Action: "set_volume", Value: { } value }:
                    SystemVolume.Set(value);
                    break;
                case { Action: "toggle_mute" }:
                    SystemVolume.ToggleMute();
                    break;
                default:
                    logger.LogWarning("Comando desconhecido ou incompleto: {Action}", command?.Action);
                    break;
            }
        }
        catch (JsonException)
        {
            logger.LogWarning("Comando ignorado: JSON inválido.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Falha ao executar o comando.");
        }
    }

    private sealed record Client(WebSocket Socket, bool Remote);
}
