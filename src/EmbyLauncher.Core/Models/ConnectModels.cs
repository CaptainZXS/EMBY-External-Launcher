using System.Text.Json.Serialization;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Models;

/// <summary>
/// An authenticated Emby Connect cloud session. The access token is a secret:
/// it is only persisted through <c>SettingsManager</c> (DPAPI) and never
/// written to settings.json or logs.
/// </summary>
public sealed class EmbyConnectSession
{
    public string ConnectUserId { get; set; } = string.Empty;
    public string ConnectAccessToken { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? Email { get; set; }
    public DateTime DateLastAccessed { get; set; } = DateTime.UtcNow;

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(ConnectUserId) && !string.IsNullOrWhiteSpace(ConnectAccessToken);
}

/// <summary>
/// One Emby Server linked to the signed-in Emby Connect account, as returned
/// by <c>GET https://connect.emby.media/service/servers?userId=</c>.
/// <see cref="ExchangeToken"/> is a secret and is never logged.
/// </summary>
public sealed class EmbyConnectServer
{
    /// <summary>Connect-side server id (<c>Id</c> in the service reply).</summary>
    public string ConnectServerId { get; set; } = string.Empty;
    /// <summary>Emby server id (<c>SystemId</c> in the service reply).</summary>
    public string SystemId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>Short-lived exchange key used with the server's Connect/Exchange endpoint.</summary>
    public string ExchangeToken { get; set; } = string.Empty;
    /// <summary>Remote/manual address (<c>Url</c> in the service reply).</summary>
    public string? RemoteAddress { get; set; }
    public string? LocalAddress { get; set; }
    public string? ManualAddress { get; set; }

    // ---- probe results (connection attempt state, not persisted) ----
    public bool IsProbing { get; set; }
    public bool IsReachable { get; set; }
    public string? ConnectedAddress { get; set; }
    public string? DetectedName { get; set; }
    public string? ServerVersion { get; set; }
    public string? ProbeError { get; set; }

    public IEnumerable<string> CandidateAddresses()
    {
        foreach (var address in new[] { ConnectedAddress, LocalAddress, ManualAddress, RemoteAddress })
        {
            if (!string.IsNullOrWhiteSpace(address))
                yield return address.Trim();
        }
    }
}

/// <summary>Outcome of signing in to the Emby Connect cloud service.</summary>
public sealed class ConnectSignInResult
{
    public bool Success { get; set; }
    public AuthIssue Issue { get; set; }
    public string? Error { get; set; }
    public EmbyConnectSession? Session { get; set; }
    public IReadOnlyList<EmbyConnectServer> Servers { get; set; } = Array.Empty<EmbyConnectServer>();
    /// <summary>Set when sign-in succeeded but the linked-server list could not be loaded.</summary>
    public string? ServersError { get; set; }
    public AuthIssue ServersIssue { get; set; }
}

/// <summary>Outcome of loading the account's linked servers.</summary>
public sealed class ConnectServersResult
{
    public bool Success { get; set; }
    public AuthIssue Issue { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<EmbyConnectServer> Servers { get; set; } = Array.Empty<EmbyConnectServer>();
}

/// <summary>A server answered the documented Emby LAN discovery probe on UDP 7359.</summary>
public sealed class DiscoveredServer
{
    public string Name { get; set; } = string.Empty;
    public string Id { get; set; } = string.Empty;
    /// <summary>Address as reported in the UDP JSON reply.</summary>
    public string? Address { get; set; }
    /// <summary>Source IP of the UDP datagram, used to build a reachable address.</summary>
    public string? EndpointAddress { get; set; }
    /// <summary>Normalized base URL built from the reply and UDP source address.</summary>
    public string Url { get; set; } = string.Empty;
    public string DisplayAddress => string.IsNullOrWhiteSpace(Url) ? (Address ?? EndpointAddress ?? string.Empty) : Url;
}
