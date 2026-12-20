using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Emby LAN server discovery. Sends the documented UDP broadcast probe
/// <c>"who is EmbyServer?"</c> to port 7359 and parses JSON replies
/// (<c>{ Name, Id, Address }</c>). The UDP source address is used as the
/// reachable endpoint, matching the verified Emby Theater Electron bridge.
/// </summary>
public sealed class ServerDiscoveryService
{
    public const int DefaultPort = 7359;
    public const string ProbeMessage = "who is EmbyServer?";

    private readonly AppLogger _logger;
    private readonly IPEndPoint? _target;
    private readonly IPAddress? _bindAddress;

    /// <param name="logger">Application logger.</param>
    /// <param name="target">Explicit probe endpoint (tests); null uses LAN broadcast.</param>
    /// <param name="bindAddress">Explicit local bind address (tests); null binds 0.0.0.0.</param>
    public ServerDiscoveryService(AppLogger logger, IPEndPoint? target = null, IPAddress? bindAddress = null)
    {
        _logger = logger;
        _target = target;
        _bindAddress = bindAddress;
    }

    /// <summary>
    /// Broadcast the discovery probe and collect replies until the timeout
    /// expires or the token is cancelled. Never throws for socket/firewall
    /// errors; returns the servers collected so far (possibly empty).
    /// </summary>
    public async Task<IReadOnlyList<DiscoveredServer>> DiscoverAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var results = new List<DiscoveredServer>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        UdpClient udp;
        try
        {
            udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(_bindAddress ?? IPAddress.Any, 0));
            udp.EnableBroadcast = true;
        }
        catch (Exception ex)
        {
            _logger.Warning("Discovery", $"Could not open a UDP socket for server discovery: {ex.Message}");
            return results;
        }

        using (udp)
        {
            var payload = Encoding.UTF8.GetBytes(ProbeMessage);
            var targets = _target is not null ? new[] { _target } : GetBroadcastTargets();
            var sent = 0;
            foreach (var target in targets)
            {
                try
                {
                    await udp.SendAsync(payload, payload.Length, target).ConfigureAwait(false);
                    sent++;
                }
                catch (Exception ex) when (ex is SocketException or InvalidOperationException)
                {
                    _logger.Debug("Discovery", $"Discovery probe to {target} failed: {ex.Message}");
                }
            }

            if (sent == 0)
            {
                _logger.Warning("Discovery", "No discovery probe could be sent (network unavailable or broadcast blocked).");
                return results;
            }

            _logger.Info("Discovery", $"Sent '{ProbeMessage}' to {sent} discovery target(s) on UDP {DefaultPort}.");
            var effectiveTimeout = timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(2) : timeout;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(effectiveTimeout);
            var buffer = new byte[16 * 1024];

            while (!timeoutCts.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    // On Windows an ICMP port-unreachable can surface as a
                    // ConnectionReset on the UDP socket; keep listening until
                    // the timeout unless the caller cancelled.
                    if (ct.IsCancellationRequested) break;
                    _logger.Debug("Discovery", $"UDP receive error: {ex.SocketErrorCode}");
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                var text = Encoding.UTF8.GetString(received.Buffer, 0, received.Buffer.Length);
                if (text.Length > buffer.Length) text = text[..buffer.Length];
                var parsed = ParseReply(text, received.RemoteEndPoint.Address);
                if (parsed is null) continue;

                if (!seen.Add(parsed.Id))
                {
                    // Same server answering on another interface: keep the first.
                    continue;
                }

                results.Add(parsed);
                _logger.Info("Discovery", $"Discovered Emby server '{parsed.Name}' ({parsed.Id}) at {parsed.Url}.");
            }
        }

        if (results.Count == 0)
            _logger.Info("Discovery", "No Emby servers answered the LAN discovery probe.");
        return results;
    }

    private static IEnumerable<IPEndPoint> GetBroadcastTargets()
    {
        var targets = new List<IPEndPoint> { new(IPAddress.Broadcast, DefaultPort) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { IPAddress.Broadcast.ToString() };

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
                    var mask = unicast.IPv4Mask;
                    if (mask is null) continue;
                    try
                    {
                        var addressBytes = unicast.Address.GetAddressBytes();
                        var maskBytes = mask.GetAddressBytes();
                        if (addressBytes.Length != 4 || maskBytes.Length != 4) continue;
                        var broadcast = new byte[4];
                        for (var i = 0; i < 4; i++)
                            broadcast[i] = (byte)(addressBytes[i] | (byte)~maskBytes[i]);
                        var ip = new IPAddress(broadcast);
                        if (seen.Add(ip.ToString()))
                            targets.Add(new IPEndPoint(ip, DefaultPort));
                    }
                    catch { /* skip malformed interface */ }
                }
            }
        }
        catch (Exception ex)
        {
            // NetworkInformation is best-effort; 255.255.255.255 remains.
            _ = ex;
        }

        return targets;
    }

    private static DiscoveredServer? ParseReply(string text, IPAddress sourceAddress)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string? Get(params string[] names)
            {
                foreach (var name in names)
                {
                    foreach (var property in root.EnumerateObject())
                    {
                        if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (property.Value.ValueKind == JsonValueKind.String) return property.Value.GetString();
                    }
                }
                return null;
            }

            var name = Get("Name");
            var id = Get("Id");
            var reportedAddress = Get("Address");
            var source = sourceAddress.ToString();
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(id)) return null;

            var url = BuildEndpointUrl(reportedAddress, source);
            return new DiscoveredServer
            {
                Name = string.IsNullOrWhiteSpace(name) ? source : name!,
                Id = string.IsNullOrWhiteSpace(id) ? url : id!,
                Address = reportedAddress,
                EndpointAddress = source,
                Url = url
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Replace the host part of the reported address with the UDP source IP so
    /// the result is reachable from this client, preserving the reported port
    /// (default Emby HTTP/HTTPS port when the reply carries none).
    /// </summary>
    private static string BuildEndpointUrl(string? reportedAddress, string sourceIp)
    {
        if (string.IsNullOrWhiteSpace(reportedAddress))
            return $"http://{sourceIp}:{ServerAddress.DefaultHttpPort}";

        var value = reportedAddress.Trim();
        var scheme = "http";
        if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "https";
            value = value["https://".Length..];
        }
        else if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            value = value["http://".Length..];
        }

        var slash = value.IndexOf('/');
        if (slash >= 0) value = value[..slash];

        var port = scheme == "https" ? ServerAddress.DefaultHttpsPort : ServerAddress.DefaultHttpPort;
        var lastColon = value.LastIndexOf(':');
        if (lastColon > 0 && lastColon < value.Length - 1 &&
            int.TryParse(value[(lastColon + 1)..], out var parsedPort) &&
            parsedPort is > 0 and <= 65535)
        {
            port = parsedPort;
            if (parsedPort is 443 or 8920) scheme = "https";
        }

        return $"{scheme}://{sourceIp}:{port}";
    }
}
