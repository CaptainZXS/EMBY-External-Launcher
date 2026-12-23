using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Why a credential check failed. Server reachability is kept separate from
/// authentication so an offline server is never reported as a bad credential.
/// </summary>
public enum AuthIssue
{
    None,
    MissingCredential,
    InvalidCredential,
    RevokedCredential,
    Forbidden,
    ServerUnreachable,
    Timeout,
    WrongAddress,
    HttpError,
    InvalidResponse,
    NetworkError,
    /// <summary>The address answered, but it did not identify as an Emby Server.</summary>
    NotEmbyServer,
    /// <summary>The TLS/HTTPS handshake or certificate validation failed.</summary>
    TlsError,
    /// <summary>The Emby Connect account is not linked to (or has no access to) this server.</summary>
    ServerNotLinked,
    /// <summary>The endpoint answered as a different Emby server than the saved connection.</summary>
    ServerIdentityMismatch
}

/// <summary>Outcome of verifying a saved API key or access token against a server.</summary>
public sealed class TokenValidationResult
{
    public bool Success { get; init; }
    public AuthIssue Issue { get; init; }
    public string Message { get; set; } = string.Empty;

    /// <summary>Server system information returned for an accepted credential.</summary>
    public SystemInfo? ServerInfo { get; set; }

    /// <summary>User identity, when the credential maps to one (API keys may not).</summary>
    public UserDto? User { get; set; }
    public string? UserId { get; set; }
    public string? ServerId { get; set; }

    /// <summary>Access token produced by a successful password authentication.</summary>
    public string? Token { get; set; }

    /// <summary>True when the credential was accepted but no user could be resolved.</summary>
    public bool ServerOnly => Success && string.IsNullOrWhiteSpace(UserId);

    public static TokenValidationResult Ok(SystemInfo? info = null, string? serverId = null) => new()
    {
        Success = true,
        Issue = AuthIssue.None,
        ServerInfo = info,
        ServerId = serverId ?? info?.Id,
        Message = "Server accepted the credential."
    };

    public static TokenValidationResult Fail(AuthIssue issue, string message) =>
        new() { Success = false, Issue = issue, Message = message };
}
