using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services.Internal;

/// <summary>
/// Registered once with Core's PlaybackManager. Routes commands to whichever
/// in-app engine (video or audio) is currently active, so only one primary
/// playback session exists at a time.
/// </summary>
public sealed class PlaybackEngineRouter : IPlaybackEngine
{
    private IPlaybackEngine? _active;

    public IPlaybackEngine? Active => _active;
    public bool IsPlaying => _active?.IsPlaying ?? false;
    public bool SupportsInitialPosition => _active?.SupportsInitialPosition ?? false;

    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged;
    public event EventHandler<string>? Error;

    public void SetActive(IPlaybackEngine? engine)
    {
        if (ReferenceEquals(_active, engine)) return;
        if (_active is not null)
        {
            _active.StatusChanged -= OnStatus;
            _active.Error -= OnError;
        }
        _active = engine;
        if (_active is not null)
        {
            _active.StatusChanged += OnStatus;
            _active.Error += OnError;
        }
    }

    private void OnStatus(object? sender, PlaybackStatusSnapshot status) => StatusChanged?.Invoke(this, status);
    private void OnError(object? sender, string message) => Error?.Invoke(this, message);

    public PlaybackStatusSnapshot Snapshot() =>
        _active?.Snapshot() ?? new PlaybackStatusSnapshot { State = PlaybackStateKind.Stopped };

    public Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default) =>
        _active?.PlayAsync(source, startTicks, ct) ?? Task.FromResult(false);
    public Task PauseAsync(CancellationToken ct = default) => _active?.PauseAsync(ct) ?? Task.CompletedTask;
    public Task ResumeAsync(CancellationToken ct = default) => _active?.ResumeAsync(ct) ?? Task.CompletedTask;
    public Task StopAsync(CancellationToken ct = default) => _active?.StopAsync(ct) ?? Task.CompletedTask;
    public Task SeekAsync(long ticks, CancellationToken ct = default) => _active?.SeekAsync(ticks, ct) ?? Task.CompletedTask;
    public Task<bool> TrySeekAsync(long ticks, CancellationToken ct = default) =>
        _active?.TrySeekAsync(ticks, ct) ?? Task.FromResult(false);
    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default) =>
        _active?.SetVolumeAsync(level, muted, ct) ?? Task.CompletedTask;
    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default) =>
        _active?.SelectAudioTrackAsync(index, ct) ?? Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default) =>
        _active?.SelectSubtitleTrackAsync(index, ct) ?? Task.CompletedTask;
    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default) =>
        _active?.SetRateAsync(rate, ct) ?? Task.FromResult(false);
}
