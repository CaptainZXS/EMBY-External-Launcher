using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

/// <summary>
/// In-process HTTP + WebSocket remote server for the Android remote app.
/// The wire protocol is compatible with the source receiver (health/status/
/// command + WS hello/auth/ready/command/result/status/ping) and adds Emby
/// account authentication, persisted opaque remote tokens and UDP discovery.
/// No Node.js or separate receiver executable is used.
/// </summary>
public sealed class EmbyRemoteServer : IAsyncDisposable, IDisposable
{
    private const int MaxBodyBytes = 8 * 1024;
    private const int MaxWsPayload = 4 * 1024;
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxQueuedCommands = 30;
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static readonly JsonSerializerOptions UpdateJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly RemoteServerOptions _options;
    private readonly RemoteAuthService _auth;
    private readonly IRemotePlaybackController _playback;
    private readonly IRemoteCommandExecutor? _commandExecutor;
    private readonly RemoteKeyBindingStore _bindings;
    private readonly RemoteSessionStore _sessions;
    private readonly AppLogger _logger;
    private readonly IRemoteLibraryController? _library;
    private readonly IRemoteLivePreview? _preview;

    private readonly ConcurrentDictionary<string, WsClient> _wsClients = new();
    private long _previewFrameId;
    private readonly ConcurrentDictionary<string, TcpClient> _openTcp = new();
    private readonly ConcurrentDictionary<string, List<DateTime>> _authFailures = new();
    private readonly ConcurrentDictionary<string, RateBucket> _httpRates = new();
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private int _pendingCommands;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Task? _monitorLoop;
    private RemoteDiscoveryResponder? _discovery;
    private RemoteServerStatus _status = RemoteServerStatus.Stopped;
    private string _statusMessage = "Stopped";
    private bool _disposed;
    private bool _tlsActive;
    private bool _loopbackBind;

    public event EventHandler? StatusChanged;
    public event EventHandler? DevicesChanged;

    public RemoteServerStatus Status => _status;
    public string StatusMessage => _statusMessage;
    public int Port { get; private set; }
    public string BindAddress => _options.BindAddress;
    public string Pin => _options.Pin;
    public bool IsTlsActive => _tlsActive;
    public bool IsLoopbackOnly => _loopbackBind;
    public int ConnectedClientCount => _wsClients.Count(c => c.Value.Info.Authenticated);
    public bool IsRunning => _status == RemoteServerStatus.Running;
    public string? LastError { get; private set; }

    public IReadOnlyList<RemoteLanEndpoint> GetLanEndpoints() => RemoteNetwork.GetLanEndpoints(Port, _options.UseTls);

    /// <summary>Structured pairing information for the QR code and Android discovery.</summary>
    public RemotePairingInfo GetPairingInfo() => BuildPairingInfo();

    public IReadOnlyList<RemoteDeviceInfo> GetConnectedDevices() =>
        _wsClients.Values
            .Where(c => c.Info.Authenticated)
            .Select(c => c.Info)
            .OrderBy(d => d.ConnectedAt)
            .ToList();

