namespace EmbyLauncher.Core.Remote;

public enum RemoteServerStatus
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error
}

public sealed record RemoteAuthResult(
    bool Success,
    string? Code,
    string Message,
    string? UserId = null,
    string? UserName = null,
    string? ServerId = null,
    string? EmbyServerUrl = null,
    string? EmbyAccessToken = null);

public sealed class RemotePlaybackState
{
    public bool HasMedia { get; set; }
    public bool IsPlaying { get; set; }
    public bool IsPaused { get; set; }
    public bool IsAudio { get; set; }
    public bool CanSeek { get; set; }
    public long PositionTicks { get; set; }
    public long DurationTicks { get; set; }
    public int Volume { get; set; } = 100;
    public bool IsMuted { get; set; }
    public string? ItemId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string? MediaType { get; set; }
    public int? AudioStreamIndex { get; set; }
    public int? SubtitleStreamIndex { get; set; }
    public string ChapterTitle { get; set; } = string.Empty;
    public string State { get; set; } = "idle";
}

public sealed class RemoteCommandResult
{
    public bool Ok { get; set; }
    public string? Code { get; set; }
    public string Message { get; set; } = string.Empty;
    public RemotePlaybackState? State { get; set; }

    public static RemoteCommandResult Success(RemotePlaybackState? state = null) =>
        new() { Ok = true, State = state };

    public static RemoteCommandResult Fail(string code, string message, RemotePlaybackState? state = null) =>
        new() { Ok = false, Code = code, Message = message, State = state };
}

/// <summary>
/// Abstraction implemented by the WPF app layer. The Core remote server never
/// invents playback state: every status read and command goes through this
/// controller into the real in-app playback implementation.
/// </summary>
public interface IRemotePlaybackController
{
    Task<RemotePlaybackState> GetStateAsync(CancellationToken ct = default);
    Task<RemoteCommandResult> ExecuteAsync(string commandId, CancellationToken ct = default);
}

public sealed class RemoteDeviceInfo
{
    public string ConnectionId { get; init; } = Guid.NewGuid().ToString("N");
    public string RemoteAddress { get; set; } = string.Empty;
    public string Client { get; set; } = "android-webview";
    public string DeviceName { get; set; } = string.Empty;
    public string AuthMode { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public DateTime ConnectedAt { get; init; } = DateTime.Now;
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public bool Authenticated { get; set; }
}

public sealed class RemoteServerOptions
{
    public string BindAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = RemoteCommands.DefaultPort;
    public string Pin { get; set; } = "1234";
    public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
    public bool DiscoveryEnabled { get; set; } = true;
    public string? SessionStorePath { get; set; }
}
