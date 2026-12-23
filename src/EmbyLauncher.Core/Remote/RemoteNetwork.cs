using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace EmbyLauncher.Core.Remote;

public sealed record RemoteLanEndpoint(string NetworkInterface, string Address, string Url);

/// <summary>
/// Network guards and LAN address discovery ported from the source receiver.
/// The remote service is LAN-only: loopback and private/link-local addresses
/// are accepted, public/internet addresses are rejected.
/// </summary>
public static class RemoteNetwork
{
    public const string VirtualOriginHost = "appassets.local";

    public static string StripMappedPrefix(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return string.Empty;
        var value = address.Trim();
        return value.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)
            ? value[7..]
            : value;
    }

    public static bool IsLocalNetworkAddress(string? address)
    {
        var value = StripMappedPrefix(address);
        if (string.IsNullOrWhiteSpace(value)) return false;

        if (IPAddress.TryParse(value, out var parsed))
        {
            if (parsed.IsIPv4MappedToIPv6) parsed = parsed.MapToIPv4();
            if (parsed.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = parsed.GetAddressBytes();
                var a = bytes[0];
                var b = bytes[1];
                return a == 127 || a == 10 ||
                       (a == 172 && b is >= 16 and <= 31) ||
                       (a == 192 && b == 168) ||
                       (a == 169 && b == 254);
            }
            if (parsed.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (IPAddress.IPv6Loopback.Equals(parsed)) return true;
                if (parsed.IsIPv6LinkLocal || parsed.IsIPv6SiteLocal) return true;
                var bytes = parsed.GetAddressBytes();
                return (bytes[0] & 0xFE) == 0xFC; // fc00::/7 unique local
            }
        }
        return false;
    }

    public static bool IsAllowedOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) return false;
        var host = parsed.Host.Trim('[', ']').ToLowerInvariant();
        return host == VirtualOriginHost || host == "localhost" ||
               host == "127.0.0.1" || host == "::1";
    }

    public static IReadOnlyList<RemoteLanEndpoint> GetLanEndpoints(int port, bool useTls = false)
    {
        var scheme = useTls ? "https" : "http";
        var results = new List<RemoteLanEndpoint>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties properties;
                try { properties = nic.GetIPProperties(); }
                catch { continue; }
                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var address = unicast.Address.ToString();
                    if (!IsLocalNetworkAddress(address)) continue;
                    if (address.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                    results.Add(new RemoteLanEndpoint(
                        nic.Name,
                        address,
                        $"{scheme}://{address}:{port}"));
                }
            }
        }
        catch
        {
            // NetworkInformation is best effort; the caller still has loopback/port info.
        }
        return results
            .GroupBy(r => r.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }
}
