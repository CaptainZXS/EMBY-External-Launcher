using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

/// <summary>
/// Responds to the Android app's UDP LAN discovery probe on the same port as
/// the TCP remote service. Replies contain only non-secret service metadata.
/// </summary>
public sealed class RemoteDiscoveryResponder : IDisposable
{
    private readonly IPAddress _bindAddress;
    private readonly int _port;
    private readonly string _instanceId;
    private readonly string _serviceName;
    private readonly AppLogger? _logger;
    private readonly bool _tls;
    private readonly string[] _authModes;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;

    public RemoteDiscoveryResponder(IPAddress bindAddress, int port, string instanceId,
        AppLogger? logger = null, string? serviceName = null, bool tls = false, string[]? authModes = null)
    {
        _bindAddress = bindAddress;
        _port = port;
        _instanceId = instanceId;
        _logger = logger;
        _serviceName = string.IsNullOrWhiteSpace(serviceName) ? Environment.MachineName : serviceName!;
        _tls = tls;
        _authModes = authModes ?? new[] { "emby", "token", "pin" };
    }

    public int BoundPort => _port;

    public void Start()
    {
        if (_udp is not null) return;
        var udp = new UdpClient(AddressFamily.InterNetwork);
        try
        {
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(_bindAddress, _port));
            udp.EnableBroadcast = true;
            _udp = udp;
            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        }
        catch
        {
            udp.Dispose();
            throw;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var udp = _udp;
        if (udp is null) return;
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException ex)
            {
                if (ct.IsCancellationRequested) break;
                _logger?.Debug("RemoteDiscovery", $"UDP receive error: {ex.SocketErrorCode}");
                continue;
            }

            try
            {
                var remote = received.RemoteEndPoint.Address.ToString();
                if (!RemoteNetwork.IsLocalNetworkAddress(remote)) continue;
                var text = Encoding.UTF8.GetString(received.Buffer).Trim();
                if (!string.Equals(text, RemoteCommands.DiscoveryProbe, StringComparison.Ordinal)) continue;
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    service = RemoteCommands.ServiceName,
                    version = RemoteCommands.Version,
                    id = _instanceId,
                    name = _serviceName,
                    port = _port,
                    protocol = 2,
                    tls = _tls,
                    auth = _authModes
                });
                await udp.SendAsync(payload, payload.Length, received.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.Debug("RemoteDiscovery", $"Could not answer discovery probe: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _udp?.Dispose(); } catch { /* ignore */ }
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _udp = null;
    }
}
