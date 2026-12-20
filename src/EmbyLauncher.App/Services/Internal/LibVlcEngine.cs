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
    private bool _audioOnly;
    private bool _disposed;
    private int _volumePercent = 80;
    private bool _muted;

    public MediaPlayer Player { get; }
    public event EventHandler<PlaybackStatusSnapshot>? StatusChanged;
    /// <summary>Unthrottled status for smooth UI progress bars; never sent to Emby.</summary>
    public event EventHandler<PlaybackStatusSnapshot>? UiStatusChanged;
    public event EventHandler<string>? Error;
    public bool IsPlaying => Player.State is VLCState.Playing or VLCState.Buffering or VLCState.Opening;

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
                "--network-caching=1000",
                "--file-caching=300",
                "--live-caching=300",
                audioOnly ? "--no-video" : "--avcodec-hw=none"
            };
            if (!audioOnly && hardwareAcceleration) options[options.Count - 1] = "--avcodec-hw=any";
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
        _source = source;
        try
        {
            _media?.Dispose();
            var media = new Media(_libVlc, source.Url, FromType.FromLocation);
            _media = media;
            if (startTicks > 0) media.AddOption($":start-time={startTicks / TicksPerMillisecond / 1000d:F3}");
            if (_audioOnly)
            {
                media.AddOption(":no-video");
                if (!string.IsNullOrWhiteSpace(source.AudioTracks.FirstOrDefault(t => t.IsDefault)?.Language))
                    media.AddOption($":audio-language={source.AudioTracks.First(t => t.IsDefault).Language}");
            }
            else
            {
                var subtitle = source.SubtitleTracks.FirstOrDefault(t => t.IsDefault) ??
                               source.SubtitleTracks.FirstOrDefault();
                if (subtitle?.IsExternal == true && !string.IsNullOrWhiteSpace(subtitle.ExternalUrl))
                    media.AddOption($":sub-file={subtitle.ExternalUrl}");
                if (!string.IsNullOrWhiteSpace(subtitle?.Language))
                    media.AddOption($":sub-language={subtitle!.Language}");
            }

            ct.ThrowIfCancellationRequested();
            Player.Play(media);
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
        if (Player.CanPause) Player.Pause();
        Push(PlaybackStateKind.Paused, force: true);
        return Task.CompletedTask;
    }

    public Task ResumeAsync(CancellationToken ct = default)
    {
        if (Player.State == VLCState.Paused) Player.Pause();
        Push(PlaybackStateKind.Playing, force: true);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        Player.Stop();
        Push(PlaybackStateKind.Stopped, force: true);
        return Task.CompletedTask;
    }

    public Task SeekAsync(long ticks, CancellationToken ct = default)
    {
        Player.Time = ticks / TicksPerMillisecond;
        Push(CurrentState(), force: true);
        return Task.CompletedTask;
    }

    public Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default)
    {
        _volumePercent = Math.Clamp(level, 0, 100);
        _muted = muted;
        // LibVLC uses 0..200 where 100 is unity gain.
        Player.Volume = _muted ? 0 : _volumePercent * 2;
        Player.Mute = _muted;
        return Task.FromResult(0);
    }

    public Task SelectAudioTrackAsync(int index, CancellationToken ct = default)
    {
        Player.SetAudioTrack(index);
        return Task.CompletedTask;
    }

    public Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default)
    {
        Player.SetSpu(index);
        return Task.CompletedTask;
    }

    public PlaybackStatusSnapshot Snapshot() => new()
    {
        State = CurrentState(),
        PositionTicks = Player.Time * TicksPerMillisecond,
        DurationTicks = Player.Length * TicksPerMillisecond,
        VolumeLevel = _volumePercent,
        IsMuted = _muted,
        CanSeek = Player.IsSeekable
    };

    private PlaybackStateKind CurrentState() => Player.State switch
    {
        VLCState.Playing => PlaybackStateKind.Playing,
        VLCState.Paused => PlaybackStateKind.Paused,
        VLCState.Opening or VLCState.Buffering => PlaybackStateKind.Opening,
        VLCState.Ended => PlaybackStateKind.Completed,
        VLCState.Error => PlaybackStateKind.Failed,
        VLCState.Stopped or VLCState.NothingSpecial => PlaybackStateKind.Stopped,
        _ => PlaybackStateKind.None
    };

    private void OnTimeChanged(object? sender, EventArgs e)
    {
        UiStatusChanged?.Invoke(this, Snapshot());
        Push(CurrentState());
    }
    private void OnLengthChanged(object? sender, EventArgs e) => Push(CurrentState(), force: true);
    private void OnPlaying(object? sender, EventArgs e) => Push(PlaybackStateKind.Playing, force: true);
    private void OnPaused(object? sender, EventArgs e) => Push(PlaybackStateKind.Paused, force: true);
    private void OnStopped(object? sender, EventArgs e) => Push(PlaybackStateKind.Stopped, force: true);
    private void OnOpening(object? sender, EventArgs e) => Push(PlaybackStateKind.Opening, force: true);
    private void OnBuffering(object? sender, EventArgs e) => Push(PlaybackStateKind.Opening);
    private void OnEndReached(object? sender, EventArgs e) => Push(PlaybackStateKind.Completed, force: true);
    private void OnError(object? sender, EventArgs e) => Error?.Invoke(this, "The media could not be decoded by the internal player.");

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
