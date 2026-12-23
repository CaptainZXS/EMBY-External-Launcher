using Emby.ApiClient.Model;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services.Internal;

/// <summary>
/// Stable facade for the player view models. Core creates a fresh
/// PlaybackManager for each connected server profile, so this class rebinds
/// the internal engine and forwards messages to whichever manager is current.
/// </summary>
public sealed class AppPlaybackFacade
{
    private readonly ConnectionManager _connection;
    private readonly PlaybackEngineRouter _router;
    private PlaybackManager? _bound;
    private PlaybackManager? _messageSource;

    public AppPlaybackFacade(ConnectionManager connection, PlaybackEngineRouter router)
    {
        _connection = connection;
        _router = router;
        connection.StateChanged += (_, _) => EnsureBound();
    }

    public event EventHandler<string>? Message;

    public PlaybackManager? Current => _connection.Playback;
    public PlaybackSource? ActiveSource => Current?.ActiveSource;
    public PlaybackSessionManager? Session => Current?.Session;

    /// <summary>Register the internal engine with the current Core manager (idempotent).</summary>
    public void EnsureBound()
    {
        var current = Current;
        if (current is null) return;
        if (!ReferenceEquals(_bound, current))
        {
            _bound?.UnregisterEngine(_router);
            current.RegisterEngine(_router);
            _bound = current;
        }
        if (!ReferenceEquals(_messageSource, current))
        {
            if (_messageSource is not null) _messageSource.Message -= OnMessage;
            current.Message += OnMessage;
            _messageSource = current;
        }
    }

    private void OnMessage(object? sender, string message) => Message?.Invoke(this, message);

    public Task<bool> StartWithOptionsAsync(BaseItemDto item, long? startTicks, string? mediaSourceId,
        int? audioStreamIndex, int? subtitleStreamIndex, bool forceTranscode, CancellationToken ct = default,
        double? startFraction = null)
    {
        EnsureBound();
        return Current?.StartWithOptionsAsync(item, startTicks, mediaSourceId, audioStreamIndex,
            subtitleStreamIndex, forceTranscode, ct, null, startFraction) ?? Task.FromResult(false);
    }

    public Task StopAsync(CancellationToken ct = default) => Current?.StopAsync(ct) ?? Task.CompletedTask;
    public Task SeekAsync(long ticks, CancellationToken ct = default) => Current?.SeekAsync(ticks, ct) ?? Task.CompletedTask;
    public Task SetPausedAsync(bool paused, CancellationToken ct = default) => Current?.SetPausedAsync(paused, ct) ?? Task.CompletedTask;
    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default) =>
        Current?.SetVolumeAsync(level, muted, ct) ?? Task.CompletedTask;
    public Task SetVolumeLiveAsync(int level, bool muted, CancellationToken ct = default) =>
        Current?.SetVolumeLiveAsync(level, muted, ct) ?? Task.CompletedTask;
    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default) =>
        Current?.SetRateAsync(rate, ct) ?? Task.FromResult(false);
    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default) =>
        Current?.SelectAudioTrackAsync(index, ct) ?? Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default) =>
        Current?.SelectSubtitleTrackAsync(index, ct) ?? Task.CompletedTask;
}
