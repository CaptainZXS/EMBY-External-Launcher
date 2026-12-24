using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Owns the Emby lifecycle of exactly one playback session, independent of the
/// playback engine. Every report is first persisted to the transactional
/// playback outbox and is only marked Acknowledged after Emby accepts it.
/// </summary>
public sealed class PlaybackSessionManager : IDisposable
{
    private static readonly long MinimumProgressDeltaTicks = TimeSpan.FromSeconds(5).Ticks;
    private static readonly long StaleConflictDeltaTicks = TimeSpan.FromSeconds(2).Ticks;

    private readonly EmbyApiClient _api;
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly PlaybackReportQueue _queue;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly CancellationTokenSource _retryCts = new();
    private readonly Task _retryTask;

    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private Func<CancellationToken, Task<PlaybackStatusSnapshot?>>? _statusProvider;
    private readonly object _backgroundFlushSync = new();
    private Task? _backgroundFlushTask;
    private bool _backgroundFlushRequested;

    private BaseItemDto? _item;
    private PlaybackStartInfo? _checkIn;
    private PlaybackStateKind _lastState = PlaybackStateKind.None;
    private string _playSessionId = Guid.NewGuid().ToString("N");
    private bool _stopRequested;
    private bool _stopAcknowledged;
    private bool _disposed;
    private DateTime _lastProgressReportUtc = DateTime.MinValue;
    private long _lastReportedPositionTicks;

    public event EventHandler<PlaybackSessionEventArgs>? StateChanged;

    public bool HasSession => _checkIn is not null && !_stopRequested;
    public bool StopReportAcknowledged => _stopAcknowledged;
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
    public int PendingReportCount => _queue.GetPendingCount();

    public PlaybackSessionManager(EmbyApiClient api, AppLogger logger, SettingsManager settings)
    {
        _api = api;
        _logger = logger;
        _settings = settings;
        _queue = settings.PlaybackQueue;
        // Replay reports left by an interrupted session and keep retrying
        // pending operations while this connection remains active.
        _ = FlushPendingReportsAsync(dueOnly: false, CancellationToken.None);
        _retryTask = Task.Run(() => RetryLoopAsync(_retryCts.Token));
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
        bool isMuted = false,
        bool flushReports = true)
    {
        StopPolling();
        if (HasSession) await StopAsync(null, false, ct, flushReports).ConfigureAwait(false);

        PendingPlaybackReport? report = null;
        bool queuedSuccess = false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _stopRequested = false;
            _stopAcknowledged = false;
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

            report = BuildReport(PlaybackReportKind.Start, _checkIn, null, startTicks, failed: false);
            var queued = await _queue.EnqueueAsync(report, ct).ConfigureAwait(false);
            queuedSuccess = queued.Success;
        }
        finally { _gate.Release(); }

        if (statusProvider is not null)
        {
            _pollCts = new CancellationTokenSource();
            _pollTask = PollAsync(_pollCts.Token);
        }
        _logger.Info("Playback", $"Session started: {item.Name} ({source.Method}, session {_playSessionId}).");
        Raise(PlaybackStateKind.Playing, startTicks);

