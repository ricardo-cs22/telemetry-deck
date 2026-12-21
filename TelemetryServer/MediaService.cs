using System.Security.Cryptography;
using Microsoft.Extensions.Hosting.WindowsServices;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace TelemetryServer;

/// <param name="Id">Calculado do conteúdo: o celular só baixa de novo quando a imagem muda.</param>
public sealed record Artwork(string Id, string ContentType, byte[] Data);

/// <summary>
/// Lê e controla o que está tocando em qualquer programa que apareça nos controles de mídia do Windows.
/// Só funciona na sessão de quem está usando o PC; por isso não há música quando o servidor roda como serviço.
/// </summary>
public sealed class MediaService(ILogger<MediaService> logger) : BackgroundService
{
    private const int MaxArtworkBytes = 5 * 1024 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(2);

    // Vários programas publicam o título antes da capa, que por um instante ainda é a da faixa anterior.
    private static readonly TimeSpan ArtworkSettleTime = TimeSpan.FromSeconds(5);

    private volatile GlobalSystemMediaTransportControlsSession? _session;
    private volatile MediaInfo? _current;
    private volatile Artwork? _artwork;
    private (string App, string Title, string Artist, string Album) _track;
    private DateTime _trackSince;

    /// <summary>Nulo quando nada está tocando nem pausado.</summary>
    public MediaInfo? Current => _current;

    public Artwork? Artwork => _artwork;

    public async Task SendAsync(string action)
    {
        if (_session is not { } session)
            return;

        var request = action switch
        {
            "media_previous" => session.TrySkipPreviousAsync(),
            "media_next" => session.TrySkipNextAsync(),
            _ => session.TryTogglePlayPauseAsync()
        };
        if (!await request.AsTask().WaitAsync(CallTimeout))
            logger.LogWarning("O programa de mídia não aceitou {Action}.", action);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        if (WindowsServiceHelpers.IsWindowsService())
        {
            logger.LogInformation("Controle de música indisponível: um serviço não enxerga os programas do usuário.");
            return;
        }

        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        var failing = false;
        using var timer = new PeriodicTimer(PollInterval);
        try
        {
            do
            {
                try
                {
                    manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(stoppingToken).WaitAsync(CallTimeout, stoppingToken);
                    await PollAsync(manager, stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // É comum o programa de música fechar entre uma chamada e outra; só a primeira falha vai para o log.
                    if (!failing)
                        logger.LogWarning(ex, "Falha ao ler a mídia do Windows; tentando de novo.");

                    failing = true;
                    manager = null;
                    Clear();
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal.
        }
    }

    private async Task PollAsync(GlobalSystemMediaTransportControlsSessionManager manager, CancellationToken cancellation)
    {
        if (SelectSession(manager) is not { } session || session.GetPlaybackInfo() is not { } playback)
        {
            Clear();
            return;
        }

        var media = await session.TryGetMediaPropertiesAsync().AsTask(cancellation).WaitAsync(CallTimeout, cancellation);
        if (string.IsNullOrWhiteSpace(media?.Title))
        {
            Clear();
            return;
        }

        var track = (session.SourceAppUserModelId, media.Title, media.Artist, media.AlbumTitle);
        if (track != _track)
        {
            _track = track;
            _trackSince = DateTime.UtcNow;
            _artwork = null;
        }

        if (DateTime.UtcNow - _trackSince < ArtworkSettleTime)
            _artwork = await ReadArtworkAsync(media.Thumbnail, cancellation) ?? _artwork;

        var volume = SystemVolume.Read();
        _session = session;
        _current = new MediaInfo(
            media.Title,
            string.IsNullOrWhiteSpace(media.Artist) ? null : media.Artist,
            IsPlaying(session),
            playback.Controls.IsPreviousEnabled,
            playback.Controls.IsNextEnabled,
            _artwork?.Id,
            volume?.Percent,
            volume?.Muted ?? false);
    }

    /// <summary>O que o Windows considera atual, a menos que esteja parado e outro programa esteja tocando.</summary>
    private static GlobalSystemMediaTransportControlsSession? SelectSession(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var current = manager.GetCurrentSession();
        return IsPlaying(current) ? current : manager.GetSessions().FirstOrDefault(IsPlaying) ?? current;
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession? session) =>
        session?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

    private async Task<Artwork?> ReadArtworkAsync(IRandomAccessStreamReference? thumbnail, CancellationToken cancellation)
    {
        if (thumbnail is null)
            return null;

        try
        {
            using var source = await thumbnail.OpenReadAsync().AsTask(cancellation).WaitAsync(CallTimeout, cancellation);
            if (source.Size is 0 or > MaxArtworkBytes)
                return null;

            var data = new byte[source.Size];
            await source.AsStreamForRead().ReadExactlyAsync(data, cancellation);
            var id = Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));
            return new Artwork(id, string.IsNullOrEmpty(source.ContentType) ? "application/octet-stream" : source.ContentType, data);
        }
        catch (Exception ex) when (!cancellation.IsCancellationRequested)
        {
            // Sem capa o painel mostra uma nota musical; não vale derrubar o resto.
            logger.LogDebug(ex, "Capa ilegível.");
            return null;
        }
    }

    private void Clear()
    {
        _session = null;
        _current = null;
        _artwork = null;
        _track = default;
    }
}
