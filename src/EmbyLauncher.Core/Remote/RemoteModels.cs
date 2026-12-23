using System.Security.Cryptography.X509Certificates;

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
    /// <summary>Safe default: loopback only. LAN access is an explicit opt-in.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";
    public int Port { get; set; } = RemoteCommands.DefaultPort;
    /// <summary>Generated per-install pairing secret; never a shipped default.</summary>
    public string Pin { get; set; } = string.Empty;
    public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
    public bool DiscoveryEnabled { get; set; } = true;
    public string? SessionStorePath { get; set; }
    public bool UseTls { get; set; }
    public X509Certificate2? TlsCertificate { get; set; }
    /// <summary>Only for controlled local testing; LAN binding without TLS is refused by default.</summary>
    public bool AllowInsecureLan { get; set; }
    public bool AllowLegacyPinAuth { get; set; } = true;
}

/// <summary>
/// Structured, non-decorative pairing information rendered into the QR code and
/// exposed over HTTP so an Android controller can discover and pair with the
/// active receiver without any hardcoded address.
/// </summary>
public sealed class RemotePairingInfo
{
    public int Protocol { get; set; } = 2;
    public string Service { get; set; } = RemoteCommands.ServiceName;
    public string Version { get; set; } = RemoteCommands.Version;
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; }
    public string Scheme { get; set; } = "http";
    public string Url { get; set; } = string.Empty;
    public bool Tls { get; set; }
    public string? CertificateFingerprint { get; set; }
    public string[] AuthModes { get; set; } = Array.Empty<string>();
    public RemotePairingInfoPairing Pairing { get; set; } = new();
    public string[] LanAddresses { get; set; } = Array.Empty<string>();
}

/// <summary>Pairing credentials and guidance contained in the QR payload.</summary>
public sealed class RemotePairingInfoPairing
{
    public string Pin { get; set; } = string.Empty;
    public bool PinRegenerable { get; set; } = true;
    public string Instructions { get; set; } =
        "Scan this code with the Emby Remote Android app, or enter the address and PIN manually.";
}