        if (report is not null)
            await DeliverReportAsync(report, queuedSuccess, flushReports, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Push engine-reported state (position, pause, volume). This is the path
    /// used by the internal video/audio players; it never blocks the UI on a
    /// network retry because reports are queued first.
    /// </summary>
    public async Task PushStatusAsync(PlaybackStatusSnapshot status, CancellationToken ct = default)
    {
        if (!HasSession) return;
        PendingPlaybackReport? report = null;
        var queuedSuccess = false;
        PlaybackStateKind? raiseState = null;
        var raisePosition = status.PositionTicks;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            Apply(status);
            if (status.State is PlaybackStateKind.Failed or PlaybackStateKind.Stopped or PlaybackStateKind.Completed)
            {
                (report, queuedSuccess) = await EnqueueStopReportLockedAsync(
                    Math.Max(0, status.PositionTicks), failed: status.State == PlaybackStateKind.Failed, ct)
                    .ConfigureAwait(false);
                raiseState = status.State == PlaybackStateKind.Failed
                    ? PlaybackStateKind.Failed : PlaybackStateKind.Stopped;
            }
            else if (status.State == PlaybackStateKind.Opening)
            {
                raiseState = status.State;
            }
            else
            {
                var paused = status.State == PlaybackStateKind.Paused;
                var evt = paused != (_lastState == PlaybackStateKind.Paused)
                    ? (paused ? ProgressEvent.Pause : ProgressEvent.Unpause)
                    : ProgressEvent.TimeUpdate;
                _lastState = status.State;
                (report, queuedSuccess) = await PrepareProgressReportLockedAsync(
                    evt, status.PositionTicks, force: false, ct).ConfigureAwait(false);
                raiseState = status.State;
            }
        }
        finally { _gate.Release(); }

        if (raiseState is { } state) Raise(state, raisePosition);
        if (report is not null)
            await DeliverReportAsync(report, queuedSuccess, flushReports: true, ct).ConfigureAwait(false);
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
    /// End the session. The stop report is persisted first, then attempted; it
    /// is only marked acknowledged when Emby accepts it. Failed stops remain
    /// queued for replay after reconnect/restart.
    /// </summary>
    public async Task StopAsync(long? finalPosition, bool completed, CancellationToken ct = default,
        bool flushReports = true)
    {
        StopPolling();
        PendingPlaybackReport? report = null;
        var queuedSuccess = false;
        var position = finalPosition ?? PositionTicks;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!HasSession) return;
            position = finalPosition ?? PositionTicks;
            (report, queuedSuccess) = await EnqueueStopReportLockedAsync(position, failed: false, ct)
                .ConfigureAwait(false);
        }
        finally { _gate.Release(); }

        if (report is null) return;
        Raise(PlaybackStateKind.Stopped, position);
        if (completed) Raise(PlaybackStateKind.Completed, position);
        await DeliverReportAsync(report, queuedSuccess, flushReports, ct).ConfigureAwait(false);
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
        if (checkIn is null || _stopRequested) return;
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

        var report = BuildReport(PlaybackReportKind.Progress, checkIn, evt, positionTicks, failed: false);
        var queued = await _queue.EnqueueAsync(report, ct).ConfigureAwait(false);
        if (queued.Success)
        {
            await FlushPendingReportsAsync(dueOnly: false, ct).ConfigureAwait(false);
            return;
        }

        // If the outbox is unavailable, try the direct API and surface the
        // failure in logs/diagnostics rather than silently dropping it.
        try
        {
            await _api.ReportPlaybackProgressAsync(ToProgressInfo(report), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("Playback", "Progress report failed and could not be queued: " + ex.Message);
        }
        return;
    }

    /// <summary>
    /// Queue a progress report durably under the session gate without waiting
    /// for network I/O. The report is delivered by the caller after the gate is
    /// released so playback switching never blocks on Emby HTTP latency.
    /// </summary>
    private async Task<(PendingPlaybackReport? Report, bool Queued)> PrepareProgressReportLockedAsync(
        ProgressEvent evt, long positionTicks, bool force, CancellationToken ct)
    {
        var checkIn = _checkIn;
        if (checkIn is null || _stopRequested) return (null, false);
        if (!_settings.Current.Playback.SyncProgress) return (null, false);

        var now = DateTime.UtcNow;
        if (evt == ProgressEvent.TimeUpdate && !force)
        {
            var interval = TimeSpan.FromSeconds(Math.Max(2, _settings.Current.ProgressIntervalSeconds));
            var isPaused = _lastState == PlaybackStateKind.Paused || checkIn.IsPaused == true;
            if (isPaused) return (null, false);
            if (now - _lastProgressReportUtc < interval) return (null, false);
            if (Math.Abs(positionTicks - _lastReportedPositionTicks) < MinimumProgressDeltaTicks) return (null, false);
        }

        _lastProgressReportUtc = now;
        _lastReportedPositionTicks = positionTicks;
        checkIn.PositionTicks = positionTicks;

        var report = BuildReport(PlaybackReportKind.Progress, checkIn, evt, positionTicks, failed: false);
        var queued = await _queue.EnqueueAsync(report, ct).ConfigureAwait(false);
        return (report, queued.Success);
    }

    private async Task<(PendingPlaybackReport? Report, bool Queued)> EnqueueStopReportLockedAsync(
        long position, bool failed, CancellationToken ct)
    {
        if (_checkIn is null || _stopRequested) return (null, false);
        var remember = _settings.Current.Playback.RememberPosition;
        var report = BuildReport(PlaybackReportKind.Stop, _checkIn, null, remember ? position : 0, failed);
        var queued = await _queue.EnqueueAsync(report, ct).ConfigureAwait(false);

        _stopRequested = true;
        _stopAcknowledged = false;
        _item = null;
        _checkIn = null;
        _statusProvider = null;
        _lastState = PlaybackStateKind.Stopped;
        return (report, queued.Success);
    }

