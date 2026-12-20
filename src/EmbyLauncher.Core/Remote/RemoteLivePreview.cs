namespace EmbyLauncher.Core.Remote;

/// <summary>
/// Describes how the low-resolution live video preview can be served for the
/// current desktop playback state. The desktop never sends a separate video
/// timeline: frames are produced from the actual playback session and tagged
/// with its position so the Android client can keep the background in sync.
/// </summary>
public sealed class RemoteLivePreviewCapability
{
    public bool Supported { get; init; }
    public bool Available { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }
    public string Mode { get; init; } = "snapshot";
    public int FramesPerSecond { get; init; } = 2;
    public int MaxWidth { get; init; } = 480;
    public string? ItemId { get; init; }
    public long PositionTicks { get; init; }

    public static RemoteLivePreviewCapability Unsupported(string message) => new()
    {
        Supported = false,
        Available = false,
        Code = "UNSUPPORTED",
        Message = message,
        Mode = "none",
        FramesPerSecond = 0,
        MaxWidth = 0
    };
}

/// <summary>One low-resolution JPEG preview frame captured from desktop playback.</summary>
public sealed class RemoteLivePreviewFrame
{
    public bool Ok { get; init; }
    public string? Code { get; init; }
    public string? Message { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public string ContentType { get; init; } = "image/jpeg";
    public int Width { get; init; }
    public int Height { get; init; }
    public long PositionTicks { get; init; }
    public string? ItemId { get; init; }
    /// <summary>"internal" (actual desktop player frame) or "external" (synchronized preview player).</summary>
    public string Source { get; init; } = "internal";

    public static RemoteLivePreviewFrame Fail(string code, string message) =>
        new() { Ok = false, Code = code, Message = message };
}

/// <summary>
/// Implemented by the WPF app layer. CaptureFrameAsync must derive frames from
/// the real active desktop playback that the remote controller reports in
/// <see cref="RemotePlaybackState"/>; it must never invent a separate sample
/// video or an independent loop. Implementations should keep their own preview
/// resources idle when no client is requesting frames.
/// </summary>
public interface IRemoteLivePreview
{
    RemoteLivePreviewCapability GetCapability(RemotePlaybackState state);
    Task<RemoteLivePreviewFrame> CaptureFrameAsync(RemotePlaybackState state, CancellationToken ct = default);
}

public enum RemotePreviewAction
{
    None,
    Reload,
    Seek,
    Pause,
    Play
}

public sealed class RemoteLivePreviewSyncInput
{
    public bool SourceChanged { get; init; }
    public bool TargetPlaying { get; init; }
    public bool TargetPaused { get; init; }
    public bool PreviewPlaying { get; init; }
    public bool PreviewPaused { get; init; }
    public long PreviewPositionMs { get; init; }
    public long TargetPositionMs { get; init; }
    public long SeekToleranceMs { get; init; } = 1500;
}

/// <summary>
/// Pure synchronization policy for the external-player preview renderer. The
/// preview follows the same play/pause/seek/media-change timeline reported by
/// the real external player session instead of running on its own clock.
/// </summary>
public static class RemoteLivePreviewSync
{
    public static string SourceKey(string? itemId, string? url)
    {
        var id = (itemId ?? string.Empty).Trim();
        var location = (url ?? string.Empty).Trim();
        return id + "|" + location;
    }

    /// <summary>
    /// Returns the ordered actions needed to bring the preview renderer back
    /// in sync with the desktop playback state. An empty list means the preview
    /// is already aligned and can keep playing.
    /// </summary>
    public static IReadOnlyList<RemotePreviewAction> Decide(RemoteLivePreviewSyncInput input)
    {
        var actions = new List<RemotePreviewAction>();
        if (input.SourceChanged)
        {
            actions.Add(RemotePreviewAction.Reload);
            return actions;
        }

        var tolerance = Math.Max(0, input.SeekToleranceMs);
        var drift = Math.Abs(input.PreviewPositionMs - input.TargetPositionMs);

        if (input.TargetPaused)
        {
            if (input.PreviewPlaying && !input.PreviewPaused)
                actions.Add(RemotePreviewAction.Pause);
            if (drift > tolerance)
                actions.Add(RemotePreviewAction.Seek);
            return actions;
        }

        if (input.TargetPlaying)
        {
            if (input.PreviewPaused || !input.PreviewPlaying)
                actions.Add(RemotePreviewAction.Play);
            if (drift > tolerance)
                actions.Add(RemotePreviewAction.Seek);
        }

        return actions;
    }
}
