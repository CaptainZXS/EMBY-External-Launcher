using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Owns the Emby lifecycle of exactly one playback session, independent of the
/// playback engine. Internal video/audio players and legacy external adapters
/// all report through this class, so start/progress/pause/stop cannot conflict
/// and a stop is never reported twice.
/// </summary>
public sealed class PlaybackSessionManager : IDisposable
{
    private static readonly long MinimumProgressDeltaTicks = TimeSpan.FromSeconds(5).Ticks;

    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private Func<CancellationToken, Task<PlaybackStatusSnapshot?>>? _statusProvider;

    private BaseItemDto? _item;
    private PlaybackStartInfo? _checkIn;
    private PlaybackStateKind _lastState = PlaybackStateKind.None;
    private string _playSessionId = Guid.NewGuid().ToString("N");
    private bool _stopReported;
    private bool _disposed;
    private DateTime _lastProgressReportUtc = DateTime.MinValue;
    private long _lastReportedPositionTicks;

    public event EventHandler<PlaybackSessionEventArgs>? StateChanged;

    public bool HasSession => _checkIn is not null && !_stopReported;
    public BaseItemDto? CurrentItem => _item;
    public string PlaySessionId => _playSessionId;
    public PlayMethod PlayMethod => _checkIn?.PlayMethod ?? PlayMethod.DirectStream;
    public string MediaSourceId => _checkIn?.MediaSourceId ?? string.Empty;
    public long PositionTicks => _checkIn?.PositionTicks ?? 0;
    public long RunTimeTicks { get; private set; }
    public bool IsPaused => _lastState == PlaybackStateKind.Paused;
    public int VolumeLevel { get; private set; } = 100;
    public bool IsMuted { get; private set; }
    public int? AudioStreamIndex { get; private set; }
    public int? SubtitleStreamIndex { get; private set; }

    public PlaybackSessionManager(EmbyApiClient api, AppLogger logger, SettingsManager settings)
    {
        _api = api;
        _logger = logger;
        _settings = settings;
    }

    /// <summary>
    /// Begins a new session. Any previous session is stopped first so Emby
    /// never receives two overlapping PlaySessionId values from this client.
    /// </summary>
    public async Task StartAsync(
        BaseItemDto item,
        PlaybackSource source,
        long startTicks,
        Func<CancellationToken, Task<PlaybackStatusSnapshot?>>? statusProvider = null,
        CancellationToken ct = default,
        int volumeLevel = 100,
        bool isMuted = false)
    {
        StopPolling();
        if (HasSession) await StopAsync(null, false, ct).ConfigureAwait(false);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _stopReported = false;
            _lastState = PlaybackStateKind.Opening;
            _item = item;
            // Use the server-negotiated PlaySessionId from PlaybackInfo whenever
            // available; only generate a local one for legacy/fallback paths.
            _playSessionId = string.IsNullOrWhiteSpace(source.PlaySessionId)
                ? Guid.NewGuid().ToString("N")
                : source.PlaySessionId!;
            RunTimeTicks = source.RunTimeTicks;
            _statusProvider = statusProvider;
            VolumeLevel = Math.Clamp(volumeLevel, 0, 100);
            IsMuted = isMuted;
            AudioStreamIndex = source.DefaultAudioIndex;
            SubtitleStreamIndex = source.DefaultSubtitleIndex;
            _lastReportedPositionTicks = startTicks;
            _lastProgressReportUtc = DateTime.UtcNow;

            _checkIn = new PlaybackStartInfo
            {
                ItemId = source.ItemId,
                MediaSourceId = string.IsNullOrWhiteSpace(source.MediaSourceId) ? null : source.MediaSourceId,
                PlayMethod = source.Method,
                CanSeek = source.CanSeek,
                PositionTicks = startTicks,
                RunTimeTicks = source.RunTimeTicks > 0 ? source.RunTimeTicks : null,
                PlaySessionId = _playSessionId,
                VolumeLevel = VolumeLevel,
                IsMuted = IsMuted,
                IsPaused = false,
                AudioStreamIndex = AudioStreamIndex,
                SubtitleStreamIndex = SubtitleStreamIndex
            };

            await _api.ReportPlaybackStartAsync(_checkIn, ct).ConfigureAwait(false);
            _logger.Info("Playback", $"Session started: {item.Name} ({source.Method}, session {_playSessionId}).");
            Raise(PlaybackStateKind.Playing, startTicks);
        }
        finally { _gate.Release(); }

