using EmbyLauncher.Core.Services;
using LibVLCSharp.Shared;

namespace EmbyLauncher.App.Services.Internal;

/// <summary>
/// In-app playback engine backed by the native LibVLC library shipped with the
/// application. One instance renders video, another renders audio; both push
/// throttled status snapshots into the shared Core playback session.
/// </summary>
public sealed class LibVlcEngine : IPlaybackEngine, IDisposable
{
    private const long TicksPerMillisecond = 10_000;
    private readonly AppLogger _logger;
    private readonly LibVLC _libVlc;
    private readonly object _sync = new();
    private DateTime _lastPush = DateTime.MinValue;
    private PlaybackSource? _source;
    private Media? _media;
    private readonly bool _audioOnly;
    private bool _disposed;
    private int _volumePercent = 80;
    private bool _muted;

    public MediaPlayer Player { get; }
    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged;
    /// <summary>Unthrottled status for smooth UI progress bars; never sent to Emby.</summary>
    public event EventHandler<PlaybackStatusSnapshot>? UiStatusChanged;
    public event EventHandler<string>? Error;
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

    public Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult(false);
        _source = source;
        try
        {
            // Stop the previous item before releasing its Media object so VLC is
            // never left decoding a disposed resource.
            if (Player.State is VLCState.Playing or VLCState.Paused or VLCState.Opening or VLCState.Buffering)
            {
                try { Player.Stop(); }
                catch (Exception ex) { _logger.Debug("Playback", $"Previous media stop: {ex.Message}"); }
            }
            _media?.Dispose();
            _media = null;

            if (string.IsNullOrWhiteSpace(source.Url))
            {
                Error?.Invoke(this, "The media URL is invalid or empty.");
                return Task.FromResult(false);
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

            ct.ThrowIfCancellationRequested();
            var started = Player.Play(media);
            if (!started)
            {
                _logger.Warning("Playback", $"LibVLC refused to start playback for {Redact(source.Url)}.");
                Error?.Invoke(this, "The internal player could not start the stream. " +
                                    "The media may be unavailable or the format unsupported.");
                return Task.FromResult(false);
            }
            _logger.Info("Playback", $"Internal engine playing {source.Method} stream: {Redact(source.Url)}");
            Push(PlaybackStateKind.Opening, force: true);
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Internal playback failed to start.", ex);
            Error?.Invoke(this, "Playback could not start: " + ex.Message);
            return Task.FromResult(false);
        }
    }

    public Task PauseAsync(CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        if (Player.CanPause && Player.State == VLCState.Playing) Player.Pause();
        Push(PlaybackStateKind.Paused, force: true);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        if (Player.State == VLCState.Paused) Player.Pause();
        Push(PlaybackStateKind.Playing, force: true);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        try { Player.Stop(); }
        catch (Exception ex) { _logger.Debug("Playback", $"Engine stop: {ex.Message}"); }
        Push(PlaybackStateKind.Stopped, force: true);
        return Task.CompletedTask;
    }

    public Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        _ = TrySeekAsync(ticks, ct);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Seek only when VLC reports the media as seekable. Returns false when the
    /// media is not seekable or the native seek throws, so callers never report
    /// a position Emby did not actually reach.
    /// </summary>
    public Task<bool> TrySeekAsync(long ticks, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult(false);
        try
        {
            if (!Player.IsSeekable) return Task.FromResult(false);
            Player.Time = Math.Max(0, ticks) / TicksPerMillisecond;
            Push(CurrentState(), force: true);
            UiStatusChanged?.Invoke(this, Snapshot());
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", $"Seek failed: {ex.Message}");
            return Task.FromResult(false);
        }
    }

    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        _volumePercent = Math.Clamp(level, 0, 100);
        _muted = muted;
        // LibVLC volume is a percentage (0 = mute, 100 = 0 dB). Never scale it.
        try
        {
            Player.Volume = _volumePercent;
            Player.Mute = _muted;
        }
        catch (Exception ex) { _logger.Debug("Playback", $"Volume change failed: {ex.Message}"); }
        UiStatusChanged?.Invoke(this, Snapshot());
        return Task.CompletedTask;
    }

    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        try { Player.SetAudioTrack(index); }
        catch (Exception ex) { _logger.Debug("Playback", $"Audio track selection: {ex.Message}"); }
        return Task.CompletedTask;
    }

    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default)
    {
        if (_disposed) return Task.CompletedTask;
        try { Player.SetSpu(index); }
        catch (Exception ex) { _logger.Debug("Playback", $"Subtitle track selection: {ex.Message}"); }
        return Task.CompletedTask;
    }

    public Task<bool> SetRateAsync(float rate, CancellationToken ct = default)
    {
        if (_disposed) return Task.FromResult(false);
        try
        {
            var clamped = Math.Clamp(rate, 0.25f, 4.0f);
            var result = Player.SetRate(clamped);
            return Task.FromResult(result == 0);
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", $"Playback rate change failed: {ex.Message}");
            return Task.FromResult(false);
        }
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
                CanSeek = Player.IsSeekable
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

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        UiStatusChanged?.Invoke(this, Snapshot());
        Push(CurrentState());
    }
    private void OnLengthChanged(object? sender, EventArgs e)
    {
        Push(CurrentState(), force: true);
        UiStatusChanged?.Invoke(this, Snapshot());
    }
    private void OnPlaying(object? sender, EventArgs e) => Push(PlaybackStateKind.Playing, force: true);
    private void OnPaused(object? sender, EventArgs e) => Push(PlaybackStateKind.Paused, force: true);
    private void OnStopped(object? sender, EventArgs e) => Push(PlaybackStateKind.Stopped, force: true);
    private void OnOpening(object? sender, EventArgs e) => Push(PlaybackStateKind.Opening, force: true);
    private void OnBuffering(object? sender, EventArgs e) => Push(PlaybackStateKind.Opening);
    private void OnEndReached(object? sender, EventArgs e) => Push(PlaybackStateKind.Completed, force: true);
    private void OnError(object? sender, EventArgs e)
    {
        if (_disposed) return;
        var message = _source?.IsTranscode == true
            ? "The server could not start the transcoded stream. The media may be unavailable or the server could not transcode it."
            : "The stream could not be opened. The codec or container may be unsupported, or the network connection was interrupted.";
        _logger.Warning("Playback", $"LibVLC encountered an error opening the stream: {message}");
        Error?.Invoke(this, message);
        Push(PlaybackStateKind.Failed, force: true);
    }

    /// <summary>Throttle TimeChanged (which fires several times per second) to
    /// a sensible Emby progress interval, while always forwarding transitions.</summary>
    private void Push(PlaybackStateKind state, bool force = false)
    {
        if (_disposed) return;
        var now = DateTime.UtcNow;
        if (!force && now - _lastPush < TimeSpan.FromSeconds(2)) return;
        lock (_sync)
        {
            if (!force && now - _lastPush < TimeSpan.FromSeconds(2)) return;
            _lastPush = now;
        }
        StatusChanged?.Invoke(this, Snapshot());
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
            Player.Stop();
            _media?.Dispose();
            Player.Dispose();
            _libVlc.Dispose();
        }
        catch (Exception ex) { _logger.Warning("Playback", $"Internal engine disposal: {ex.Message}"); }
    }
}
