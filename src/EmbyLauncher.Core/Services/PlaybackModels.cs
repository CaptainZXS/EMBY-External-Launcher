using Emby.ApiClient.Model;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Engine-agnostic description of one playable Emby source. Both the internal
/// players and the legacy external-player adapters resolve media through this
/// shape, so URL/auth decisions are made once and never inside a player UI.
/// </summary>
public sealed class PlaybackSource
{
    public string Url { get; set; } = string.Empty;
    public PlayMethod Method { get; set; } = PlayMethod.DirectStream;
    public string? PlaySessionId { get; set; }
    public string MediaSourceId { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
    public bool CanSeek { get; set; } = true;
    public bool IsTranscode { get; set; }
    public string DisplayNote { get; set; } = string.Empty;

    /// <summary>Default track indices negotiated with Emby (PlaybackInfo).</summary>
    public int? DefaultAudioIndex { get; set; }
    public int? DefaultSubtitleIndex { get; set; }

    /// <summary>Optional HTTP headers required by the media source.</summary>
    public Dictionary<string, string> RequiredHttpHeaders { get; } = new();

    /// <summary>Chapter metadata from the Emby item/media source (never invented).</summary>
    public List<PlaybackChapter> Chapters { get; } = new();

    /// <summary>Verified stream metadata from the server, never invented.</summary>
    public List<PlaybackTrack> AudioTracks { get; } = new();
    public List<PlaybackTrack> SubtitleTracks { get; } = new();
    public PlaybackTrack? VideoTrack { get; set; }

    public long RunTimeTicks { get; set; }
    public string Container { get; set; } = string.Empty;
    public int? BitrateKbps { get; set; }
    public string? ExternalSubtitleUrl(int index) =>
        SubtitleTracks.FirstOrDefault(t => t.Index == index)?.ExternalUrl;
}

/// <summary>One Emby chapter marker.</summary>
public sealed class PlaybackChapter
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public long StartTicks { get; set; }
}

/// <summary>A selectable audio or subtitle stream (or a video stream summary).</summary>
public sealed class PlaybackTrack
{
    public int Index { get; set; }
    public MediaStreamType Kind { get; set; }
    public string Codec { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string DisplayTitle { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
    public bool IsExternal { get; set; }
    public bool IsForced { get; set; }
    public bool IsTextSubtitle { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public float? FrameRate { get; set; }
    public int? BitRate { get; set; }
    /// <summary>Emby subtitle stream URL, composed by the API adapter when external.</summary>
    public string? ExternalUrl { get; set; }
}

public enum PlaybackStateKind { None, Opening, Playing, Paused, Stopped, Completed, Failed }

/// <summary>Snapshot pushed by an engine or polled from an external player.</summary>
public sealed class PlaybackStatusSnapshot
{
    public PlaybackStateKind State { get; set; } = PlaybackStateKind.None;
    public long PositionTicks { get; set; }
    public long DurationTicks { get; set; }
    public int VolumeLevel { get; set; } = 100;
    public bool IsMuted { get; set; }
    public bool CanSeek { get; set; } = true;
    /// <summary>
    /// Monotonic media/playback epoch assigned by engines that can report
    /// status from more than one opened media. Status snapshots from an older
    /// epoch than the current playback attempt must be ignored by the UI.
    /// Zero means the engine does not provide epoch tracking.
    /// </summary>
    public long EngineEpoch { get; set; }
}

/// <summary>
/// Implemented by the in-app video and audio engines. The Core layer owns
/// Emby resolution and progress reporting; an engine only renders media and
/// pushes status. This keeps player UI out of the API layer and vice versa.
/// </summary>
public interface IPlaybackEngine
{
    bool IsPlaying { get; }
    /// <summary>
    /// True when <see cref="PlayAsync"/> applies <c>startTicks</c> as the
    /// native initial media position (for example a LibVLC start-time media
    /// option) instead of requiring a runtime seek after opening.
    /// </summary>
    bool SupportsInitialPosition => false;
    PlaybackStatusSnapshot Snapshot();
    event EventHandler<PlaybackStatusSnapshot>? StatusChanged;
    event EventHandler<string>? Error;
    Task<bool> PlayAsync(PlaybackSource source, long startTicks, CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task ResumeAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task SeekAsync(long ticks, CancellationToken ct = default);
    /// <summary>Seek and report whether the engine accepted the request.</summary>
    async Task<bool> TrySeekAsync(long ticks, CancellationToken ct = default)
    {
        await SeekAsync(ticks, ct).ConfigureAwait(false);
        return true;
    }
    Task SetVolumeAsync(int level, bool muted, CancellationToken ct = default);
    Task SelectAudioTrackAsync(int index, CancellationToken ct = default);
    Task SelectSubtitleTrackAsync(int index, CancellationToken ct = default);
    /// <summary>Set playback speed (1.0 = normal). Returns false when unsupported.</summary>
    Task<bool> SetRateAsync(float rate, CancellationToken ct = default);
}

/// <summary>Legacy event shape kept for existing UI subscribers.</summary>
public sealed class PlaybackStateEventArgs : EventArgs
{
    public BaseItemDto? Item { get; set; }
    public string State { get; set; } = string.Empty;
    public long PositionTicks { get; set; }
}

public sealed class PlaybackSessionEventArgs : EventArgs
{
    public BaseItemDto? Item { get; set; }
    public PlaybackStateKind State { get; set; }
    public long PositionTicks { get; set; }
    public long DurationTicks { get; set; }
    public string Message { get; set; } = string.Empty;
}
