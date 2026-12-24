using EmbyLauncher.Core.Services;
using LibVLCSharp.Shared;

namespace EmbyLauncher.App.Services.Internal;

/// <summary>
/// In-app playback engine backed by the native LibVLC library shipped with the
/// application. One instance renders video, another renders audio; both push
/// status snapshots into the shared Core playback session.
///
/// Lifecycle rules:
/// - Native LibVLC stop/play/seek operations never run on the WPF UI thread.
/// - Only one native switch runs at a time (<see cref="_nativeLock"/>).
/// - LibVLC callbacks never call back into LibVLC; they only schedule a
///   background status pump, so a callback can never deadlock a switch.
/// - Events from the previous media are suppressed during a switch and stale
///   epoch events are dropped.
/// </summary>
public sealed class LibVlcEngine : IPlaybackEngine, IDisposable
{
    private const long TicksPerMillisecond = 10_000;
    private static readonly TimeSpan StatusPushInterval = TimeSpan.FromSeconds(2);

    private readonly AppLogger _logger;
    private readonly LibVLC _libVlc;
    private readonly object _nativeLock = new();
    private readonly object _pumpSync = new();
    private DateTime _lastStatusPushUtc = DateTime.MinValue;
    private PlaybackSource? _source;
    private Media? _media;
    private readonly bool _audioOnly;
    private bool _disposed;
    private volatile bool _suppressEvents;
    private int _epoch;
    private int _volumePercent = 80;
    private bool _muted;
    private bool _pumpRunning;
    private bool _pumpPending;
    private bool _pumpForce;
    private bool _pumpUi;
    private int _pumpEpoch;

    public MediaPlayer Player { get; }
    /// <summary>Current media epoch; incremented on every open/stop transition.</summary>
    public long Epoch => Volatile.Read(ref _epoch);
    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged;
    /// <summary>Unthrottled status for smooth UI progress bars; never sent to Emby.</summary>
    public event EventHandler<PlaybackStatusSnapshot>? UiStatusChanged;
    public event EventHandler<string>? Error;
    public bool SupportsInitialPosition => true;
    public bool IsPlaying => !_disposed &&
                             Player.State is VLCState.Playing or VLCState.Buffering or VLCState.Opening;
    public bool IsDisposed => _disposed;

    public LibVlcEngine(AppLogger logger, bool audioOnly, bool hardwareAcceleration)
    {
        _logger = logger;
        _audioOnly = audioOnly;
        try
        {
            LibVLCSharp.Shared.Core.Initialize();
            var options = new List<string>
            {
                "--no-video-title-show",
                "--network-caching=1500",
                "--file-caching=300",
                "--live-caching=300",
                audioOnly ? "--no-video" : (hardwareAcceleration ? "--avcodec-hw=any" : "--avcodec-hw=none")
            };
            _libVlc = new LibVLC(options.ToArray());
            Player = new MediaPlayer(_libVlc);

            Player.TimeChanged += OnTimeChanged;
            Player.LengthChanged += OnLengthChanged;
            Player.Playing += OnPlaying;
            Player.Paused += OnPaused;
            Player.Stopped += OnStopped;
            Player.Opening += OnOpening;
            Player.Buffering += OnBuffering;
            Player.EndReached += OnEndReached;
            Player.EncounteredError += OnError;
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Could not initialize the internal LibVLC engine.", ex);
            throw;
        }
    }