        if (statusProvider is not null)
        {
            _pollCts = new CancellationTokenSource();
            _pollTask = PollAsync(_pollCts.Token);
        }
    }

    /// <summary>
    /// Push engine-reported state (position, pause, volume). This is the path
    /// used by the internal video/audio players; it never blocks the UI.
    /// </summary>
    public async Task PushStatusAsync(PlaybackStatusSnapshot status, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            Apply(status);
            if (status.State == PlaybackStateKind.Failed)
            {
                await ReportStopLockedAsync(Math.Max(0, status.PositionTicks), failed: true, ct).ConfigureAwait(false);
                Raise(PlaybackStateKind.Failed, status.PositionTicks);
                return;
            }
            if (status.State is PlaybackStateKind.Stopped or PlaybackStateKind.Completed)
            {
                await ReportStopLockedAsync(Math.Max(0, status.PositionTicks), failed: false, ct).ConfigureAwait(false);
                return;
            }
            if (status.State == PlaybackStateKind.Opening)
            {
                Raise(status.State, status.PositionTicks);
                return;
            }

            var paused = status.State == PlaybackStateKind.Paused;
            var evt = paused != (_lastState == PlaybackStateKind.Paused)
                ? (paused ? ProgressEvent.Pause : ProgressEvent.Unpause)
                : ProgressEvent.TimeUpdate;
            _lastState = status.State;
            await ReportProgressLockedAsync(evt, status.PositionTicks, force: false, ct).ConfigureAwait(false);
            Raise(status.State, status.PositionTicks);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Report a pause/resume transition from a UI command.</summary>
    public async Task SetPausedAsync(bool paused, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            if (_lastState == (paused ? PlaybackStateKind.Paused : PlaybackStateKind.Playing)) return;
            _lastState = paused ? PlaybackStateKind.Paused : PlaybackStateKind.Playing;
            if (_checkIn is not null) _checkIn.IsPaused = paused;
            await ReportProgressLockedAsync(
                paused ? ProgressEvent.Pause : ProgressEvent.Unpause,
                PositionTicks, force: true, ct).ConfigureAwait(false);
            Raise(_lastState, PositionTicks);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Report an explicit seek immediately so Emby stays in sync.</summary>
    public async Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_checkIn is not null) _checkIn.PositionTicks = ticks;
            _lastReportedPositionTicks = ticks;
            await ReportProgressLockedAsync(ProgressEvent.TimeUpdate, ticks, force: true, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Report volume/mute changes without duplicating a stop.</summary>
    public async Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            level = Math.Clamp(level, 0, 100);
            if (level == VolumeLevel && muted == IsMuted) return;
            VolumeLevel = level;
            IsMuted = muted;
            if (_checkIn is not null)
            {
                _checkIn.VolumeLevel = level;
                _checkIn.IsMuted = muted;
            }
            await ReportProgressLockedAsync(ProgressEvent.VolumeChange, PositionTicks, force: true, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Record the selected audio stream index and notify Emby.</summary>
    public async Task SetAudioStreamIndexAsync(int? index, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession || AudioStreamIndex == index) return;
            AudioStreamIndex = index;
            if (_checkIn is not null) _checkIn.AudioStreamIndex = index;
            await ReportProgressLockedAsync(ProgressEvent.TimeUpdate, PositionTicks, force: true, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Record the selected subtitle stream index and notify Emby.</summary>
    public async Task SetSubtitleStreamIndexAsync(int? index, CancellationToken ct = default)
    {
        if (!HasSession) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession || SubtitleStreamIndex == index) return;
            SubtitleStreamIndex = index;
            if (_checkIn is not null) _checkIn.SubtitleStreamIndex = index;
            await ReportProgressLockedAsync(ProgressEvent.TimeUpdate, PositionTicks, force: true, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// End the session. Safe to call from UI close, natural completion and
    /// Dispose: the stop report is emitted at most once.
    /// </summary>
    public async Task StopAsync(long? finalPosition, bool completed, CancellationToken ct = default)
    {
        StopPolling();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            await ReportStopLockedAsync(finalPosition ?? PositionTicks, failed: false, ct).ConfigureAwait(false);
            if (completed) Raise(PlaybackStateKind.Completed, finalPosition ?? PositionTicks);
        }
        finally { _gate.Release(); }
    }

    private void Apply(PlaybackStatusSnapshot status)
    {
        RunTimeTicks = status.DurationTicks > 0 ? status.DurationTicks : RunTimeTicks;
        VolumeLevel = Math.Clamp(status.VolumeLevel, 0, 100);
        IsMuted = status.IsMuted;
        if (_checkIn is not null)
        {
            if (status.PositionTicks >= 0) _checkIn.PositionTicks = status.PositionTicks;
            _checkIn.IsPaused = status.State == PlaybackStateKind.Paused;
            _checkIn.IsMuted = status.IsMuted;
            _checkIn.VolumeLevel = status.VolumeLevel;
            _checkIn.CanSeek = status.CanSeek;
            _checkIn.RunTimeTicks = RunTimeTicks > 0 ? RunTimeTicks : _checkIn.RunTimeTicks;
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        var interval = Math.Max(2, _settings.Current.ProgressIntervalSeconds);
        while (!ct.IsCancellationRequested && HasSession)
        {
            try
            {
                var provider = _statusProvider;
                if (provider is null) return;
                var status = await provider(ct).ConfigureAwait(false);
                if (status is not null) await PushStatusAsync(status, ct).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _logger.Warning("Playback", $"Progress poll failed: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task ReportProgressLockedAsync(ProgressEvent evt, long positionTicks,
        bool force, CancellationToken ct)
    {
        var checkIn = _checkIn;
        if (checkIn is null || _stopReported) return;
        if (!_settings.Current.Playback.SyncProgress) return;

        var now = DateTime.UtcNow;
        if (evt == ProgressEvent.TimeUpdate && !force)
        {
            var interval = TimeSpan.FromSeconds(Math.Max(2, _settings.Current.ProgressIntervalSeconds));
            var isPaused = _lastState == PlaybackStateKind.Paused || checkIn.IsPaused == true;
            if (isPaused) return;
            if (now - _lastProgressReportUtc < interval) return;
            if (Math.Abs(positionTicks - _lastReportedPositionTicks) < MinimumProgressDeltaTicks) return;
        }

        _lastProgressReportUtc = now;
        _lastReportedPositionTicks = positionTicks;
        checkIn.PositionTicks = positionTicks;

        var body = new PlaybackProgressInfo
        {
            ItemId = checkIn.ItemId,
            MediaSourceId = checkIn.MediaSourceId,
            PlayMethod = checkIn.PlayMethod,
            CanSeek = checkIn.CanSeek,
            IsPaused = checkIn.IsPaused,
            IsMuted = checkIn.IsMuted,
            PositionTicks = positionTicks,
            RunTimeTicks = checkIn.RunTimeTicks,
            VolumeLevel = checkIn.VolumeLevel,
            AudioStreamIndex = checkIn.AudioStreamIndex,
            SubtitleStreamIndex = checkIn.SubtitleStreamIndex,
            PlaySessionId = checkIn.PlaySessionId,
            EventName = evt
        };
        try { await _api.ReportPlaybackProgressAsync(body, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _logger.Warning("Playback", $"Progress report failed: {ex.Message}"); }
    }

    private async Task ReportStopLockedAsync(long position, bool failed, CancellationToken ct)
    {
        if (_checkIn is null || _stopReported) return;
        _stopReported = true;
        var remember = _settings.Current.Playback.RememberPosition;
        try
        {
            await _api.ReportPlaybackStoppedAsync(new PlaybackStopInfo
            {
                ItemId = _checkIn.ItemId,
                MediaSourceId = _checkIn.MediaSourceId,
                PositionTicks = remember ? position : 0,
                PlaySessionId = _checkIn.PlaySessionId,
                Failed = failed
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* shutting down; nothing else to send */ }
        catch (Exception ex) { _logger.Warning("Playback", $"Stop report failed: {ex.Message}"); }

        _item = null;
        _checkIn = null;
        _statusProvider = null;
        _lastState = PlaybackStateKind.Stopped;
        Raise(PlaybackStateKind.Stopped, position);
    }

    private void StopPolling()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;
        _pollTask = null;
        _statusProvider = null;
    }

    private void Raise(PlaybackStateKind state, long position) =>
        StateChanged?.Invoke(this, new PlaybackSessionEventArgs
        {
            Item = _item,
            State = state,
            PositionTicks = position,
            DurationTicks = RunTimeTicks
        });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopPolling();
        if (HasSession) _ = StopAsync(null, false, CancellationToken.None);
        _gate.Dispose();
    }
}