    private async Task DeliverReportAsync(PendingPlaybackReport report, bool queued,
        bool flushReports, CancellationToken ct)
    {
        if (queued)
        {
            if (flushReports)
            {
                await FlushPendingReportsAsync(dueOnly: false, ct).ConfigureAwait(false);
                if (report.Kind == PlaybackReportKind.Stop)
                {
                    var rows = _queue.GetReportsForSession(report.ProfileId, report.PlaySessionId);
                    _stopAcknowledged = rows.Any(r => r.Kind == PlaybackReportKind.Stop &&
                        string.Equals(r.Status, PlaybackReportStatus.Acknowledged.ToString(),
                            StringComparison.OrdinalIgnoreCase));
                }
            }
            else
            {
                QueueBackgroundFlush();
            }
            return;
        }

        // Database unavailable: still attempt the report directly but never
        // block a switch indefinitely when flushReports is false.
        if (flushReports)
        {
            await SendDirectReportAsync(report, ct).ConfigureAwait(false);
        }
        else
        {
            _ = Task.Run(() => SendDirectReportAsync(report, CancellationToken.None));
        }
    }

    private async Task SendDirectReportAsync(PendingPlaybackReport report, CancellationToken ct)
    {
        try
        {
            switch (report.Kind)
            {
                case PlaybackReportKind.Start:
                    await _api.ReportPlaybackStartAsync(ToStartInfo(report), ct).ConfigureAwait(false);
                    break;
                case PlaybackReportKind.Progress:
                    await _api.ReportPlaybackProgressAsync(ToProgressInfo(report), ct).ConfigureAwait(false);
                    break;
                case PlaybackReportKind.Stop:
                    await _api.ReportPlaybackStoppedAsync(ToStopInfo(report), ct).ConfigureAwait(false);
                    _stopAcknowledged = true;
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("Playback", $"Playback {report.Kind} report failed and could not be queued: {ex.Message}");
        }
    }

    private void QueueBackgroundFlush()
    {
        lock (_backgroundFlushSync)
        {
            if (_disposed) return;
            if (_backgroundFlushTask is { IsCompleted: false })
            {
                _backgroundFlushRequested = true;
                return;
            }
            _backgroundFlushRequested = false;
            _backgroundFlushTask = Task.Run(BackgroundFlushLoopAsync);
        }
    }

    private async Task BackgroundFlushLoopAsync()
    {
        while (true)
        {
            try { await FlushPendingReportsAsync(dueOnly: false, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { _logger.Debug("Playback", "Background playback report flush: " + ex.Message); }
            lock (_backgroundFlushSync)
            {
                if (_disposed || !_backgroundFlushRequested) return;
                _backgroundFlushRequested = false;
            }
        }
    }

    private PendingPlaybackReport BuildReport(PlaybackReportKind kind, PlaybackStartInfo checkIn,
        ProgressEvent? progressEvent, long positionTicks, bool failed)
    {
        var profile = _settings.ActiveProfile;
        return new PendingPlaybackReport
        {
            ProfileId = _settings.Current.ActiveProfileId ?? profile?.Id ?? string.Empty,
            ServerId = profile?.ServerId,
            UserId = _api.UserId ?? profile?.UserId,
            ItemId = checkIn.ItemId ?? string.Empty,
            MediaSourceId = checkIn.MediaSourceId,
            PlaySessionId = checkIn.PlaySessionId ?? _playSessionId,
            Kind = kind,
            EventName = progressEvent?.ToString(),
            PositionTicks = positionTicks,
            RunTimeTicks = checkIn.RunTimeTicks,
            PlayMethod = (int)checkIn.PlayMethod,
            CanSeek = checkIn.CanSeek == true,
            IsPaused = checkIn.IsPaused == true,
            IsMuted = checkIn.IsMuted == true,
            Failed = failed,
            VolumeLevel = checkIn.VolumeLevel,
            AudioStreamIndex = checkIn.AudioStreamIndex,
            SubtitleStreamIndex = checkIn.SubtitleStreamIndex,
            CreatedUtc = DateTime.UtcNow
        };
    }

    private static PlayMethod ParsePlayMethod(int? value) =>
        value is { } v && Enum.IsDefined(typeof(PlayMethod), v) ? (PlayMethod)v : PlayMethod.DirectStream;

    private static PlaybackStartInfo ToStartInfo(PendingPlaybackReport report) => new()
    {
        ItemId = report.ItemId,
        MediaSourceId = report.MediaSourceId,
        PlayMethod = ParsePlayMethod(report.PlayMethod),
        CanSeek = report.CanSeek,
        PositionTicks = report.PositionTicks,
        RunTimeTicks = report.RunTimeTicks,
        PlaySessionId = report.PlaySessionId,
        VolumeLevel = report.VolumeLevel,
        IsMuted = report.IsMuted,
        IsPaused = report.IsPaused,
        AudioStreamIndex = report.AudioStreamIndex,
        SubtitleStreamIndex = report.SubtitleStreamIndex
    };

    private static PlaybackProgressInfo ToProgressInfo(PendingPlaybackReport report)
    {
        var evt = Enum.TryParse<ProgressEvent>(report.EventName, true, out var parsed)
            ? parsed
            : ProgressEvent.TimeUpdate;
        return new PlaybackProgressInfo
        {
            ItemId = report.ItemId,
            MediaSourceId = report.MediaSourceId,
            PlayMethod = ParsePlayMethod(report.PlayMethod),
            CanSeek = report.CanSeek,
            IsPaused = report.IsPaused,
            IsMuted = report.IsMuted,
            PositionTicks = report.PositionTicks,
            RunTimeTicks = report.RunTimeTicks,
            VolumeLevel = report.VolumeLevel,
            AudioStreamIndex = report.AudioStreamIndex,
            SubtitleStreamIndex = report.SubtitleStreamIndex,
            PlaySessionId = report.PlaySessionId,
            EventName = evt
        };
    }

    private static PlaybackStopInfo ToStopInfo(PendingPlaybackReport report) => new()
    {
        ItemId = report.ItemId,
        MediaSourceId = report.MediaSourceId,
        PositionTicks = report.PositionTicks,
        PlaySessionId = report.PlaySessionId,
        Failed = report.Failed
    };

    /// <summary>
    /// Sends queued reports for the current profile in deterministic order.
    /// Progress/stop rows created before this process started are checked
    /// against the server's current user data first so a stale local report
    /// cannot overwrite a newer position recorded by another client.
    /// </summary>
    public async Task<bool> FlushPendingReportsAsync(bool dueOnly = false, CancellationToken ct = default)
    {
        if (_disposed && ct.IsCancellationRequested) return false;
        await _flushGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var profileId = _settings.Current.ActiveProfileId ?? _settings.ActiveProfile?.Id ?? string.Empty;
            var reports = await _queue.GetPendingAsync(profileId, dueOnly, false, ct).ConfigureAwait(false);
            if (reports.Count == 0) return true;
            var blockedSessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allSent = true;
            foreach (var report in reports)
            {
                if (blockedSessions.Contains(report.PlaySessionId)) continue;
                if (!ContextMatches(report))
                {
                    // The profile now belongs to a different user/server; never
                    // submit an old account's report under the new session.
                    await _queue.MarkSupersededAsync(report.Id,
                        "Skipped report: account or server context changed.", ct).ConfigureAwait(false);
                    continue;
                }

                if (report.CreatedUtc < _startedUtc && report.Kind != PlaybackReportKind.Start)
                {
                    try
                    {
                        if (await IsStaleAgainstServerAsync(report, ct).ConfigureAwait(false))
                        {
                            await _queue.MarkSupersededAsync(report.Id,
                                "Skipped stale report: server position is newer.", ct).ConfigureAwait(false);
                            continue;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        // Could not verify current server state: keep the report
                        // for a later retry instead of risking a regression.
                        allSent = false;
                        blockedSessions.Add(report.PlaySessionId);
                        await _queue.MarkRetryAsync(report.Id, ex.Message, NextAttempt(report.AttemptCount + 1), ct)
                            .ConfigureAwait(false);
                        continue;
                    }
                }

                var sending = await _queue.MarkSendingAsync(report.Id, ct).ConfigureAwait(false);
                if (!sending.Success)
                {
                    allSent = false;
                    blockedSessions.Add(report.PlaySessionId);
                    continue;
                }

                try
                {
                    await SendReportAsync(report, ct).ConfigureAwait(false);
                    await _queue.MarkAcknowledgedAsync(report.Id, ct).ConfigureAwait(false);
                    if (report.Kind == PlaybackReportKind.Stop &&
                        string.Equals(report.PlaySessionId, _playSessionId, StringComparison.OrdinalIgnoreCase))
                        _stopAcknowledged = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    await _queue.MarkRetryAsync(report.Id, "Cancelled", NextAttempt(report.AttemptCount + 1),
                        CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex)
                {
                    allSent = false;
                    blockedSessions.Add(report.PlaySessionId);
                    var attempts = report.AttemptCount + 1;
                    await _queue.MarkRetryAsync(report.Id, ex.Message, NextAttempt(attempts), ct).ConfigureAwait(false);
                    _logger.Warning("Playback",
                        $"Playback report {report.Kind} failed (attempt {attempts}); retained for retry: {ex.Message}");
                }
            }
            return allSent;
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private bool ContextMatches(PendingPlaybackReport report)
    {
        var profile = _settings.ActiveProfile;
        var currentServer = profile?.ServerId;
        var currentUser = _api.UserId ?? profile?.UserId;
        if (!string.IsNullOrWhiteSpace(report.ServerId) && !string.IsNullOrWhiteSpace(currentServer) &&
            !string.Equals(report.ServerId, currentServer, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(report.UserId) && !string.IsNullOrWhiteSpace(currentUser) &&
            !string.Equals(report.UserId, currentUser, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private async Task<bool> IsStaleAgainstServerAsync(PendingPlaybackReport report, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(report.ItemId)) return false;
        var item = await _api.GetItemAsync(report.ItemId, ct).ConfigureAwait(false);
        if (item?.UserData is null) return false;
        var serverPosition = item.UserData.PlaybackPositionTicks ?? 0;
        if (report.PositionTicks <= 0) return false;
        return serverPosition > report.PositionTicks + StaleConflictDeltaTicks;
    }

    private async Task SendReportAsync(PendingPlaybackReport report, CancellationToken ct)
    {
        switch (report.Kind)
        {
            case PlaybackReportKind.Start:
                await _api.ReportPlaybackStartAsync(ToStartInfo(report), ct).ConfigureAwait(false);
                break;
            case PlaybackReportKind.Progress:
                await _api.ReportPlaybackProgressAsync(ToProgressInfo(report), ct).ConfigureAwait(false);
                break;
            case PlaybackReportKind.Stop:
                await _api.ReportPlaybackStoppedAsync(ToStopInfo(report), ct).ConfigureAwait(false);
                break;
        }
    }

    private static DateTime NextAttempt(int attemptCount)
    {
        var seconds = Math.Min(60, Math.Pow(2, Math.Clamp(attemptCount, 1, 6)));
        return DateTime.UtcNow.AddSeconds(seconds);
    }

    private async Task RetryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                if (_queue.GetPendingCount() > 0)
                    await FlushPendingReportsAsync(dueOnly: true, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _logger.Debug("Playback", "Playback report retry loop: " + ex.Message);
            }
        }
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
        try { _retryCts.Cancel(); } catch { /* best effort */ }
        // Persist the final stop synchronously if the owner did not already
        // call StopAsync. The API attempt happens without blocking shutdown;
        // the row is durable and will be retried on the next connection.
        if (HasSession)
        {
            try
            {
                if (_gate.Wait(TimeSpan.FromMilliseconds(500)))
                {
                    try
                    {
                        var checkIn = _checkIn;
                        if (checkIn is not null && !_stopRequested)
                        {
                            var remember = _settings.Current.Playback.RememberPosition;
                            var position = remember ? PositionTicks : 0;
                            var report = BuildReport(PlaybackReportKind.Stop, checkIn, null, position, false);
                            _queue.EnqueueAsync(report, CancellationToken.None).GetAwaiter().GetResult();
                            _stopRequested = true;
                        }
                        _checkIn = null;
                        _item = null;
                        _statusProvider = null;
                        _lastState = PlaybackStateKind.Stopped;
                    }
                    finally { _gate.Release(); }
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", "Could not queue final stop during dispose: " + ex.Message); }
        }
        try { _retryCts.Dispose(); } catch { /* ignore */ }
    }
}