    public Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default) =>
        Task.Run(() => PlayCore(source, startTicks, ct), CancellationToken.None);

    private bool PlayCore(PlaybackSource source, long startTicks, CancellationToken ct)
    {
        if (_disposed) return false;
        try { ct.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) { return false; }
        lock (_nativeLock)
        {
            if (_disposed) return false;
            BeginSwitch();
            var started = false;
            try
            {
                _source = source;
                // Stop and release the previous item before creating the new
                // media object so VLC is never decoding a disposed resource.
                try
                {
                    if (Player.State is VLCState.Playing or VLCState.Paused or VLCState.Opening
                        or VLCState.Buffering or VLCState.Ended)
                        Player.Stop();
                }
                catch (Exception ex) { _logger.Debug("Playback", $"Previous media stop: {ex.Message}"); }
                try { _media?.Dispose(); }
                catch (Exception ex) { _logger.Debug("Playback", $"Previous media dispose: {ex.Message}"); }
                _media = null;

                if (string.IsNullOrWhiteSpace(source.Url))
                {
                    Error?.Invoke(this, "The media URL is invalid or empty.");
                    return false;
                }

                var media = new Media(_libVlc, source.Url, FromType.FromLocation);
                _media = media;
                if (startTicks > 0)
                    media.AddOption($":start-time={Math.Max(0, startTicks) / TicksPerMillisecond / 1000d:F3}");
                foreach (var header in source.RequiredHttpHeaders)
                {
                    if (string.IsNullOrWhiteSpace(header.Key) || string.IsNullOrWhiteSpace(header.Value)) continue;
                    if (header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                        media.AddOption($":http-user-agent={header.Value}");
                    else if (header.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                        media.AddOption($":http-referrer={header.Value}");
                    else
                        media.AddOption($":http-header={header.Key}: {header.Value}");
                }
                if (_audioOnly)
                {
                    media.AddOption(":no-video");
                    var defaultAudio = source.AudioTracks.FirstOrDefault(t => t.IsDefault)
                                       ?? source.AudioTracks.FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(defaultAudio?.Language) &&
                        !string.Equals(defaultAudio!.Language, "und", StringComparison.OrdinalIgnoreCase))
                        media.AddOption($":audio-language={defaultAudio.Language}");
                }
                else
                {
                    var subtitle = source.SubtitleTracks.FirstOrDefault(t => t.IsDefault);
                    if (subtitle?.IsExternal == true && !string.IsNullOrWhiteSpace(subtitle.ExternalUrl))
                        media.AddOption($":sub-file={subtitle.ExternalUrl}");
                    if (!string.IsNullOrWhiteSpace(subtitle?.Language) &&
                        !string.Equals(subtitle!.Language, "und", StringComparison.OrdinalIgnoreCase))
                        media.AddOption($":sub-language={subtitle.Language}");
                }

                if (ct.IsCancellationRequested)
                {
                    try { media.Dispose(); } catch { /* ignore */ }
                    _media = null;
                    return false;
                }

                var playStarted = Player.Play(media);
                if (!playStarted)
                {
                    _logger.Warning("Playback", $"LibVLC refused to start playback for {Redact(source.Url)}.");
                    Error?.Invoke(this, "The internal player could not start the stream. " +
                                        "The media may be unavailable or the format unsupported.");
                    return false;
                }
                _logger.Info("Playback", $"Internal engine playing {source.Method} stream: {Redact(source.Url)}");
                started = true;
                return true;
            }
            catch (Exception ex)
            {
                _logger.Error("Playback", "Internal playback failed to start.", ex);
                Error?.Invoke(this, "Playback could not start: " + ex.Message);
                return false;
            }
            finally
            {
                EndSwitch(queueStatus: started, resumeEvents: true, queueUi: true);
            }
        }
    }

    public Task PauseAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_disposed) return;
            try
            {
                lock (_nativeLock)
                {
                    if (!_disposed && Player.CanPause && Player.State == VLCState.Playing) Player.Pause();
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Pause failed: {ex.Message}"); }
            QueueStatusEvent(force: true, ui: true);
        }, CancellationToken.None);

    public Task ResumeAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_disposed) return;
            try
            {
                lock (_nativeLock)
                {
                    if (!_disposed && Player.State == VLCState.Paused) Player.Pause();
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Resume failed: {ex.Message}"); }
            QueueStatusEvent(force: true, ui: true);
        }, CancellationToken.None);

    public Task StopAsync(CancellationToken ct = default) =>
        Task.Run(StopCore, CancellationToken.None);

    private void StopCore()
    {
        if (_disposed) return;
        lock (_nativeLock)
        {
            if (_disposed) return;
            BeginSwitch();
            try
            {
                try
                {
                    if (Player.State is VLCState.Playing or VLCState.Paused or VLCState.Opening
                        or VLCState.Buffering or VLCState.Ended)
                        Player.Stop();
                }
                catch (Exception ex) { _logger.Debug("Playback", $"Engine stop: {ex.Message}"); }
                try { _media?.Dispose(); }
                catch (Exception ex) { _logger.Debug("Playback", $"Stopped media dispose: {ex.Message}"); }
                _media = null;
                _source = null;
            }
            finally
            {
                EndSwitch(queueStatus: false, resumeEvents: false);
            }
        }
    }

    public Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        _ = TrySeekAsync(ticks, ct);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Seek only when VLC reports the media as seekable. The native call runs
    /// off the UI thread and status updates are queued to the background pump.
    /// </summary>
    public Task<bool> TrySeekAsync(long ticks, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_disposed) return false;
            try
            {
                ct.ThrowIfCancellationRequested();
                lock (_nativeLock)
                {
                    if (_disposed) return false;
                    if (!Player.IsSeekable) return false;
                    Player.Time = Math.Max(0, ticks) / TicksPerMillisecond;
                }
                QueueStatusEvent(force: true, ui: true);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
            catch (Exception ex)
            {
                _logger.Debug("Playback", $"Seek failed: {ex.Message}");
                return false;
            }
        }, CancellationToken.None);

    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        _volumePercent = Math.Clamp(level, 0, 100);
        _muted = muted;
        var volume = _volumePercent;
        var isMuted = _muted;
        return Task.Run(() =>
        {
            if (_disposed) return;
            // LibVLC volume is a percentage (0 = mute, 100 = 0 dB). Never scale it.
            try
            {
                lock (_nativeLock)
                {
                    if (_disposed) return;
                    Player.Volume = volume;
                    Player.Mute = isMuted;
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Volume change failed: {ex.Message}"); }
            QueueStatusEvent(force: true, ui: true);
        }, CancellationToken.None);
    }

    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_disposed) return;
            try
            {
                lock (_nativeLock)
                {
                    if (!_disposed) Player.SetAudioTrack(index);
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Audio track selection: {ex.Message}"); }
        }, CancellationToken.None);

    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (_disposed) return;
            try
            {
                lock (_nativeLock)
                {
                    if (!_disposed) Player.SetSpu(index);
                }
            }
            catch (Exception ex) { _logger.Debug("Playback", $"Subtitle track selection: {ex.Message}"); }
        }, CancellationToken.None);

    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult(false);
        return Task.Run(() =>
        {
            if (_disposed) return false;
            try
            {
                var clamped = Math.Clamp(rate, 0.25f, 4.0f);
                lock (_nativeLock)
                {
                    if (_disposed) return false;
                    var result = Player.SetRate(clamped);
                    return result == 0;
                }
            }
            catch (Exception ex)
            {
                _logger.Debug("Playback", $"Playback rate change failed: {ex.Message}");
                return false;
            }
        }, CancellationToken.None);
    }

    public PlaybackStatusSnapshot Snapshot()
    {
        if (_disposed) return new PlaybackStatusSnapshot { State = PlaybackStateKind.Stopped };
        try
        {
            var time = Math.Max(0, Player.Time);
            var length = Math.Max(0, Player.Length);
            return new PlaybackStatusSnapshot
            {
                State = CurrentState(),
                PositionTicks = time * TicksPerMillisecond,
                DurationTicks = length * TicksPerMillisecond,
                VolumeLevel = _volumePercent,
                IsMuted = _muted,
                CanSeek = Player.IsSeekable,
                EngineEpoch = Epoch
            };
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", $"Engine snapshot unavailable: {ex.Message}");
            return new PlaybackStatusSnapshot
            {
                State = PlaybackStateKind.Stopped,
                VolumeLevel = _volumePercent,
                IsMuted = _muted
            };
        }
    }

    private PlaybackStateKind CurrentState()
    {
        if (_disposed) return PlaybackStateKind.Stopped;
        try
        {
            return Player.State switch
            {
                VLCState.Playing => PlaybackStateKind.Playing,
                VLCState.Paused => PlaybackStateKind.Paused,
                VLCState.Opening or VLCState.Buffering => PlaybackStateKind.Opening,
                VLCState.Ended => PlaybackStateKind.Completed,
                VLCState.Error => PlaybackStateKind.Failed,
                VLCState.Stopped or VLCState.NothingSpecial => PlaybackStateKind.Stopped,
                _ => PlaybackStateKind.None
            };
        }
        catch
        {
            return PlaybackStateKind.Stopped;
        }
    }

    // ----------------------------------------------------- lifecycle serialization

    private void BeginSwitch()
    {
        _suppressEvents = true;
        Interlocked.Increment(ref _epoch);
        lock (_pumpSync)
        {
            _pumpPending = false;
            _pumpForce = false;
            _pumpUi = false;
        }
    }

    private void EndSwitch(bool queueStatus, bool resumeEvents = true, bool queueUi = true)
    {
        Interlocked.Increment(ref _epoch);
        if (!resumeEvents)
        {
            // Keep native events suppressed after an explicit stop so late
            // Stopped/Time callbacks from the old media can never be pushed
            // into a new playback session. The next PlayAsync re-enables them.
            _suppressEvents = true;
            return;
        }
        _suppressEvents = false;
        if (queueStatus) QueueStatusEvent(force: true, ui: queueUi);
    }

    // ----------------------------------------------------- callback event pump

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        QueueStatusEvent(force: false, ui: true);
    }

    private void OnLengthChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        QueueStatusEvent(force: true, ui: true);
    }

    private void OnPlaying(object? sender, EventArgs e) => QueueStatusEvent(force: true, ui: false);
    private void OnPaused(object? sender, EventArgs e) => QueueStatusEvent(force: true, ui: false);
    private void OnStopped(object? sender, EventArgs e) => QueueStatusEvent(force: true, ui: false);
    private void OnOpening(object? sender, EventArgs e) => QueueStatusEvent(force: true, ui: false);
    private void OnBuffering(object? sender, EventArgs e) => QueueStatusEvent(force: false, ui: false);
    private void OnEndReached(object? sender, EventArgs e) => QueueStatusEvent(force: true, ui: false);

    private void OnError(object? sender, EventArgs e)
    {
        if (_disposed || _suppressEvents) return;
        var epoch = Volatile.Read(ref _epoch);
        var message = _source?.IsTranscode == true
            ? "The server could not start the transcoded stream. The media may be unavailable or the server could not transcode it."
            : "The stream could not be opened. The codec or container may be unsupported, or the network connection was interrupted.";
        QueueError(epoch, message);
        QueueStatusEvent(force: true, ui: false);
    }

    /// <summary>
    /// Schedules a snapshot push on a background pump. Never calls LibVLC from
    /// inside a native callback thread, preventing stop/play callback deadlocks.
    /// </summary>
    private void QueueStatusEvent(bool force, bool ui)
    {
        if (_disposed || _suppressEvents) return;
        var start = false;
        lock (_pumpSync)
        {
            if (_disposed || _suppressEvents) return;
            var currentEpoch = Volatile.Read(ref _epoch);
            if (_pumpRunning && _pumpEpoch != currentEpoch)
            {
                _pumpPending = false;
                _pumpForce = false;
                _pumpUi = false;
            }
            _pumpEpoch = currentEpoch;
            _pumpPending = true;
            _pumpForce |= force;
            _pumpUi |= ui;
            if (!_pumpRunning)
            {
                _pumpRunning = true;
                start = true;
            }
        }
        if (start) _ = Task.Run(PumpStatusLoopAsync);
    }

    private void QueueError(int epoch, string message)
    {
        _ = Task.Run(() =>
        {
            if (_disposed || _suppressEvents || Volatile.Read(ref _epoch) != epoch) return;
            try { Error?.Invoke(this, message); }
            catch (Exception ex) { _logger.Debug("Playback", $"Engine error handler failed: {ex.Message}"); }
        });
    }

    private async Task PumpStatusLoopAsync()
    {
        while (true)
        {
            bool force, ui;
            int epoch;
            lock (_pumpSync)
            {
                if (_disposed || _suppressEvents || !_pumpPending ||
                    _pumpEpoch != Volatile.Read(ref _epoch))
                {
                    _pumpPending = false;
                    _pumpForce = false;
                    _pumpUi = false;
                    _pumpRunning = false;
                    return;
                }
                force = _pumpForce;
                ui = _pumpUi;
                epoch = _pumpEpoch;
                _pumpPending = false;
                _pumpForce = false;
                _pumpUi = false;
            }

            var snapshot = Snapshot();
            if (_disposed || _suppressEvents || epoch != Volatile.Read(ref _epoch)) continue;

            if (ui)
            {
                try { UiStatusChanged?.Invoke(this, snapshot); }
                catch (Exception ex) { _logger.Debug("Playback", $"UI status handler failed: {ex.Message}"); }
            }
            var now = DateTime.UtcNow;
            if (force || now - _lastStatusPushUtc >= StatusPushInterval)
            {
                _lastStatusPushUtc = now;
                try { StatusChanged?.Invoke(this, snapshot); }
                catch (Exception ex) { _logger.Debug("Playback", $"Status handler failed: {ex.Message}"); }
            }

            await Task.Yield();
        }
    }

    private static string Redact(string url)
    {
        var index = url.IndexOf("api_key=", StringComparison.OrdinalIgnoreCase);
        if (index < 0) return url;
        var end = url.IndexOf('&', index);
        return end < 0 ? url[..index] : url[..index] + url[end..];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _suppressEvents = true;
        Interlocked.Increment(ref _epoch);
        try
        {
            Player.TimeChanged -= OnTimeChanged;
            Player.LengthChanged -= OnLengthChanged;
            Player.Playing -= OnPlaying;
            Player.Paused -= OnPaused;
            Player.Stopped -= OnStopped;
            Player.Opening -= OnOpening;
            Player.Buffering -= OnBuffering;
            Player.EndReached -= OnEndReached;
            Player.EncounteredError -= OnError;
            // Dispose off the UI thread; do not block forever if the native
            // window is already tearing down.
            var disposeTask = Task.Run(() =>
            {
                lock (_nativeLock)
                {
                    try { Player.Stop(); } catch { /* ignore */ }
                    try { _media?.Dispose(); } catch { /* ignore */ }
                    try { Player.Dispose(); } catch { /* ignore */ }
                    try { _libVlc.Dispose(); } catch { /* ignore */ }
                }
            });
            disposeTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) { _logger.Warning("Playback", $"Internal engine disposal: {ex.Message}"); }
    }
}