    /// <summary>Force-disconnect a single connected Android controller by connection id.</summary>
    public async Task<bool> DisconnectDeviceAsync(string connectionId)
    {
        if (!_wsClients.TryGetValue(connectionId, out var client)) return false;
        try
        {
            try
            {
                await SendJsonAsync(client, new
                {
                    type = "error",
                    code = "DEVICE_DISCONNECTED",
                    message = "This device was disconnected from the PC."
                }).ConfigureAwait(false);
                if (client.Socket.State == WebSocketState.Open)
                    await client.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure,
                        "device disconnected", CancellationToken.None).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }
        finally
        {
            _wsClients.TryRemove(connectionId, out _);
            try { client.SendLock.Dispose(); } catch { /* ignore */ }
            _commandExecutor?.ReleaseAllInputs();
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    public EmbyRemoteServer(RemoteServerOptions options, RemoteAuthService auth,
        IRemotePlaybackController playback, RemoteSessionStore sessions, AppLogger logger,
        IRemoteCommandExecutor? commandExecutor = null, RemoteKeyBindingStore? bindings = null,
        IRemoteLibraryController? library = null, IRemoteLivePreview? preview = null)
    {
        _options = options;
        _auth = auth;
        _playback = playback;
        _commandExecutor = commandExecutor;
        _bindings = bindings ?? new RemoteKeyBindingStore();
        _sessions = sessions;
        _logger = logger;
        _library = library;
        _preview = preview;
        _bindings.Changed += OnBindingsChanged;
        Port = Math.Clamp(options.Port, 0, 65535);
    }

    // ------------------------------------------------------------ lifecycle

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_status == RemoteServerStatus.Running) return true;
            SetStatus(RemoteServerStatus.Starting, "Starting Emby Remote server...");
            LastError = null;
            try
            {
                var bind = ParseBindAddress(_options.BindAddress);
                var loopback = IPAddress.IsLoopback(bind);
                if (!loopback && !_options.UseTls && !_options.AllowInsecureLan)
                    throw new InvalidOperationException(
                        "LAN remote access requires TLS. Enable LAN access with TLS or bind to 127.0.0.1.");
                if (_options.UseTls && (_options.TlsCertificate is null || !_options.TlsCertificate.HasPrivateKey))
                    throw new InvalidOperationException("TLS is enabled but no server certificate with a private key was supplied.");
                if (_options.UseTls && _options.TlsCertificate is { } cert)
                {
                    // Validate the certificate can be used for server auth before
                    // reporting the listener as running.
                    if (cert.NotAfter <= DateTime.Now)
                        throw new InvalidOperationException("The remote TLS certificate has expired.");
                }

                _loopbackBind = loopback;
                _tlsActive = _options.UseTls;
                var listener = new TcpListener(bind, Port);
                listener.Start();
                _listener = listener;
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _cts = new CancellationTokenSource();
                _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
                _monitorLoop = Task.Run(() => MonitorLoopAsync(_cts.Token));

                if (_options.DiscoveryEnabled)
                {
                    try
                    {
                        var discoveryAuth = CanUseLegacyPin
                            ? new[] { "emby", "token", "pin" }
                            : new[] { "emby", "token" };
                        _discovery = new RemoteDiscoveryResponder(bind, Port, _options.InstanceId,
                            _logger, Environment.MachineName, _tlsActive, discoveryAuth);
                        _discovery.Start();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning("Remote", $"LAN discovery responder could not start: {ex.Message}");
                        _discovery?.Dispose();
                        _discovery = null;
                    }
                }

                var scope = loopback ? "loopback only" : "LAN only";
                var transport = _tlsActive ? "TLS" : "unencrypted loopback";
                SetStatus(RemoteServerStatus.Running, $"Running on {_options.BindAddress}:{Port} ({scope}, {transport})");
                _logger.Info("Remote", $"Emby Remote server started on {_options.BindAddress}:{Port} ({scope}, {transport}).");
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                SetStatus(RemoteServerStatus.Error, "Error: " + ex.Message);
                _logger.Warning("Remote", $"Could not start Emby Remote server: {ex.Message}");
                try { _listener?.Stop(); } catch { /* ignore */ }
                _listener = null;
                return false;
            }
        }
        finally { _lifecycleGate.Release(); }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_status is RemoteServerStatus.Stopped or RemoteServerStatus.Stopping) return;
            SetStatus(RemoteServerStatus.Stopping, "Stopping...");
            try { _cts?.Cancel(); } catch { /* ignore */ }
            try { _discovery?.Dispose(); } catch { /* ignore */ }
            _discovery = null;
            try { _listener?.Stop(); } catch { /* ignore */ }
            _listener = null;

            var clients = _wsClients.Values.ToList();
            foreach (var client in clients)
            {
                try
                {
                    await SendJsonAsync(client, new
                    {
                        type = "error",
                        code = "SERVER_SHUTDOWN",
                        message = "Remote server is shutting down."
                    }).ConfigureAwait(false);
                    if (client.Socket.State == WebSocketState.Open)
                        await client.Socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable,
                            "server shutdown", CancellationToken.None).ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }
            foreach (var tcp in _openTcp.Values.ToList())
            {
                try { tcp.Close(); } catch { /* ignore */ }
            }
            _openTcp.Clear();
            _wsClients.Clear();
            _commandExecutor?.ReleaseAllInputs();
            try { if (_acceptLoop is not null) await Task.WhenAny(_acceptLoop, Task.Delay(750, ct)).ConfigureAwait(false); } catch { /* ignore */ }
            try { if (_monitorLoop is not null) await Task.WhenAny(_monitorLoop, Task.Delay(500, ct)).ConfigureAwait(false); } catch { /* ignore */ }
            _cts?.Dispose();
            _cts = null;
            _acceptLoop = null;
            _monitorLoop = null;
            SetStatus(RemoteServerStatus.Stopped, "Stopped");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
            _logger.Info("Remote", "Emby Remote server stopped.");
        }
        finally { _lifecycleGate.Release(); }
    }

    private static IPAddress ParseBindAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return IPAddress.Loopback;
        var value = address.Trim();
        if (value.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return IPAddress.Loopback;
        if (value is "0.0.0.0" or "*" or "+") return IPAddress.Any;
        if (value is "::" or "[::]") return IPAddress.IPv6Any;
        if (IPAddress.TryParse(value.Trim('[', ']'), out var parsed)) return parsed;
        throw new FormatException("Invalid remote bind address: " + value);
    }

    private void SetStatus(RemoteServerStatus status, string message)
    {
        _status = status;
        _statusMessage = message;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.Debug("Remote", $"Accept failed: {ex.Message}");
                continue;
            }

            var id = Guid.NewGuid().ToString("N");
            _openTcp[id] = client;
            _ = Task.Run(async () =>
            {
                try { await HandleConnectionAsync(client, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { /* shutdown */ }
                catch (Exception ex) { _logger.Debug("Remote", $"Connection error: {ex.Message}"); }
                finally
                {
                    _openTcp.TryRemove(id, out _);
                    try { client.Dispose(); } catch { /* ignore */ }
                }
            }, ct);
        }
    }

    // ----------------------------------------------------------- connection

    private async Task HandleConnectionAsync(TcpClient tcp, CancellationToken ct)
    {
        Stream stream = tcp.GetStream();
        var remote = tcp.Client.RemoteEndPoint is IPEndPoint ep ? ep.Address.ToString() : string.Empty;
        HttpRequestData request;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (_options.UseTls)
            {
                if (_options.TlsCertificate is null)
                    throw new InvalidOperationException("TLS certificate unavailable.");
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _options.TlsCertificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificateRequired = false,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, timeoutCts.Token).ConfigureAwait(false);
                stream = ssl;
            }
            request = await ReadHttpRequestAsync(stream, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (HttpRequestExceptionEx ex)
        {
            await WriteJsonAsync(stream, ex.StatusCode, new { ok = false, code = ex.Code, message = ex.Message },
                new Dictionary<string, string>(), ct).ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            _logger.Debug("Remote", "Connection handshake/request read failed: " + ex.Message);
            return;
        }

        if (!RemoteNetwork.IsLocalNetworkAddress(remote))
        {
            await WriteJsonAsync(stream, 403, new
            {
                ok = false,
                code = "FORBIDDEN",
                message = "Access is limited to devices on the same local network."
            }, new Dictionary<string, string>(), ct).ConfigureAwait(false);
            return;
        }

        var origin = request.Headers.TryGetValue("origin", out var originValue) ? originValue : null;
        if (!RemoteNetwork.IsAllowedOrigin(origin))
        {
            await WriteJsonAsync(stream, 403, new
            {
                ok = false,
                code = "FORBIDDEN_ORIGIN",
                message = "This browser origin is not allowed. Use the Emby Remote Android app."
            }, new Dictionary<string, string>(), ct).ConfigureAwait(false);
            return;
        }

        var wantsWebSocket = request.IsWebSocketUpgrade && request.Method == "GET" &&
                             request.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase);
        if (wantsWebSocket)
        {
            if (!request.Headers.TryGetValue("sec-websocket-key", out var wsKey) ||
                string.IsNullOrWhiteSpace(wsKey))
            {
                await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Missing WebSocket key." },
                    new Dictionary<string, string>(), ct).ConfigureAwait(false);
                return;
            }

            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey.Trim() + WsGuid)));
            var response = "HTTP/1.1 101 Switching Protocols\r\n" +
                           "Upgrade: websocket\r\n" +
                           "Connection: Upgrade\r\n" +
                           $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);

            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(15)
            });
            await HandleWebSocketAsync(socket, tcp, remote, ct).ConfigureAwait(false);
            return;
        }

        if (request.Path.Equals("/ws", StringComparison.OrdinalIgnoreCase))
        {
            await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "WebSocket upgrade required." },
                BuildCorsHeaders(origin), ct).ConfigureAwait(false);
            return;
        }

        if (request.Method == "OPTIONS")
        {
            await WriteRawResponseAsync(stream, 204, Array.Empty<byte>(), "text/plain", BuildCorsHeaders(origin), ct)
                .ConfigureAwait(false);
            return;
        }

        await HandleHttpRequestAsync(stream, request, remote, origin, ct).ConfigureAwait(false);
    }

    private async Task HandleHttpRequestAsync(Stream stream, HttpRequestData request,
        string remote, string? origin, CancellationToken ct)
    {
        var cors = BuildCorsHeaders(origin);
        try
        {
            var path = request.Path.TrimEnd('/');
            if (string.IsNullOrEmpty(path)) path = "/";

            if (request.Method == "GET" && path == "/")
            {
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    service = RemoteCommands.ServiceName,
                    version = RemoteCommands.Version,
                    message = "Emby External Launcher remote server. Open the Emby Remote Android app on the same local network."
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (request.Method == "GET" && path.Equals("/api/health", StringComparison.OrdinalIgnoreCase))
            {
                var state = await SafeStateAsync(ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    service = RemoteCommands.ServiceName,
                    version = RemoteCommands.Version,
                    platform = "win32",
                    launcher = "Emby External Launcher",
                    dryRun = false,
                    targetDetected = state.HasMedia,
                    livePreviewSupported = _preview is not null,
                    authModes = new[] { "emby", "token", "pin" }
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (request.Method == "GET" && path.Equals("/api/pairing-info", StringComparison.OrdinalIgnoreCase))
            {
                // Pairing info is intentionally public on the local network: it
                // contains no credentials and is only useful for discovering the
                // active receiver. The PIN itself is included because the QR
                // code must be scannable without a separate manual step.
                var info = BuildPairingInfo();
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    pairing = info
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (request.Method == "POST" && path.Equals("/api/auth", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAuthRateLimited(remote))
                {
                    await WriteJsonAsync(stream, 429, new
                    {
                        ok = false,
                        code = "RATE_LIMITED",
                        message = "Too many sign-in attempts. Wait a moment and try again."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                using var doc = ParseJsonBody(request.Body);
                if (doc is null)
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Request body must be valid JSON." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                var root = doc.RootElement;
                var username = GetString(root, "username") ?? string.Empty;
                var password = GetString(root, "password") ?? string.Empty;
                var deviceName = GetString(root, "deviceName") ?? GetString(root, "client") ?? "Android remote";
                var selectedServerUrl = GetString(root, "serverUrl");
                var auth = await _auth.AuthenticateAsync(username, password, ct, selectedServerUrl).ConfigureAwait(false);
                if (!auth.Success)
                {
                    RecordAuthFailure(remote);
                    var status = auth.Code == "EMBY_UNAVAILABLE" ? 503 :
                        auth.Code == "FORBIDDEN_USER" ? 403 :
                        auth.Code is "EMBY_NOT_CONFIGURED" or "INVALID_SERVER" ? (auth.Code == "INVALID_SERVER" ? 400 : 503) : 401;
                    await WriteJsonAsync(stream, status, new
                    {
                        ok = false,
                        code = auth.Code ?? "AUTH_FAILED",
                        message = auth.Message
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                ClearAuthFailures(remote);
                var (token, record) = _sessions.Issue(auth.UserId ?? string.Empty, auth.UserName ?? username,
                    auth.ServerId ?? string.Empty, deviceName);
                var state = await SafeStateAsync(ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    token,
                    expiresAt = record.ExpiresUtc.ToString("O"),
                    authMode = "emby",
                    user = new { id = record.UserId, name = record.UserName },
                    server = new { id = record.ServerId },
                    emby = BuildEmbySessionPayload(auth, record),
                    service = RemoteCommands.ServiceName,
                    version = RemoteCommands.Version,
                    launcher = new { name = Environment.MachineName, version = RemoteCommands.Version },
                    commands = RemoteCommands.Catalog(_bindings),
                    target = BuildTarget(state),
                    playback = BuildPlayback(state)
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/logout", StringComparison.OrdinalIgnoreCase) && request.Method == "POST")
            {
                var bearer = GetBearerToken(request);
                if (!string.IsNullOrWhiteSpace(bearer)) _sessions.Revoke(bearer);
                await WriteJsonAsync(stream, 200, new { ok = true }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (request.Method == "GET" && path.Equals("/api/status", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryAuthenticateHttp(request, out var authMode, out var userName))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                var state = await SafeStateAsync(ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    service = RemoteCommands.ServiceName,
                    version = RemoteCommands.Version,
                    authMode,
                    user = userName is null ? null : new { name = userName },
                    target = BuildTarget(state),
                    playback = BuildPlayback(state),
                    commands = RemoteCommands.Catalog(_bindings)
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (request.Method == "POST" && path.Equals("/api/command", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryAuthenticateHttp(request, out _, out _))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!TryConsumeHttpRate(remote))
                {
                    await WriteJsonAsync(stream, 429, new
                    {
                        ok = false,
                        code = "RATE_LIMITED",
                        message = "Too many commands. Slow down and try again."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                using var doc = ParseJsonBody(request.Body);
                var root = doc?.RootElement;
                var commandId = root is { ValueKind: JsonValueKind.Object } ? GetString(root.Value, "command") : null;
                var definition = RemoteCommands.Get(commandId);
                if (definition is null)
                {
                    await WriteJsonAsync(stream, 400, new
                    {
                        ok = false,
                        code = "UNKNOWN_COMMAND",
                        message = "Unknown command. Only predefined whitelisted command IDs are accepted."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                var result = await ExecuteQueuedAsync(definition, ct).ConfigureAwait(false);
                var state = result.State ?? await SafeStateAsync(ct).ConfigureAwait(false);
                var payload = new Dictionary<string, object?>
                {
                    ["ok"] = result.Ok,
                    ["command"] = definition.Id,
                    ["label"] = definition.Label,
                    ["shortcut"] = _bindings.GetShortcutDisplay(definition.Id),
                    ["target"] = BuildTarget(state),
                    ["playback"] = BuildPlayback(state)
                };
                if (!result.Ok)
                {
                    payload["code"] = result.Code ?? "ERROR";
                    payload["message"] = result.Message;
                }
                var statusCode = result.Ok ? 200 : HttpStatusForCode(result.Code);
                await WriteJsonAsyncObject(stream, statusCode, payload, cors, ct).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/live/info", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Method != "GET")
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Use GET for live preview information." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!TryAuthenticateHttp(request, out _, out _))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                var liveState = await SafeStateAsync(ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    preview = BuildLivePreview(liveState)
                }, cors, ct).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/live/frame", StringComparison.OrdinalIgnoreCase))
            {
                if (request.Method != "GET")
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Use GET for live preview frames." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!TryAuthenticateHttp(request, out _, out _))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!TryConsumeHttpRate(remote))
                {
                    await WriteJsonAsync(stream, 429, new
                    {
                        ok = false,
                        code = "RATE_LIMITED",
                        message = "Too many requests. Slow down and try again."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (_preview is null)
                {
                    await WriteJsonAsync(stream, 422, new
                    {
                        ok = false,
                        code = "UNSUPPORTED",
                        message = "Live video background is not available in this launcher build."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                var liveState = await SafeStateAsync(ct).ConfigureAwait(false);
                var capability = _preview.GetCapability(liveState);
                if (!liveState.HasMedia)
                {
                    await WriteJsonAsync(stream, 409, new
                    {
                        ok = false,
                        code = "NO_PLAYBACK",
                        message = "Nothing is playing on the PC."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (liveState.IsAudio)
                {
                    await WriteJsonAsync(stream, 409, new
                    {
                        ok = false,
                        code = "AUDIO_ONLY",
                        message = "Live video background is only available for video playback."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!capability.Supported || !capability.Available)
                {
                    await WriteJsonAsync(stream, HttpStatusForCode(capability.Code ?? "PREVIEW_UNAVAILABLE"), new
                    {
                        ok = false,
                        code = capability.Code ?? "PREVIEW_UNAVAILABLE",
                        message = capability.Message ?? "Live video preview is unavailable for the current playback."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                var frame = await _preview.CaptureFrameAsync(liveState, ct).ConfigureAwait(false);
                if (!frame.Ok || frame.Data.Length == 0)
                {
                    await WriteJsonAsync(stream, HttpStatusForCode(frame.Code ?? "PREVIEW_UNAVAILABLE"), new
                    {
                        ok = false,
                        code = frame.Code ?? "PREVIEW_UNAVAILABLE",
                        message = frame.Message ?? "The live video preview frame could not be captured."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }

                var frameHeaders = new Dictionary<string, string>(cors, StringComparer.OrdinalIgnoreCase)
                {
                    ["X-Preview-Frame-Id"] = Interlocked.Increment(ref _previewFrameId).ToString(),
                    ["X-Preview-Item-Id"] = Uri.EscapeDataString(frame.ItemId ?? liveState.ItemId ?? string.Empty),
                    ["X-Preview-Position-Ticks"] = (frame.PositionTicks > 0 ? frame.PositionTicks : liveState.PositionTicks).ToString(),
                    ["X-Preview-Width"] = frame.Width.ToString(),
                    ["X-Preview-Height"] = frame.Height.ToString(),
                    ["X-Preview-Source"] = frame.Source
                };
                await WriteRawResponseAsync(stream, 200, frame.Data, frame.ContentType, frameHeaders, ct)
                    .ConfigureAwait(false);
                return;
            }

            if (path.Equals("/api/player", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryAuthenticateHttp(request, out _, out _))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (request.Method == "GET")
                {
                    if (_library is null)
                    {
                        await WriteJsonAsync(stream, 422, new { ok = false, code = "UNSUPPORTED", message = "External player settings are not available." }, cors, ct).ConfigureAwait(false);
                        return;
                    }
                    var configuration = await _library.GetPlayerConfigurationAsync(ct).ConfigureAwait(false);
                    await WriteJsonAsync(stream, 200, new { ok = true, player = BuildPlayerPayload(configuration) }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (request.Method == "POST")
                {
                    if (_library is null)
                    {
                        await WriteJsonAsync(stream, 422, new { ok = false, code = "UNSUPPORTED", message = "External player settings are not available." }, cors, ct).ConfigureAwait(false);
                        return;
                    }
                    if (!TryConsumeHttpRate(remote))
                    {
                        await WriteJsonAsync(stream, 429, new { ok = false, code = "RATE_LIMITED", message = "Too many requests. Slow down and try again." }, cors, ct).ConfigureAwait(false);
                        return;
                    }
                    RemotePlayerSettingsUpdate? update;
                    try
                    {
                        update = request.Body.Length == 0 ? null :
                            JsonSerializer.Deserialize<RemotePlayerSettingsUpdate>(request.Body, UpdateJsonOptions);
                    }
                    catch (JsonException)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Request body must be valid player settings JSON." }, cors, ct).ConfigureAwait(false);
                        return;
                    }
                    var result = await _library.UpdatePlayerConfigurationAsync(update, ct).ConfigureAwait(false);
                    if (!result.Ok)
                    {
                        await WriteJsonAsync(stream, HttpStatusForCode(result.Code), new
                        {
                            ok = false,
                            code = result.Code ?? "ERROR",
                            message = result.Message
                        }, cors, ct).ConfigureAwait(false);
                        return;
                    }
                    var configuration = await _library.GetPlayerConfigurationAsync(ct).ConfigureAwait(false);
                    await WriteJsonAsync(stream, 200, new { ok = true, player = BuildPlayerPayload(configuration) }, cors, ct).ConfigureAwait(false);
                    return;
                }
            }

            if (request.Method == "POST" && path.Equals("/api/play", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryAuthenticateHttp(request, out _, out _))
                {
                    await WriteJsonAsync(stream, 401, new
                    {
                        ok = false,
                        code = "AUTH_REQUIRED",
                        message = "A remote session token or valid pairing PIN is required."
                    }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (_library is null)
                {
                    await WriteJsonAsync(stream, 422, new { ok = false, code = "UNSUPPORTED", message = "Library playback is not available." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                if (!TryConsumeHttpRate(remote))
                {
                    await WriteJsonAsync(stream, 429, new { ok = false, code = "RATE_LIMITED", message = "Too many requests. Slow down and try again." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                using var playDoc = ParseJsonBody(request.Body);
                var root = playDoc?.RootElement;
                var itemId = root is { ValueKind: JsonValueKind.Object } ? GetString(root.Value, "itemId") : null;
                if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 128)
                {
                    await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "A media itemId is required." }, cors, ct).ConfigureAwait(false);
                    return;
                }
                var queueIds = ReadQueueIds(root!.Value);
                var result = await _library.PlayItemAsync(itemId, queueIds, ct).ConfigureAwait(false);
                var state = result.State ?? await SafeStateAsync(ct).ConfigureAwait(false);
                var payload = BuildPlayItemPayload(result, state, itemId);
                await WriteJsonAsyncObject(stream,
                    result.Ok ? 200 : HttpStatusForCode(result.Code), payload, cors, ct).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(stream, 404, new
            {
                ok = false,
                code = "NOT_FOUND",
                message = "Endpoint not found."
            }, cors, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, new { ok = false, code = "BAD_REQUEST", message = "Request body must be valid JSON." }, cors, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning("Remote", $"HTTP request failed: {ex.Message}");
            try
            {
                await WriteJsonAsync(stream, 500, new { ok = false, code = "INTERNAL_ERROR", message = "Unexpected remote server error." }, cors, ct).ConfigureAwait(false);
            }
            catch { /* connection may be gone */ }
        }
    }

    // ------------------------------------------------------------ websocket

    private sealed class WsClient
    {
        public WebSocket Socket { get; init; } = null!;
        public RemoteDeviceInfo Info { get; init; } = null!;
        public SemaphoreSlim SendLock { get; } = new(1, 1);
        public RateBucket Rate { get; } = new(45, 30);
        public RateBucket MouseRate { get; } = new(240, 180);
        public string LastStatusJson { get; set; } = string.Empty;
        public CancellationTokenSource AuthTimerCts { get; } = new();
    }

    private async Task HandleWebSocketAsync(WebSocket socket, TcpClient tcp, string remote, CancellationToken ct)
    {
        var client = new WsClient
        {
            Socket = socket,
            Info = new RemoteDeviceInfo
            {
                RemoteAddress = remote,
                ConnectedAt = DateTime.Now,
                LastSeen = DateTime.Now
            }
        };
        _wsClients[client.Info.ConnectionId] = client;
        DevicesChanged?.Invoke(this, EventArgs.Empty);

        try
        {
            await SendJsonAsync(client, new
            {
                type = "hello",
                service = RemoteCommands.ServiceName,
                version = RemoteCommands.Version,
                pinRequired = false,
                tls = _tlsActive,
                authModes = CanUseLegacyPin ? new[] { "emby", "token", "pin" } : new[] { "emby", "token" },
                launcher = new { name = Environment.MachineName, version = RemoteCommands.Version }
            }).ConfigureAwait(false);

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(6000, client.AuthTimerCts.Token).ConfigureAwait(false);
                    if (!client.Info.Authenticated)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "error",
                            code = "AUTH_REQUIRED",
                            message = "Authentication timed out."
                        }).ConfigureAwait(false);
                        try { await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth timeout", CancellationToken.None).ConfigureAwait(false); } catch { /* ignore */ }
                    }
                }
                catch { /* authenticated or closed */ }
            });

            var buffer = new byte[MaxWsPayload];
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                try
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (WebSocketException) { break; }

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try
                    {
                        if (socket.State is WebSocketState.CloseReceived)
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
                    }
                    catch { /* ignore */ }
                    break;
                }

                var binary = result.MessageType == WebSocketMessageType.Binary;
                if (!binary) message.Write(buffer, 0, result.Count);
                while (!result.EndOfMessage)
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    if (result.MessageType == WebSocketMessageType.Binary) binary = true;
                    if (!binary) message.Write(buffer, 0, result.Count);
                    if (message.Length > MaxWsPayload)
                    {
                        await SendJsonAsync(client, new { type = "error", code = "BAD_REQUEST", message = "Message is too large." }).ConfigureAwait(false);
                        try { await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "message too large", CancellationToken.None).ConfigureAwait(false); } catch { /* ignore */ }
                        return;
                    }
                }

                if (binary)
                {
                    await SendJsonAsync(client, new
                    {
                        type = "error",
                        code = "BAD_REQUEST",
                        message = "Binary messages are not supported."
                    }).ConfigureAwait(false);
                    continue;
                }

                var text = Encoding.UTF8.GetString(message.ToArray());
                await HandleWsMessageAsync(client, text, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try { client.AuthTimerCts.Cancel(); } catch { /* ignore */ }
            client.AuthTimerCts.Dispose();
            _wsClients.TryRemove(client.Info.ConnectionId, out _);
            // A disconnected touchpad must never leave a mouse button held down.
            _commandExecutor?.ReleaseAllInputs();
            try { client.SendLock.Dispose(); } catch { /* ignore */ }
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task HandleWsMessageAsync(WsClient client, string text, CancellationToken ct)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch
        {
            await SendJsonAsync(client, new { type = "error", code = "BAD_REQUEST", message = "Message must be valid JSON." }).ConfigureAwait(false);
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("type", out var typeEl) is false ||
                typeEl.ValueKind != JsonValueKind.String)
            {
                await SendJsonAsync(client, new { type = "error", code = "BAD_REQUEST", message = "A message type is required." }).ConfigureAwait(false);
                return;
            }

            var type = typeEl.GetString();
            client.Info.LastSeen = DateTime.Now;

            // Touchpad movement is higher frequency than keyboard commands and
            // uses its own bounded token bucket so cursor motion stays responsive.
            var rateBucket = string.Equals(type, "mouse", StringComparison.Ordinal) ? client.MouseRate : client.Rate;
            if (!rateBucket.TryConsume())
            {
                await SendJsonAsync(client, new
                {
                    type = "error",
                    code = "RATE_LIMITED",
                    message = string.Equals(type, "mouse", StringComparison.Ordinal)
                        ? "Touchpad input rate limit reached. Slow down and try again."
                        : "Too many messages. Slow down and try again."
                }).ConfigureAwait(false);
                return;
            }

            if (!client.Info.Authenticated)
            {
                if (!string.Equals(type, "auth", StringComparison.Ordinal))
                {
                    await SendJsonAsync(client, new
                    {
                        type = "error",
                        code = "AUTH_REQUIRED",
                        message = "Send an auth message with your Emby account or pairing PIN first."
                    }).ConfigureAwait(false);
                    return;
                }

                await HandleWsAuthAsync(client, root, ct).ConfigureAwait(false);
                return;
            }

            switch (type)
            {
                case "auth":
                    // Already authenticated; ignore duplicate auth.
                    return;
                case "status":
                {
                    var state = await SafeStateAsync(ct).ConfigureAwait(false);
                    var payload = BuildStatusPayload(state);
                    client.LastStatusJson = payload;
                    await SendJsonAsync(client, new
                    {
                        type = "status",
                        target = BuildTarget(state),
                        playback = BuildPlayback(state),
                        launcher = new { name = Environment.MachineName, version = RemoteCommands.Version }
                    }).ConfigureAwait(false);
                    return;
                }
                case "ping":
                    await SendJsonAsync(client, new { type = "pong", time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }).ConfigureAwait(false);
                    return;
                case "bindings":
                    await SendJsonAsync(client, new { type = "bindings", commands = RemoteCommands.Catalog(_bindings) }).ConfigureAwait(false);
                    return;
                case "mouse":
                    await HandleWsMouseAsync(client, root, ct).ConfigureAwait(false);
                    return;
                case "logout":
                    if (root.TryGetProperty("token", out var logoutToken) && logoutToken.ValueKind == JsonValueKind.String)
                        _sessions.Revoke(logoutToken.GetString());
                    try { await client.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "logout", CancellationToken.None).ConfigureAwait(false); } catch { /* ignore */ }
                    return;
                case "command":
                {
                    var id = GetString(root, "id") ?? string.Empty;
                    if (id.Length > 64) id = id[..64];
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "result", id = "", ok = false, code = "BAD_REQUEST",
                            message = "A string command id is required."
                        }).ConfigureAwait(false);
                        return;
                    }
                    var commandId = GetString(root, "command");
                    var definition = RemoteCommands.Get(commandId);
                    if (definition is null)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "result", id, ok = false, code = "UNKNOWN_COMMAND",
                            message = "Unknown command. Only predefined command IDs are accepted."
                        }).ConfigureAwait(false);
                        return;
                    }

                    var result = await ExecuteQueuedAsync(definition, ct).ConfigureAwait(false);
                    var state = result.State ?? await SafeStateAsync(ct).ConfigureAwait(false);
                    var payload = new Dictionary<string, object?>
                    {
                        ["type"] = "result",
                        ["id"] = id,
                        ["ok"] = result.Ok,
                        ["command"] = definition.Id,
                        ["label"] = definition.Label,
                        ["shortcut"] = _bindings.GetShortcutDisplay(definition.Id),
                        ["target"] = BuildTarget(state),
                        ["playback"] = BuildPlayback(state)
                    };
                    if (!result.Ok)
                    {
                        payload["code"] = result.Code ?? "ERROR";
                        payload["message"] = result.Message;
                    }
                    await SendJsonObjectAsync(client, payload).ConfigureAwait(false);
                    return;
                }
                case "playerSettings":
                {
                    var requestId = ReadRequestId(root);
                    if (_library is null)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "playerSettings", id = requestId, ok = false,
                            code = "UNSUPPORTED", message = "External player settings are not available."
                        }).ConfigureAwait(false);
                        return;
                    }
                    var configuration = await _library.GetPlayerConfigurationAsync(ct).ConfigureAwait(false);
                    await SendJsonObjectAsync(client, new Dictionary<string, object?>
                    {
                        ["type"] = "playerSettings",
                        ["id"] = requestId,
                        ["ok"] = true,
                        ["player"] = BuildPlayerPayload(configuration)
                    }).ConfigureAwait(false);
                    return;
                }
                case "setPlayerSettings":
                {
                    var requestId = ReadRequestId(root);
                    if (_library is null)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "playerSettings", id = requestId, ok = false,
                            code = "UNSUPPORTED", message = "External player settings are not available."
                        }).ConfigureAwait(false);
                        return;
                    }
                    RemotePlayerSettingsUpdate? update;
                    try
                    {
                        update = root.TryGetProperty("settings", out var settingsEl) &&
                                 settingsEl.ValueKind == JsonValueKind.Object
                            ? settingsEl.Deserialize<RemotePlayerSettingsUpdate>(UpdateJsonOptions)
                            : null;
                    }
                    catch (JsonException)
                    {
                        update = null;
                    }
                    var result = await _library.UpdatePlayerConfigurationAsync(update, ct).ConfigureAwait(false);
                    if (!result.Ok)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "playerSettings", id = requestId, ok = false,
                            code = result.Code ?? "ERROR", message = result.Message
                        }).ConfigureAwait(false);
                        return;
                    }
                    var configuration = await _library.GetPlayerConfigurationAsync(ct).ConfigureAwait(false);
                    await SendJsonObjectAsync(client, new Dictionary<string, object?>
                    {
                        ["type"] = "playerSettings",
                        ["id"] = requestId,
                        ["ok"] = true,
                        ["player"] = BuildPlayerPayload(configuration)
                    }).ConfigureAwait(false);
                    return;
                }
                case "playItem":
                {
                    var requestId = ReadRequestId(root);
                    var itemId = GetString(root, "itemId");
                    if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 128)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "playItemResult", id = requestId, ok = false,
                            code = "BAD_REQUEST", message = "A media itemId is required."
                        }).ConfigureAwait(false);
                        return;
                    }
                    if (_library is null)
                    {
                        await SendJsonAsync(client, new
                        {
                            type = "playItemResult", id = requestId, ok = false,
                            code = "UNSUPPORTED", message = "Library playback is not available."
                        }).ConfigureAwait(false);
                        return;
                    }
                    RemoteCommandResult result;
                    try
                    {
                        result = await _library.PlayItemAsync(itemId, ReadQueueIds(root), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        result = RemoteCommandResult.Fail("SERVER_SHUTDOWN", "Remote server is shutting down.");
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning("Remote", $"Library play request failed: {ex.Message}");
                        result = RemoteCommandResult.Fail("PLAYER_ERROR", "The media could not be started on the PC.");
                    }
                    var state = result.State ?? await SafeStateAsync(ct).ConfigureAwait(false);
                    var payload = BuildPlayItemPayload(result, state, itemId);
                    payload["type"] = "playItemResult";
                    payload["id"] = requestId;
                    await SendJsonObjectAsync(client, payload).ConfigureAwait(false);
                    return;
                }
                default:
                    await SendJsonAsync(client, new { type = "error", code = "BAD_REQUEST", message = "Unknown message type." }).ConfigureAwait(false);
                    return;
            }
        }
    }

    private void OnBindingsChanged(object? sender, EventArgs e)
    {
        _ = BroadcastBindingsAsync();
    }

    private async Task BroadcastBindingsAsync()
    {
        if (_wsClients.IsEmpty) return;
        var catalog = RemoteCommands.Catalog(_bindings);
        foreach (var client in _wsClients.Values)
        {
            if (!client.Info.Authenticated || client.Socket.State != WebSocketState.Open) continue;
            await SendJsonAsync(client, new { type = "bindings", commands = catalog }).ConfigureAwait(false);
        }
    }

    private async Task HandleWsMouseAsync(WsClient client, JsonElement root, CancellationToken ct)
    {
        var id = GetString(root, "id") ?? string.Empty;
        if (id.Length > 64) id = id[..64];
        var actionText = GetString(root, "action") ?? string.Empty;

        async Task FailAsync(string code, string message)
        {
            if (!string.IsNullOrEmpty(id))
            {
                await SendJsonAsync(client, new
                {
                    type = "mouseResult", id, ok = false, action = actionText, code, message
                }).ConfigureAwait(false);
            }
            else
            {
                await SendJsonAsync(client, new { type = "error", code, message }).ConfigureAwait(false);
            }
        }

        if (!RemoteMouseCommand.TryParseAction(actionText, out var action))
        {
            await FailAsync("BAD_REQUEST", "Unknown mouse action. Only predefined mouse actions are accepted.").ConfigureAwait(false);
            return;
        }

        bool TryReadInt(string name, out int value, out bool present)
        {
            present = false;
            value = 0;
            if (!root.TryGetProperty(name, out var el)) return true;
            present = true;
            return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value);
        }

        if (!TryReadInt("dx", out var dx, out var hasDx) ||
            !TryReadInt("dy", out var dy, out var hasDy) ||
            !TryReadInt("delta", out var delta, out var hasDelta))
        {
            await FailAsync("BAD_REQUEST", "Mouse coordinates and wheel delta must be integer numbers.").ConfigureAwait(false);
            return;
        }
        if (action == RemoteMouseAction.Move && (!hasDx || !hasDy))
        {
            await FailAsync("BAD_REQUEST", "Mouse move requires numeric dx and dy.").ConfigureAwait(false);
            return;
        }
        if (action == RemoteMouseAction.Wheel && !hasDelta)
        {
            await FailAsync("BAD_REQUEST", "Mouse wheel requires a numeric delta.").ConfigureAwait(false);
            return;
        }

        var command = new RemoteMouseCommand(action, dx, dy, delta);
        if (!command.Validate(out var validationError))
        {
            await FailAsync("BAD_REQUEST", validationError).ConfigureAwait(false);
            return;
        }

        RemoteCommandResult result;
        try
        {
            result = _commandExecutor is not null
                ? await _commandExecutor.ExecuteMouseActionAsync(command, ct).ConfigureAwait(false)
                : RemoteCommandResult.Fail("UNSUPPORTED", "Mouse input is not available.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = RemoteCommandResult.Fail("SERVER_SHUTDOWN", "Remote server is shutting down.");
        }
        catch (Exception ex)
        {
            _logger.Warning("Remote", $"Mouse action {action} failed: {ex.Message}");
            result = RemoteCommandResult.Fail("INTERNAL_ERROR", "The mouse action could not be executed.");
        }

        if (result.Ok)
        {
            if (!string.IsNullOrEmpty(id))
                await SendJsonAsync(client, new { type = "mouseResult", id, ok = true, action = actionText }).ConfigureAwait(false);
        }
        else
        {
            await FailAsync(result.Code ?? "ERROR", result.Message).ConfigureAwait(false);
        }
    }

    private async Task HandleWsAuthAsync(WsClient client, JsonElement root, CancellationToken ct)
    {
        var clientName = GetString(root, "client") ?? "android-webview";
        var deviceName = GetString(root, "deviceName") ?? clientName;
        client.Info.Client = clientName.Length > 80 ? clientName[..80] : clientName;
        client.Info.DeviceName = deviceName.Length > 120 ? deviceName[..120] : deviceName;

        if (root.TryGetProperty("pin", out var pinEl) && pinEl.ValueKind == JsonValueKind.String)
        {
            if (!CanUseLegacyPin)
            {
                await FailWsAuthAsync(client, "AUTH_FAILED",
                    "Legacy PIN authentication is disabled. Sign in with your Emby account.").ConfigureAwait(false);
                return;
            }
            if (!PinMatches(pinEl.GetString(), _options.Pin))
            {
                await FailWsAuthAsync(client, "AUTH_FAILED", "Incorrect pairing PIN.").ConfigureAwait(false);
                return;
            }
            client.Info.AuthMode = "pin";
            await SendReadyAsync(client, null, null, ct).ConfigureAwait(false);
            client.Info.Authenticated = true;
            client.AuthTimerCts.Cancel();
            DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (root.TryGetProperty("token", out var tokenEl) && tokenEl.ValueKind == JsonValueKind.String)
        {
            var savedToken = tokenEl.GetString();
            if (!_sessions.TryValidate(savedToken, out var record) || record is null)
            {
                await FailWsAuthAsync(client, "AUTH_EXPIRED",
                    "Remote session expired. Sign in with your Emby account again.").ConfigureAwait(false);
                return;
            }
            client.Info.AuthMode = "token";
            client.Info.UserName = record.UserName;
            await SendReadyAsync(client, null, record, ct).ConfigureAwait(false);
            client.Info.Authenticated = true;
            client.AuthTimerCts.Cancel();
            DevicesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var username = GetString(root, "username");
        var password = GetString(root, "password");
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            await FailWsAuthAsync(client, "AUTH_FAILED", "Enter your Emby username and password.").ConfigureAwait(false);
            return;
        }

        if (IsAuthRateLimited(client.Info.RemoteAddress))
        {
            await FailWsAuthAsync(client, "RATE_LIMITED", "Too many sign-in attempts. Wait a moment and try again.").ConfigureAwait(false);
            return;
        }

        var selectedServerUrl = GetString(root, "serverUrl");
        var auth = await _auth.AuthenticateAsync(username, password, ct, selectedServerUrl).ConfigureAwait(false);
        if (!auth.Success)
        {
            RecordAuthFailure(client.Info.RemoteAddress);
            await FailWsAuthAsync(client, auth.Code ?? "AUTH_FAILED", auth.Message).ConfigureAwait(false);
            return;
        }

        ClearAuthFailures(client.Info.RemoteAddress);
        var (token, issued) = _sessions.Issue(auth.UserId ?? string.Empty, auth.UserName ?? username,
            auth.ServerId ?? string.Empty, client.Info.DeviceName);
        client.Info.AuthMode = "emby";
        client.Info.UserName = issued.UserName;
        await SendReadyAsync(client, token, issued, ct, auth).ConfigureAwait(false);
        client.Info.Authenticated = true;
        client.AuthTimerCts.Cancel();
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task FailWsAuthAsync(WsClient client, string code, string message)
    {
        await SendJsonAsync(client, new { type = "error", code, message }).ConfigureAwait(false);
        try { client.AuthTimerCts.Cancel(); } catch { /* ignore */ }
        try
        {
            if (client.Socket.State == WebSocketState.Open)
                await client.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth failed", CancellationToken.None).ConfigureAwait(false);
        }
        catch { /* ignore */ }
    }

    private async Task SendReadyAsync(WsClient client, string? token, RemoteSessionRecord? record,
        CancellationToken ct, RemoteAuthResult? embyAuth = null)
    {
        var state = await SafeStateAsync(ct).ConfigureAwait(false);
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "ready",
            ["service"] = RemoteCommands.ServiceName,
            ["version"] = RemoteCommands.Version,
            ["authMode"] = client.Info.AuthMode,
            ["target"] = BuildTarget(state),
            ["playback"] = BuildPlayback(state),
            ["commands"] = RemoteCommands.Catalog(_bindings),
            ["launcher"] = new { name = Environment.MachineName, version = RemoteCommands.Version }
        };
        if (!string.IsNullOrWhiteSpace(token))
        {
            payload["token"] = token;
            payload["expiresAt"] = record?.ExpiresUtc.ToString("O");
        }
        if (record is not null)
        {
            payload["user"] = new { id = record.UserId, name = record.UserName };
            payload["server"] = new { id = record.ServerId };
        }
        if (embyAuth is not null)
        {
            var embyPayload = BuildEmbySessionPayload(embyAuth, record);
            if (embyPayload is not null) payload["emby"] = embyPayload;
        }
        await SendJsonObjectAsync(client, payload).ConfigureAwait(false);
    }

    private static object? BuildEmbySessionPayload(RemoteAuthResult auth, RemoteSessionRecord? record)
    {
        if (string.IsNullOrWhiteSpace(auth.EmbyAccessToken) || string.IsNullOrWhiteSpace(auth.EmbyServerUrl))
            return null;
        return new
        {
            serverUrl = auth.EmbyServerUrl,
            accessToken = auth.EmbyAccessToken,
            userId = auth.UserId ?? record?.UserId ?? string.Empty,
            userName = auth.UserName ?? record?.UserName ?? string.Empty,
            serverId = auth.ServerId ?? record?.ServerId ?? string.Empty
        };
    }

    private static object BuildPlayerPayload(RemotePlayerConfiguration configuration) => new
    {
        enabled = configuration.Enabled,
        preferredPlayer = configuration.PreferredPlayer,
        recommendedPlayer = configuration.RecommendedPlayer,
        recommendedDownloadUrl = configuration.RecommendedDownloadUrl,
        canEnable = configuration.CanEnable,
        message = configuration.Message,
        players = configuration.Players.Select(p => new
        {
            id = p.Id,
            name = p.Name,
            recommended = p.Recommended,
            installed = p.Installed,
            available = p.Available,
            selected = p.Selected,
            supportsInstanceReuse = p.SupportsInstanceReuse,
            executable = p.Executable,
            detectedExecutable = p.DetectedExecutable,
            downloadUrl = p.DownloadUrl,
            note = p.Note
        }).ToList()
    };

    private static string? ReadRequestId(JsonElement root)
    {
        var id = GetString(root, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return id.Length > 64 ? id[..64] : id;
    }

    private static List<string>? ReadQueueIds(JsonElement root)
    {
        if (!root.TryGetProperty("queueItemIds", out var queueEl) ||
            queueEl.ValueKind != JsonValueKind.Array) return null;
        var result = new List<string>();
        foreach (var el in queueEl.EnumerateArray())
        {
            if (result.Count >= 100) break;
            if (el.ValueKind != JsonValueKind.String) continue;
            var id = el.GetString();
            if (!string.IsNullOrWhiteSpace(id) && id.Length <= 128) result.Add(id);
        }
        return result.Count > 0 ? result : null;
    }

    private Dictionary<string, object?> BuildPlayItemPayload(RemoteCommandResult result,
        RemotePlaybackState state, string itemId)
    {
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = result.Ok,
            ["itemId"] = itemId,
            ["target"] = BuildTarget(state),
            ["playback"] = BuildPlayback(state)
        };
        if (!result.Ok)
        {
            payload["code"] = result.Code ?? "ERROR";
            payload["message"] = result.Message;
        }
        return payload;
    }

    private async Task SendJsonAsync(WsClient client, object payload)
    {
        if (client.Socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await client.SendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (client.Socket.State == WebSocketState.Open)
                await client.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch { /* connection closed */ }
        finally { client.SendLock.Release(); }
    }

    private async Task SendJsonObjectAsync(WsClient client, Dictionary<string, object?> payload)
    {
        if (client.Socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await client.SendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (client.Socket.State == WebSocketState.Open)
                await client.Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch { /* connection closed */ }
        finally { client.SendLock.Release(); }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_wsClients.IsEmpty) continue;
                var state = await SafeStateAsync(ct).ConfigureAwait(false);
                var statusJson = BuildStatusPayload(state);
                foreach (var client in _wsClients.Values)
                {
                    if (!client.Info.Authenticated || client.Socket.State != WebSocketState.Open) continue;
                    if (string.Equals(client.LastStatusJson, statusJson, StringComparison.Ordinal)) continue;
                    client.LastStatusJson = statusJson;
                    await SendJsonAsync(client, new
                    {
                        type = "status",
                        target = BuildTarget(state),
                        playback = BuildPlayback(state),
                        launcher = new { name = Environment.MachineName, version = RemoteCommands.Version }
                    }).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { /* stopping */ }
    }

    // ------------------------------------------------------------- execution

    private async Task<RemoteCommandResult> ExecuteQueuedAsync(RemoteCommandDefinition definition,
        CancellationToken ct)
    {
        if (Interlocked.Increment(ref _pendingCommands) > MaxQueuedCommands)
        {
            Interlocked.Decrement(ref _pendingCommands);
            return RemoteCommandResult.Fail("QUEUE_BUSY", "Too many commands at once. Slow down and try again.");
        }
        try
        {
            await _commandGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var result = _commandExecutor is not null
                    ? await _commandExecutor.ExecuteKeyboardActionAsync(definition.Id, ct).ConfigureAwait(false)
                    : await _playback.ExecuteAsync(definition.Id, ct).ConfigureAwait(false);
                if (result.State is null)
                    result.State = await SafeStateAsync(ct).ConfigureAwait(false);
                if (result.Ok)
                    _logger.Debug("Remote", $"Remote command {definition.Id} executed.");
                else
                    _logger.Info("Remote", $"Remote command {definition.Id} rejected: {result.Code}.");
                return result;
            }
            finally { _commandGate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return RemoteCommandResult.Fail("SERVER_SHUTDOWN", "Remote server is shutting down.");
        }
        catch (Exception ex)
        {
            _logger.Warning("Remote", $"Remote command {definition.Id} failed: {ex.Message}");
            return RemoteCommandResult.Fail("INTERNAL_ERROR", "The command could not be executed.");
        }
        finally { Interlocked.Decrement(ref _pendingCommands); }
    }

    private async Task<RemotePlaybackState> SafeStateAsync(CancellationToken ct)
    {
        try
        {
            return await _playback.GetStateAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("Remote", $"Playback state unavailable: {ex.Message}");
            return new RemotePlaybackState { State = "idle" };
        }
    }

    // --------------------------------------------------------- payload helpers

    private static object BuildTarget(RemotePlaybackState state) => new
    {
        detected = true,
        title = state.HasMedia && !string.IsNullOrWhiteSpace(state.Title)
            ? state.Title
            : "Emby External Launcher",
        process = "EmbyLauncher.App.exe",
        minimized = false,
        focused = true
    };

    private static object BuildLivePreviewPayload(RemoteLivePreviewCapability capability, RemotePlaybackState state) => new
    {
        supported = capability.Supported,
        available = capability.Available,
        code = capability.Code,
        message = capability.Message,
        mode = capability.Mode,
        fps = capability.FramesPerSecond,
        maxWidth = capability.MaxWidth,
        frameUrl = capability.Supported ? "/api/live/frame" : null,
        itemId = capability.ItemId ?? state.ItemId,
        positionTicks = capability.PositionTicks > 0 ? capability.PositionTicks : state.PositionTicks
    };

    private object BuildLivePreview(RemotePlaybackState state)
    {
        if (_preview is null)
        {
            return BuildLivePreviewPayload(
                RemoteLivePreviewCapability.Unsupported("Live video background is not available in this launcher build."),
                state);
        }
        try
        {
            return BuildLivePreviewPayload(_preview.GetCapability(state), state);
        }
        catch (Exception ex)
        {
            _logger.Debug("Remote", $"Live preview capability unavailable: {ex.Message}");
            return BuildLivePreviewPayload(new RemoteLivePreviewCapability
            {
                Supported = false,
                Available = false,
                Code = "PREVIEW_UNAVAILABLE",
                Message = "Live video preview is unavailable for the current playback.",
                Mode = "none",
                FramesPerSecond = 0,
                MaxWidth = 0
            }, state);
        }
    }

    private object BuildPlayback(RemotePlaybackState state) => new
    {
        hasMedia = state.HasMedia,
        isPlaying = state.IsPlaying,
        isPaused = state.IsPaused,
        isAudio = state.IsAudio,
        canSeek = state.CanSeek,
        positionTicks = state.PositionTicks,
        durationTicks = state.DurationTicks,
        positionSeconds = Math.Round(TimeSpan.FromTicks(Math.Max(0, state.PositionTicks)).TotalSeconds, 2),
        durationSeconds = Math.Round(TimeSpan.FromTicks(Math.Max(0, state.DurationTicks)).TotalSeconds, 2),
        volume = state.Volume,
        isMuted = state.IsMuted,
        itemId = state.ItemId,
        title = state.Title,
        subtitle = state.Subtitle,
        mediaType = state.MediaType,
        audioStreamIndex = state.AudioStreamIndex,
        subtitleStreamIndex = state.SubtitleStreamIndex,
        chapterTitle = state.ChapterTitle,
        playbackState = state.State,
        livePreview = BuildLivePreview(state)
    };

    private string BuildStatusPayload(RemotePlaybackState state) =>
        JsonSerializer.Serialize(new { target = BuildTarget(state), playback = BuildPlayback(state) });

    // ------------------------------------------------------------- pairing info

    private RemotePairingInfo BuildPairingInfo()
    {
        var options = _options;
        var tls = options.UseTls;
        var scheme = tls ? "https" : "http";
        var authModes = CanUseLegacyPin ? new[] { "emby", "token", "pin" } : new[] { "emby", "token" };

        // Prefer an actual non-loopback LAN address so the QR code is usable
        // from another device; fall back to loopback when nothing else binds.
        var lanEndpoints = GetLanEndpoints();
        var primary = lanEndpoints.FirstOrDefault(e => !IPAddress.IsLoopback(IPAddress.Parse(e.Address)))
            ?? lanEndpoints.FirstOrDefault();
        var address = primary?.Address ?? "127.0.0.1";
        var port = primary != null ? Port : options.Port;
        var url = primary?.Url ?? $"{scheme}://127.0.0.1:{options.Port}";

        var fingerprint = options.TlsCertificate is { } cert
            ? CertFingerprint(cert)
            : null;

        return new RemotePairingInfo
        {
            Id = options.InstanceId,
            Name = Environment.MachineName,
            Address = address,
            Port = port,
            Scheme = scheme,
            Url = url,
            Tls = tls,
            CertificateFingerprint = fingerprint,
            AuthModes = authModes,
            Pairing = new RemotePairingInfoPairing
            {
                Pin = options.Pin,
                PinRegenerable = true
            },
            LanAddresses = lanEndpoints.Select(e => e.Address).ToArray()
        };
    }

    private static string CertFingerprint(X509Certificate2 cert)
    {
        try
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = sha.ComputeHash(cert.RawData);
            var sb = new StringBuilder(hash.Length * 3);
            foreach (var b in hash)
                sb.AppendFormat("{0:X2}:", b);
            if (sb.Length > 0) sb.Length--;
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------- auth guards

    private bool CanUseLegacyPin =>
        _options.AllowLegacyPinAuth && !string.IsNullOrWhiteSpace(_options.Pin) &&
        (_tlsActive || _loopbackBind || _options.AllowInsecureLan);

    private bool TryAuthenticateHttp(HttpRequestData request, out string authMode, out string? userName)
    {
        authMode = "pin";
        userName = null;
        var bearer = GetBearerToken(request);
        if (!string.IsNullOrWhiteSpace(bearer))
        {
            if (_sessions.TryValidate(bearer, out var record) && record is not null)
            {
                authMode = "token";
                userName = record.UserName;
                return true;
            }
            if (CanUseLegacyPin && PinMatches(bearer, _options.Pin)) return true;
            return false;
        }
        if (CanUseLegacyPin &&
            request.Headers.TryGetValue("x-pairing-pin", out var pin) && PinMatches(pin, _options.Pin))
            return true;
        return false;
    }

    private static string? GetBearerToken(HttpRequestData request)
    {
        if (!request.Headers.TryGetValue("authorization", out var header) || string.IsNullOrWhiteSpace(header))
            return null;
        var value = header.Trim();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        return value[7..].Trim();
    }

    private static bool PinMatches(string? provided, string expected)
    {
        if (provided is null) return false;
        var a = Encoding.UTF8.GetBytes(provided.Trim());
        var b = Encoding.UTF8.GetBytes(expected ?? string.Empty);
        if (a.Length != b.Length)
        {
            _ = CryptographicOperations.FixedTimeEquals(b, b);
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private bool IsAuthRateLimited(string remote)
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        if (!_authFailures.TryGetValue(remote, out var list)) return false;
        lock (list)
        {
            list.RemoveAll(t => t < cutoff);
            return list.Count >= 10;
        }
    }

    private void RecordAuthFailure(string remote)
    {
        var list = _authFailures.GetOrAdd(remote, _ => new List<DateTime>());
        lock (list)
        {
            list.Add(DateTime.UtcNow);
            if (list.Count > 30) list.RemoveRange(0, list.Count - 30);
        }
    }

    private void ClearAuthFailures(string remote) => _authFailures.TryRemove(remote, out _);

    private sealed class RateBucket
    {
        private readonly double _capacity;
        private readonly double _refillPerSecond;
        private double _tokens;
        private long _updatedAt;
        private readonly object _lock = new();
        public RateBucket(double capacity, double refillPerSecond)
        {
            _capacity = capacity;
            _refillPerSecond = refillPerSecond;
            _tokens = capacity;
            _updatedAt = Environment.TickCount64;
        }
        public bool TryConsume()
        {
            lock (_lock)
            {
                var now = Environment.TickCount64;
                var elapsed = Math.Max(0, now - _updatedAt) / 1000.0;
                _updatedAt = now;
                _tokens = Math.Min(_capacity, _tokens + elapsed * _refillPerSecond);
                if (_tokens < 1) return false;
                _tokens -= 1;
                return true;
            }
        }
    }

    private bool TryConsumeHttpRate(string remote) =>
        _httpRates.GetOrAdd(remote, _ => new RateBucket(60, 30)).TryConsume();

    // ------------------------------------------------------------ HTTP helpers

    private sealed class HttpRequestData
    {
        public string Method { get; init; } = "GET";
        public string Target { get; init; } = "/";
        public string Path { get; init; } = "/";
        public string Version { get; init; } = "HTTP/1.1";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] Body { get; init; } = Array.Empty<byte>();
        public bool IsWebSocketUpgrade =>
            Headers.TryGetValue("upgrade", out var up) &&
            up.Contains("websocket", StringComparison.OrdinalIgnoreCase) &&
            Headers.TryGetValue("connection", out var conn) &&
            conn.Contains("upgrade", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class HttpRequestExceptionEx : Exception
    {
        public int StatusCode { get; }
        public string Code { get; }
        public HttpRequestExceptionEx(int statusCode, string code, string message) : base(message)
        {
            StatusCode = statusCode;
            Code = code;
        }
    }

    private static async Task<HttpRequestData> ReadHttpRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var header = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Connection closed before request headers.");
            header.Write(buffer, 0, read);
            if (header.Length > MaxHeaderBytes)
                throw new HttpRequestExceptionEx(431, "HEADERS_TOO_LARGE", "Request headers are too large.");
            headerEnd = FindHeaderEnd(header.GetBuffer(), (int)header.Length);
        }

        var all = header.GetBuffer();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) throw new HttpRequestExceptionEx(400, "BAD_REQUEST", "Malformed request.");
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 3) throw new HttpRequestExceptionEx(400, "BAD_REQUEST", "Malformed request line.");
        var method = requestLine[0].ToUpperInvariant();
        var target = requestLine[1];
        var version = requestLine[2];

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrEmpty(line)) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (headers.ContainsKey(name)) headers[name] += ", " + value;
            else headers[name] = value;
        }

        var contentLength = 0;
        if (headers.TryGetValue("content-length", out var lengthText) && !string.IsNullOrWhiteSpace(lengthText))
        {
            if (!int.TryParse(lengthText, out contentLength) || contentLength < 0)
                throw new HttpRequestExceptionEx(400, "BAD_REQUEST", "Invalid Content-Length.");
            if (contentLength > MaxBodyBytes)
                throw new HttpRequestExceptionEx(413, "PAYLOAD_TOO_LARGE", "Request body is too large.");
        }

        var body = new byte[contentLength];
        var alreadyRead = (int)header.Length - (headerEnd + 4);
        var bodyOffset = 0;
        if (alreadyRead > 0)
        {
            var copy = Math.Min(alreadyRead, contentLength);
            Array.Copy(all, headerEnd + 4, body, 0, copy);
            bodyOffset = copy;
        }
        while (bodyOffset < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(bodyOffset, contentLength - bodyOffset), ct)
                .ConfigureAwait(false);
            if (read <= 0) throw new InvalidDataException("Connection closed before request body completed.");
            bodyOffset += read;
        }

        var path = target;
        var queryIndex = path.IndexOf('?');
        if (queryIndex >= 0) path = path[..queryIndex];
        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute) &&
            absolute.Scheme is "http" or "https")
        {
            path = absolute.AbsolutePath;
        }
        if (!path.StartsWith('/')) path = "/" + path;

        return new HttpRequestData
        {
            Method = method,
            Target = target,
            Path = path,
            Version = version,
            Headers = headers,
            Body = body
        };
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (var i = 3; i < length; i++)
        {
            if (data[i - 3] == (byte)'\r' && data[i - 2] == (byte)'\n' &&
                data[i - 1] == (byte)'\r' && data[i] == (byte)'\n')
                return i - 3;
        }
        return -1;
    }

    private static JsonDocument? ParseJsonBody(byte[] body)
    {
        if (body.Length == 0) return null;
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { return null; }
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static Dictionary<string, string> BuildCorsHeaders(string? origin)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(origin))
        {
            headers["Access-Control-Allow-Origin"] = origin;
            headers["Vary"] = "Origin";
        }
        else
        {
            headers["Access-Control-Allow-Origin"] = "*";
        }
        headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        headers["Access-Control-Allow-Headers"] = "Content-Type, X-Pairing-Pin, Authorization";
        headers["Access-Control-Expose-Headers"] =
            "X-Preview-Frame-Id, X-Preview-Item-Id, X-Preview-Position-Ticks, X-Preview-Width, X-Preview-Height, X-Preview-Source";
        headers["Access-Control-Max-Age"] = "600";
        headers["Access-Control-Allow-Private-Network"] = "true";
        return headers;
    }

    private static int HttpStatusForCode(string? code) => code switch
    {
        "QUEUE_BUSY" or "RATE_LIMITED" => 429,
        "UNKNOWN_COMMAND" or "INVALID_COMMAND" or "BAD_REQUEST" or "INVALID_SERVER" => 400,
        "AUTH_REQUIRED" or "AUTH_EXPIRED" => 401,
        "FORBIDDEN" or "FORBIDDEN_USER" => 403,
        "ITEM_NOT_FOUND" => 404,
        "NO_PLAYBACK" or "NOT_SEEKABLE" or "NO_CHAPTERS" or "NO_ADJACENT_MEDIA" or "NO_SELECTION" or "NO_BINDING"
            or "PLAYER_NOT_INSTALLED" or "PLAYER_PATH_INVALID" or "PLAYER_ERROR" or "PLAYBACK_FAILED" or "AUDIO_ONLY" => 409,
        "UNSUPPORTED" or "PREVIEW_UNSUPPORTED" => 422,
        "PREVIEW_UNAVAILABLE" => 503,
        _ => 500
    };

    private static async Task WriteJsonAsync(Stream stream, int statusCode, object payload,
        Dictionary<string, string> extraHeaders, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await WriteRawResponseAsync(stream, statusCode, bytes, "application/json; charset=utf-8",
            extraHeaders, ct).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsyncObject(Stream stream, int statusCode,
        Dictionary<string, object?> payload, Dictionary<string, string> extraHeaders, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await WriteRawResponseAsync(stream, statusCode, bytes, "application/json; charset=utf-8",
            extraHeaders, ct).ConfigureAwait(false);
    }

    private static async Task WriteRawResponseAsync(Stream stream, int statusCode, byte[] body,
        string contentType, Dictionary<string, string> extraHeaders, CancellationToken ct)
    {
        var reason = statusCode switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            409 => "Conflict",
            413 => "Payload Too Large",
            422 => "Unprocessable Entity",
            429 => "Too Many Requests",
            431 => "Request Header Fields Too Large",
            500 => "Internal Server Error",
            503 => "Service Unavailable",
            _ => "Error"
        };
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(statusCode).Append(' ').Append(reason).Append("\r\n");
        sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        sb.Append("Connection: close\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("X-Content-Type-Options: nosniff\r\n");
        sb.Append("Referrer-Policy: no-referrer\r\n");
        foreach (var pair in extraHeaders)
            sb.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
        sb.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
        if (body.Length > 0) await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------- disposal

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _bindings.Changed -= OnBindingsChanged; } catch { /* ignore */ }
        try { StopAsync().GetAwaiter().GetResult(); } catch { /* ignore */ }
        try { _discovery?.Dispose(); } catch { /* ignore */ }
        _commandGate.Dispose();
        _lifecycleGate.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _bindings.Changed -= OnBindingsChanged; } catch { /* ignore */ }
        try { await StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
        try { _discovery?.Dispose(); } catch { /* ignore */ }
        _commandGate.Dispose();
        _lifecycleGate.Dispose();
    }
}
