using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Server.Core;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Services;
using EmbyLauncher.Server.Storage;

namespace EmbyLauncher.Server.Host;

/// <summary>
/// HTTP/1.1 host for the standalone media server. Serves the unified /api/v1
/// contract, the browser interface, authenticated byte-range streaming, and an
/// Emby-compatible adapter for the existing Windows/Android launcher clients.
/// </summary>
public sealed class StandaloneServerHost : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxBodyBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions EmbyJson = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ServerConfig _config;
    private readonly ServerDatabase _db;
    private readonly LibraryScanner _scanner;
    private readonly ArtworkGenerator _artwork;
    private readonly string _artworkDirectory;
    private readonly string _configPath;
    private readonly Action<string>? _log;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Task? _discoveryLoop;
    private System.Net.Sockets.UdpClient? _discoverySocket;
    private int _actualPort;

    public bool IsRunning => _listener is not null;
    public int Port => _actualPort;
    public string BaseUrl => $"http://127.0.0.1:{_actualPort}";

    public StandaloneServerHost(ServerConfig config, ServerDatabase db, LibraryScanner scanner,
        ArtworkGenerator artwork, string artworkDirectory, Action<string>? log = null)
    {
        _config = config;
        _db = db;
        _scanner = scanner;
        _artwork = artwork;
        _artworkDirectory = artworkDirectory;
        _configPath = Path.GetDirectoryName(Path.GetFullPath(artworkDirectory))!;
        _log = log;
    }

    public void Start()
    {
        if (_listener is not null) return;
        _listener = new TcpListener(IPAddress.Any, Math.Clamp(_config.Port, 1, 65535));
        _listener.Start();
        _actualPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _config.Port = _actualPort;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts!.Token));
        try
        {
            _discoverySocket = new System.Net.Sockets.UdpClient(7359);
            _discoveryLoop = Task.Run(() => DiscoveryLoopAsync(_discoverySocket, _cts.Token));
        }
        catch (Exception ex)
        {
            // Another Emby server may already own UDP 7359; discovery is best effort.
            _discoverySocket = null;
            _log?.Invoke("UDP discovery responder unavailable: " + ex.Message);
        }
        _log?.Invoke($"Standalone server listening on 0.0.0.0:{_actualPort} (LAN only).");
    }

    private async Task DiscoveryLoopAsync(System.Net.Sockets.UdpClient socket, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var received = await socket.ReceiveAsync(ct).ConfigureAwait(false);
                if (received.Buffer.Length == 0) continue;
                var text = Encoding.UTF8.GetString(received.Buffer);
                if (!text.Contains("EmbyServer", StringComparison.OrdinalIgnoreCase)) continue;
                var address = NetworkGuard.GetLanAddresses(_actualPort)
                    .FirstOrDefault(a => !a.Contains("127.0.0.1", StringComparison.Ordinal)) ?? BaseUrl;
                var payload = ServerJson.Serialize(new Dictionary<string, object?>
                {
                    ["Address"] = address,
                    ["Id"] = _config.ServerId,
                    ["Name"] = _config.ServerName,
                    ["Version"] = _config.Version,
                    ["ProductName"] = "Standalone Media Server",
                    ["ServerType"] = "standalone"
                });
                var bytes = Encoding.UTF8.GetBytes(payload);
                await socket.SendAsync(bytes, bytes.Length, received.RemoteEndPoint).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        try { _discoverySocket?.Close(); } catch { /* ignore */ }
        _discoverySocket = null;
        _listener = null;
        _acceptLoop = null;
        _log?.Invoke("Standalone server stopped.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private readonly record struct HttpRequest(
        string Method, string Path, Dictionary<string, string> Query,
        Dictionary<string, string> Headers, byte[] Body)
    {
        public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : string.Empty;
        public string QueryValue(string name) => Query.TryGetValue(name, out var v) ? v : string.Empty;
        public string Token() => ExtractToken(this);
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new List<byte>(1024);
        var chunk = new byte[4096];
        var headerEnd = -1;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (headerEnd < 0)
        {
            if (DateTime.UtcNow > deadline || ct.IsCancellationRequested) return null;
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read <= 0) return null;
            for (var i = 0; i < read; i++) buffer.Add(chunk[i]);
            headerEnd = FindHeaderEnd(buffer);
            if (buffer.Count > MaxHeaderBytes) return null;
        }
        var headerText = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var method = first[0].ToUpperInvariant();
        var rawTarget = first[1];
        var q = rawTarget.IndexOf('?');
        var rawPath = q >= 0 ? rawTarget[..q] : rawTarget;
        var rawQuery = q >= 0 ? rawTarget[(q + 1)..] : string.Empty;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        var bodyLength = 0;
        if (headers.TryGetValue("Content-Length", out var lenText))
            int.TryParse(lenText, NumberStyles.Integer, CultureInfo.InvariantCulture, out bodyLength);
        if (bodyLength < 0 || bodyLength > MaxBodyBytes) return null;
        var body = new byte[bodyLength];
        var bodyStart = headerEnd + 4;
        var already = Math.Min(bodyLength, Math.Max(0, buffer.Count - bodyStart));
        if (already > 0) buffer.CopyTo(bodyStart, body, 0, already);
        var offset = already;
        while (offset < bodyLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(offset, bodyLength - offset), ct).ConfigureAwait(false);
            if (read <= 0) break;
            offset += read;
        }
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair[..eq] : pair;
            var value = eq >= 0 ? pair[(eq + 1)..] : string.Empty;
            try
            {
                query[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch { /* ignore malformed escape */ }
        }
        string path;
        try { path = Uri.UnescapeDataString(rawPath); }
        catch { path = rawPath; }
        return new HttpRequest(method, path, query, headers, body);
    }

    private static int FindHeaderEnd(List<byte> buffer)
    {
        for (var i = 0; i + 3 < buffer.Count; i++)
            if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                return i;
        return -1;
    }

    private static string ExtractToken(HttpRequest request)
    {
        var auth = request.Header("Authorization");
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth[7..].Trim();
        if (auth.StartsWith("Token ", StringComparison.OrdinalIgnoreCase))
            return auth[6..].Trim('"', ' ');
        var emby = request.Header("X-Emby-Token");
        if (!string.IsNullOrWhiteSpace(emby)) return emby.Trim();
        foreach (var headerValue in new[] { request.Header("X-Emby-Authorization"), auth })
        {
            var idx = headerValue.IndexOf("Token=\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var rest = headerValue[(idx + 7)..];
            var end = rest.IndexOf('"');
            if (end >= 0) return rest[..end].Trim();
        }
        var queryToken = request.QueryValue("token");
        return string.IsNullOrWhiteSpace(queryToken) ? request.QueryValue("api_key") : queryToken;
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 20000;
                client.SendTimeout = 30000;
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, ct).ConfigureAwait(false);
                if (request is null) return;
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.Loopback;
                if (_config.LocalNetworkOnly && !NetworkGuard.IsLocalNetwork(remoteIp))
                {
                    await WriteErrorAsync(stream, request.Value.Method, 403, "NETWORK_RESTRICTED",
                        "This server is restricted to the local network.", ct).ConfigureAwait(false);
                    return;
                }
                await RouteAsync(stream, request.Value, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
            catch (Exception ex)
            {
                _log?.Invoke("HTTP request error: " + ex);
            }
        }
    }

    private ServerInfoDto ServerInfo()
    {
        var info = _config.ToDto();
        info.LanAddresses = NetworkGuard.GetLanAddresses(_actualPort);
        return info;
    }

    private UserDto? Authorize(HttpRequest request)
    {
        var token = request.Token();
        if (string.IsNullOrWhiteSpace(token)) return null;
        return _db.ValidateToken(ServerCrypto.Sha256Base64Url(token));
    }

    private T ReadBody<T>(HttpRequest request) where T : new()
    {
        if (request.Body.Length == 0) return new T();
        try
        {
            return ServerJson.Deserialize<T>(Encoding.UTF8.GetString(request.Body)) ?? new T();
        }
        catch (JsonException ex)
        {
            throw new ServerException(400, "BAD_REQUEST", "Invalid JSON: " + ex.Message);
        }
    }

    private async Task RouteAsync(NetworkStream stream, HttpRequest request, CancellationToken ct)
    {
        var path = request.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";
        var method = request.Method;

        // Browser UI (no credentials required for static assets)
        if (path == "/" || path == "/web" || path == "/web/index.html")
        {
            await WriteTextAsync(stream, method, 200, "text/html; charset=utf-8", BrowserWebUi.Html, ct).ConfigureAwait(false);
            return;
        }
        if (path == "/web/app.js")
        {
            await WriteTextAsync(stream, method, 200, "application/javascript; charset=utf-8", BrowserWebUi.Js, ct).ConfigureAwait(false);
            return;
        }
        if (path == "/web/app.css")
        {
            await WriteTextAsync(stream, method, 200, "text/css; charset=utf-8", BrowserWebUi.Css, ct).ConfigureAwait(false);
            return;
        }

        // Emby WebSocket is not implemented in v1; return 404 (never 401) so
        // clients do not misinterpret an unsupported upgrade as token rejection.
        if (path == "/embywebsocket")
        {
            await WriteErrorAsync(stream, method, 404, "NOT_IMPLEMENTED",
                "WebSocket is not supported by the standalone media server in v1.", ct).ConfigureAwait(false);
            return;
        }

        // Public info (unauthenticated)
        if (method == "GET" && path is "/api/v1/system/info/public" or "/System/Info/Public")
        {
            if (path.StartsWith("/System/", StringComparison.Ordinal))
                await WriteEmbyPublicInfoAsync(stream, method, ct).ConfigureAwait(false);
            else
                await WriteJsonAsync(stream, method, 200, ServerInfo(), ct).ConfigureAwait(false);
            return;
        }

        // Initialization (only once)
        if (method == "POST" && path == "/api/v1/setup/initialize")
        {
            await HandleInitializeAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }

        // Authentication
        if (method == "POST" && path == "/api/v1/auth/login")
        {
            await HandleApiLoginAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if (method == "POST" && path == "/Users/AuthenticateByName")
        {
            await HandleEmbyLoginAsync(stream, request, ct).ConfigureAwait(false);
            return;
        }
        if (method == "POST" && path == "/api/v1/auth/logout")
        {
            var token = request.Token();
            if (!string.IsNullOrWhiteSpace(token))
                _db.RevokeToken(ServerCrypto.Sha256Base64Url(token));
            await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }

        // Everything else requires a valid bearer token.
        var user = Authorize(request);
        if (user is null)
        {
            await WriteErrorAsync(stream, method, 401, "UNAUTHORIZED",
                "A valid bearer token is required.", ct).ConfigureAwait(false);
            return;
        }

        // Emby-compatible client adapter
        if (path.StartsWith("/System/", StringComparison.Ordinal) ||
            path.StartsWith("/Users/", StringComparison.Ordinal) ||
            path.StartsWith("/Items/", StringComparison.Ordinal) ||
            path.StartsWith("/Videos/", StringComparison.Ordinal) ||
            path.StartsWith("/Sessions/", StringComparison.Ordinal) ||
            path.StartsWith("/Library/", StringComparison.Ordinal) ||
            path.StartsWith("/Shows/", StringComparison.Ordinal) ||
            path == "/Genres" ||
            path == "/embywebsocket")
        {
            try
            {
                await HandleEmbyCompatAsync(stream, request, user, ct).ConfigureAwait(false);
            }
            catch (ServerException ex)
            {
                await WriteErrorAsync(stream, request.Method, ex.Status, ex.Code, ex.Message, ct).ConfigureAwait(false);
            }
            return;
        }

        // Unified /api/v1 contract
        if (!path.StartsWith("/api/v1/", StringComparison.Ordinal))
        {
            await WriteErrorAsync(stream, method, 404, "NOT_FOUND", "Endpoint not found.", ct).ConfigureAwait(false);
            return;
        }

        var route = path["/api/v1/".Length..];
        var segments = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            await HandleApiV1Async(stream, request, user, segments, ct).ConfigureAwait(false);
        }
        catch (ServerException ex)
        {
            await WriteErrorAsync(stream, method, ex.Status, ex.Code, ex.Message, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleInitializeAsync(NetworkStream stream, HttpRequest request, CancellationToken ct)
    {
        if (_db.CountUsers() > 0)
        {
            await WriteErrorAsync(stream, request.Method, 409, "SERVER_ALREADY_INITIALIZED",
                "This server has already been initialized.", ct).ConfigureAwait(false);
            return;
        }
        var body = ReadBody<InitializeRequest>(request);
        var error = ValidateInitialization(body);
        if (error is not null)
        {
            await WriteErrorAsync(stream, request.Method, 400, "BAD_REQUEST", error, ct).ConfigureAwait(false);
            return;
        }
        var serverId = string.IsNullOrWhiteSpace(_config.ServerId) ? ServerCrypto.NewId() : _config.ServerId;
        var user = _db.CreateAdmin(body.Username.Trim(), ServerCrypto.HashPassword(body.Password))!;
        _config.ServerId = serverId;
        _config.ServerName = body.ServerName.Trim();
        _config.Initialized = true;
        if (body.Port is > 0 and <= 65535) _config.Port = body.Port.Value;
        _db.SetState("serverId", serverId);
        _db.SetState("serverName", _config.ServerName);
        _db.SetState("initializedAt", ServerDatabase.UtcNow());
        _db.SetState("apiVersion", _config.ApiVersion);
        Directory.CreateDirectory(_configPath);
        ServerConfigStore.Save(Path.Combine(_configPath, "server.json"), _config);
        var token = IssueToken(user.Id);
        await WriteJsonAsync(stream, request.Method, 201,
            new AuthResponseDto { Token = token, User = user, Server = ServerInfo() }, ct).ConfigureAwait(false);
    }

    private static string? ValidateInitialization(InitializeRequest body)
    {
        if (string.IsNullOrWhiteSpace(body.ServerName) || body.ServerName.Trim().Length > 100)
            return "Server name is required (1–100 characters).";
        var username = body.Username.Trim();
        if (username.Length is < 3 or > 64 || !System.Text.RegularExpressions.Regex.IsMatch(username, @"^[A-Za-z0-9._-]+$"))
            return "Username must be 3–64 characters using letters, digits, '.', '_' or '-'.";
        if (body.Password.Length < 8 || body.Password.Length > 256)
            return "Password must be at least 8 characters.";
        if (!string.Equals(body.Password, body.ConfirmPassword, StringComparison.Ordinal))
            return "Passwords do not match.";
        return null;
    }

    private string IssueToken(string userId)
    {
        var token = ServerCrypto.NewToken();
        _db.AddToken(ServerCrypto.Sha256Base64Url(token), userId, DateTime.UtcNow.AddDays(90));
        return token;
    }

    private async Task HandleApiLoginAsync(NetworkStream stream, HttpRequest request, CancellationToken ct)
    {
        var body = ReadBody<LoginRequest>(request);
        var user = _db.FindUser(body.Username.Trim());
        var hash = user is null ? null : _db.GetPasswordHash(user.Username);
        if (user is null || hash is null || !ServerCrypto.VerifyPassword(body.Password, hash))
        {
            await WriteErrorAsync(stream, request.Method, 401, "INVALID_CREDENTIALS",
                "Invalid username or password.", ct).ConfigureAwait(false);
            return;
        }
        await WriteJsonAsync(stream, request.Method, 200,
            new AuthResponseDto { Token = IssueToken(user.Id), User = user, Server = ServerInfo() }, ct).ConfigureAwait(false);
    }

    private async Task HandleApiV1Async(NetworkStream stream, HttpRequest request, UserDto user,
        string[] s, CancellationToken ct)
    {
        var method = request.Method;
        if (s.Length == 0)
            throw new ServerException(404, "NOT_FOUND", "Endpoint not found.");

        switch (s[0])
        {
            case "system" when s.Length == 2 && s[1] == "info" && method == "GET":
                await WriteJsonAsync(stream, method, 200, ServerInfo(), ct).ConfigureAwait(false);
                return;
            case "auth" when s.Length == 2 && s[1] == "me" && method == "GET":
                await WriteJsonAsync(stream, method, 200, user, ct).ConfigureAwait(false);
                return;

            case "folders":
                await HandleFoldersAsync(stream, request, s, ct).ConfigureAwait(false);
                return;
            case "libraries":
                await HandleLibrariesAsync(stream, request, s, ct).ConfigureAwait(false);
                return;
            case "scans":
                if (method == "GET" && s.Length == 1)
                    await WriteJsonAsync(stream, method, 200, new { scans = _db.GetScans() }, ct).ConfigureAwait(false);
                else if (method == "GET" && s.Length == 2 && Guid.TryParse(s[1], out _))
                {
                    var scan = _db.GetScan(s[1]) ?? throw new ServerException(404, "NOT_FOUND", "Scan not found.");
                    await WriteJsonAsync(stream, method, 200, scan, ct).ConfigureAwait(false);
                }
                else throw new ServerException(404, "NOT_FOUND", "Scan endpoint not found.");
                return;
            case "items":
                await HandleItemsAsync(stream, request, s, ct).ConfigureAwait(false);
                return;
            case "artwork":
                await HandleArtworkAsync(stream, request, s, ct).ConfigureAwait(false);
                return;
            default:
                throw new ServerException(404, "NOT_FOUND", "Endpoint not found.");
        }
    }

    private async Task HandleFoldersAsync(NetworkStream stream, HttpRequest request, string[] s, CancellationToken ct)
    {
        var method = request.Method;
        if (s.Length == 1)
        {
            if (method == "GET")
            {
                await WriteJsonAsync(stream, method, 200, new { folders = _db.GetFolders() }, ct).ConfigureAwait(false);
                return;
            }
            if (method == "POST")
            {
                var body = ReadBody<FolderRequest>(request);
                if (string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.Reference))
                    throw new ServerException(400, "BAD_REQUEST", "Folder name and reference are required.");
                if (body.Kind != "path")
                    throw new ServerException(400, "BAD_REQUEST", "Windows server supports 'path' folder references.");
                var full = Path.GetFullPath(body.Reference);
                if (!Directory.Exists(full))
                    throw new ServerException(400, "BAD_REQUEST", "The selected directory does not exist or is inaccessible.");
                var folder = _db.AddFolder(body.Name.Trim(), full, "path");
                await WriteJsonAsync(stream, method, 201, folder, ct).ConfigureAwait(false);
                return;
            }
        }
        else if (s.Length >= 2 && Guid.TryParse(s[1], out _))
        {
            var folder = _db.GetFolder(s[1]) ?? throw new ServerException(404, "NOT_FOUND", "Folder not found.");
            if (s.Length == 2 && method == "DELETE")
            {
                _db.DeleteFolder(folder.Id);
                await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
                return;
            }
            if (s.Length == 3 && s[2] == "availability" && method == "GET")
            {
                var available = folder.Kind == "path" && Directory.Exists(folder.Reference);
                _db.SetFolderAvailability(folder.Id, available);
                await WriteJsonAsync(stream, method, 200, new { id = folder.Id, available }, ct).ConfigureAwait(false);
                return;
            }
        }
        throw new ServerException(404, "NOT_FOUND", "Folder endpoint not found.");
    }

    private async Task HandleLibrariesAsync(NetworkStream stream, HttpRequest request, string[] s, CancellationToken ct)
    {
        var method = request.Method;
        if (s.Length == 1)
        {
            if (method == "GET")
            {
                await WriteJsonAsync(stream, method, 200, new { libraries = _db.GetLibraries() }, ct).ConfigureAwait(false);
                return;
            }
            if (method == "POST")
            {
                var body = ReadBody<LibraryRequest>(request);
                ValidateLibrary(body);
                var created = _db.AddLibrary(body.Name.Trim(), body.Type, body.FolderIds);
                await WriteJsonAsync(stream, method, 201, created, ct).ConfigureAwait(false);
                return;
            }
        }
        else if (s.Length >= 2 && Guid.TryParse(s[1], out _))
        {
            if (s.Length == 2)
            {
                if (method == "GET")
                {
                    var lib = _db.GetLibrary(s[1]) ?? throw new ServerException(404, "NOT_FOUND", "Library not found.");
                    await WriteJsonAsync(stream, method, 200, lib, ct).ConfigureAwait(false);
                    return;
                }
                if (method == "PUT")
                {
                    var body = ReadBody<LibraryRequest>(request);
                    ValidateLibrary(body);
                    var updated = _db.UpdateLibrary(s[1], body.Name.Trim(), body.Type, body.FolderIds)
                        ?? throw new ServerException(404, "NOT_FOUND", "Library not found.");
                    await WriteJsonAsync(stream, method, 200, updated, ct).ConfigureAwait(false);
                    return;
                }
                if (method == "DELETE")
                {
                    if (!_db.DeleteLibrary(s[1])) throw new ServerException(404, "NOT_FOUND", "Library not found.");
                    await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
                    return;
                }
            }
            if (s.Length == 3 && s[2] == "scan" && method == "POST")
            {
                var scan = _scanner.StartScan(s[1]);
                await WriteJsonAsync(stream, method, 202, scan, ct).ConfigureAwait(false);
                return;
            }
            if (s.Length == 3 && s[2] == "items" && method == "GET")
            {
                var items = QueryItems(request, s[1]);
                await WriteJsonAsync(stream, method, 200, items, ct).ConfigureAwait(false);
                return;
            }
            if (s.Length == 3 && s[2] == "artwork" && method == "POST")
            {
                var body = ReadBody<ArtworkRequest>(request);
                var job = _artwork.StartLibraryJob(s[1], body.Variant);
                await WriteJsonAsync(stream, method, 202, job, ct).ConfigureAwait(false);
                return;
            }
        }
        throw new ServerException(404, "NOT_FOUND", "Library endpoint not found.");
    }

    private static void ValidateLibrary(LibraryRequest body)
    {
        if (string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > 100)
            throw new ServerException(400, "BAD_REQUEST", "Library name is required (1–100 characters).");
        if (body.Type is not ("movies" or "tvshows" or "music" or "othervideos"))
            throw new ServerException(400, "BAD_REQUEST", "Library type must be movies, tvshows, music or othervideos.");
        if (body.FolderIds is null || body.FolderIds.Count == 0)
            throw new ServerException(400, "BAD_REQUEST", "At least one registered folder is required.");
    }

    private ItemsResponseDto QueryItems(HttpRequest request, string? libraryId = null)
    {
        int.TryParse(request.QueryValue("limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit);
        int.TryParse(request.QueryValue("offset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset);
        var items = _db.GetMediaItems(
            libraryId ?? (string.IsNullOrWhiteSpace(request.QueryValue("libraryId")) ? null : request.QueryValue("libraryId")),
            string.IsNullOrWhiteSpace(request.QueryValue("type")) ? null : request.QueryValue("type"),
            string.IsNullOrWhiteSpace(request.QueryValue("parentId")) ? null : request.QueryValue("parentId"),
            string.IsNullOrWhiteSpace(request.QueryValue("search")) ? null : request.QueryValue("search"),
            limit == 0 ? 500 : limit, offset);
        var total = _db.CountMediaItems(libraryId);
        return new ItemsResponseDto { Items = items, TotalCount = total };
    }

    private async Task HandleItemsAsync(NetworkStream stream, HttpRequest request, string[] s, CancellationToken ct)
    {
        var method = request.Method;
        if (s.Length == 1 && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200, QueryItems(request), ct).ConfigureAwait(false);
            return;
        }
        if (s.Length >= 2 && Guid.TryParse(s[1], out _))
        {
            var item = _db.GetMediaItem(s[1]) ?? throw new ServerException(404, "NOT_FOUND", "Media item not found.");
            if (s.Length == 2 && method == "GET")
            {
                await WriteJsonAsync(stream, method, 200, item, ct).ConfigureAwait(false);
                return;
            }
            if (s.Length == 3 && s[2] == "stream" && method is "GET" or "HEAD")
            {
                await StreamMediaAsync(stream, request, item, ct).ConfigureAwait(false);
                return;
            }
            if (s.Length == 3 && s[2] == "artwork")
            {
                if (method == "GET")
                {
                    var variant = request.QueryValue("variant");
                    if (variant != "landscape" && variant != "portrait") variant = "landscape";
                    await ServeArtworkAsync(stream, method, item.Id, variant, ct).ConfigureAwait(false);
                    return;
                }
                if (method == "POST")
                {
                    var body = ReadBody<ArtworkRequest>(request);
                    var job = _artwork.StartItemJob(item.Id, body.Variant);
                    await WriteJsonAsync(stream, method, 202, job, ct).ConfigureAwait(false);
                    return;
                }
            }
        }
        throw new ServerException(404, "NOT_FOUND", "Item endpoint not found.");
    }

    private async Task HandleArtworkAsync(NetworkStream stream, HttpRequest request, string[] s, CancellationToken ct)
    {
        var method = request.Method;
        if (s.Length == 3 && s[1] == "jobs" && method == "GET")
        {
            var job = _db.GetArtworkJob(s[2]) ?? throw new ServerException(404, "NOT_FOUND", "Artwork job not found.");
            await WriteJsonAsync(stream, method, 200, job, ct).ConfigureAwait(false);
            return;
        }
        throw new ServerException(404, "NOT_FOUND", "Artwork endpoint not found.");
    }

    private async Task ServeArtworkAsync(NetworkStream stream, string method, string itemId, string variant, CancellationToken ct)
    {
        var record = _db.GetArtwork(itemId, variant)
            ?? throw new ServerException(404, "ARTWORK_NOT_FOUND", "Artwork has not been generated for this variant.");
        var path = Path.GetFullPath(Path.Combine(_artworkDirectory, Path.GetFileName(record.FilePath)));
        if (!path.StartsWith(Path.GetFullPath(_artworkDirectory) + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !File.Exists(path))
            throw new ServerException(404, "ARTWORK_NOT_FOUND", "Artwork file is missing.");
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        await WriteBytesAsync(stream, method, 200, "image/jpeg", bytes, null, ct).ConfigureAwait(false);
    }

    private async Task StreamMediaAsync(NetworkStream stream, HttpRequest request, MediaItemDto item, CancellationToken ct)
    {
        var folder = _db.GetFolder(item.FolderId);
        if (folder is null || !folder.Available)
            throw new ServerException(410, "MEDIA_UNAVAILABLE", "The registered folder for this item is unavailable.");
        var full = Path.GetFullPath(item.FileReference);
        var root = Path.GetFullPath(folder.Reference);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ServerException(403, "FORBIDDEN", "Item does not belong to the registered folder.");
        if (!File.Exists(full))
        {
            _db.SetFolderAvailability(folder.Id, false);
            _db.MarkFolderItemsUnavailable(folder.Id, true);
            throw new ServerException(410, "MEDIA_UNAVAILABLE", "The media file is missing or inaccessible.");
        }

        var length = new FileInfo(full).Length;
        long start = 0, end = length - 1;
        var range = request.Header("Range");
        int status = 200;
        string? contentRange = null;
        if (!string.IsNullOrWhiteSpace(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = range[6..].Trim();
            var dash = spec.IndexOf('-');
            if (dash < 0) throw new ServerException(416, "RANGE_NOT_SATISFIABLE", "Invalid Range header.");
            if (dash == 0)
            {
                if (!long.TryParse(spec[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                    throw new ServerException(416, "RANGE_NOT_SATISFIABLE", "Invalid suffix range.");
                start = Math.Max(0, length - suffix);
                end = length - 1;
            }
            else
            {
                if (!long.TryParse(spec[..dash], NumberStyles.Integer, CultureInfo.InvariantCulture, out start))
                    throw new ServerException(416, "RANGE_NOT_SATISFIABLE", "Invalid Range header.");
                if (dash < spec.Length - 1)
                {
                    if (!long.TryParse(spec[(dash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out end))
                        throw new ServerException(416, "RANGE_NOT_SATISFIABLE", "Invalid Range header.");
                }
                else end = length - 1;
            }
            if (start < 0 || start >= length || end < start)
                throw new ServerException(416, "RANGE_NOT_SATISFIABLE", "Requested range is not satisfiable.");
            end = Math.Min(end, length - 1);
            status = 206;
            contentRange = $"bytes {start}-{end}/{length}";
        }
        else if (length == 0)
        {
            await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        var toSend = end - start + 1;
        var contentType = ContentTypeFor(item.Container);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = contentType,
            ["Accept-Ranges"] = "bytes",
            ["Content-Length"] = toSend.ToString(CultureInfo.InvariantCulture),
            ["Content-Disposition"] = "inline",
            ["X-Content-Type-Options"] = "nosniff",
            ["Cache-Control"] = "private, no-store"
        };
        if (contentRange is not null) headers["Content-Range"] = contentRange;
        await WriteHeadersAsync(stream, status, headers, ct).ConfigureAwait(false);
        if (request.Method == "HEAD") return;
        try
        {
            using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            var remaining = toSend;
            while (remaining > 0)
            {
                var want = (int)Math.Min(buffer.Length, remaining);
                var read = await file.ReadAsync(buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                if (read <= 0) break;
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                remaining -= read;
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* client stopped playback */ }
    }

    private static string ContentTypeFor(string? container) => container?.ToLowerInvariant() switch
    {
        "mp4" or "m4v" => "video/mp4",
        "mkv" => "video/x-matroska",
        "webm" => "video/webm",
        "avi" => "video/x-msvideo",
        "mov" => "video/quicktime",
        "ts" or "m2ts" => "video/mp2t",
        "mpg" or "mpeg" => "video/mpeg",
        "wmv" => "video/x-ms-wmv",
        "flv" => "video/x-flv",
        "mp3" => "audio/mpeg",
        "flac" => "audio/flac",
        "m4a" => "audio/mp4",
        "aac" => "audio/aac",
        "ogg" or "opus" => "audio/ogg",
        "wav" => "audio/wav",
        "wma" => "audio/x-ms-wma",
        _ => "application/octet-stream"
    };

    // --------------------------------------------------- Emby-compatible adapter

    private static string EmbyCollectionType(string type) => type switch
    {
        "movies" => "movies", "tvshows" => "tvshows", "music" => "music", _ => "other"
    };

    private static string EmbyItemType(MediaItemDto item, string libraryType) => libraryType switch
    {
        "tvshows" => "Episode",
        "music" => "Audio",
        "movies" => "Movie",
        _ => item.MediaType == "audio" ? "Audio" : "Video"
    };

    private Dictionary<string, object?> EmbyUserDto(UserDto user) => new()
    {
        ["Id"] = user.Id,
        ["Name"] = user.Username,
        ["ServerId"] = _config.ServerId,
        ["ServerName"] = _config.ServerName,
        ["HasPassword"] = true,
        ["HasConfiguredPassword"] = true,
        ["IsAdmin"] = user.IsAdmin
    };

    private static Dictionary<string, object?> EmbyUserDataDict(UserItemDataDto data) => new()
    {
        ["Played"] = data.Played,
        ["IsFavorite"] = data.Favorite,
        ["PlaybackPositionTicks"] = (long)Math.Round(data.PositionSeconds * 10_000_000)
    };

    private Dictionary<string, object?> EmbyItemDto(MediaItemDto item, UserItemDataDto data)
    {
        var lib = _db.GetLibrary(item.LibraryId);
        var type = lib?.Type ?? "othervideos";
        var streamUrl = $"/api/v1/items/{item.Id}/stream";
        var dict = new Dictionary<string, object?>
        {
            ["Id"] = item.Id,
            ["Name"] = item.Title,
            ["Type"] = EmbyItemType(item, type),
            ["MediaType"] = item.MediaType == "audio" ? "Audio" : "Video",
            ["CollectionType"] = EmbyCollectionType(type),
            ["ParentId"] = item.LibraryId,
            ["Container"] = item.Container,
            ["DateCreated"] = item.DateModified,
            ["RunTimeTicks"] = item.DurationSeconds.HasValue ? (long)(item.DurationSeconds.Value * 10_000_000) : 0L,
            ["Width"] = item.Width,
            ["Height"] = item.Height,
            ["VideoCodec"] = item.VideoCodec,
            ["AudioCodec"] = item.AudioCodec,
            ["SeriesName"] = item.SeriesName,
            ["IndexNumber"] = item.EpisodeNumber,
            ["ParentIndexNumber"] = item.SeasonNumber,
            ["Album"] = item.Album,
            ["Artists"] = item.Artist is null ? null : new[] { item.Artist },
            ["UserData"] = EmbyUserDataDict(data)
        };
        if (item.ArtworkLandscape || item.ArtworkPortrait)
            dict["ImageTags"] = new Dictionary<string, string> { ["Primary"] = item.Id, ["Thumb"] = item.Id };
        var streams = new List<Dictionary<string, object?>>();
        if (item.VideoCodec is not null)
            streams.Add(new() { ["Codec"] = item.VideoCodec, ["CodecType"] = "Video", ["Type"] = "Video", ["Width"] = item.Width, ["Height"] = item.Height, ["AverageFrameRate"] = item.FrameRate });
        foreach (var track in item.AudioTracks ?? new List<TrackDto>())
        {
            streams.Add(new()
            {
                ["Codec"] = track.Codec, ["CodecType"] = "Audio", ["Type"] = "Audio",
                ["Language"] = track.Language, ["Channels"] = track.Channels, ["DisplayTitle"] = track.Title
            });
        }
        foreach (var track in item.SubtitleTracks ?? new List<TrackDto>())
        {
            streams.Add(new()
            {
                ["Codec"] = track.Codec, ["CodecType"] = "Subtitle", ["Type"] = "Subtitle",
                ["Language"] = track.Language, ["DisplayTitle"] = track.Title
            });
        }
        if (streams.Count > 0) dict["MediaStreams"] = streams;
        dict["MediaSources"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["Id"] = item.Id,
                ["Name"] = item.OriginalFileName,
                ["Path"] = streamUrl,
                ["DirectStreamUrl"] = streamUrl,
                ["Protocol"] = "Http",
                ["Container"] = item.Container,
                ["Size"] = item.FileSize,
                ["SupportsDirectPlay"] = true,
                ["SupportsDirectStream"] = true,
                ["SupportsTranscoding"] = false,
                ["Bitrate"] = item.Bitrate
            }
        };
        return dict;
    }

    private Dictionary<string, object?> EmbyItemDto(MediaItemDto item, string userId) =>
        EmbyItemDto(item, _db.GetUserItemData(userId, item.Id));

    private async Task WriteEmbyPublicInfoAsync(NetworkStream stream, string method, CancellationToken ct)
    {
        var info = ServerInfo();
        var obj = new Dictionary<string, object?>
        {
            ["Id"] = info.ServerId,
            ["ServerName"] = info.ServerName,
            ["Version"] = info.Version,
            ["ProductName"] = "Standalone Media Server",
            ["ServerType"] = "standalone",
            ["Platform"] = info.Platform,
            ["LocalAddress"] = info.LanAddresses.FirstOrDefault() ?? BaseUrl,
            ["LocalAddresses"] = info.LanAddresses,
            ["RemoteAddresses"] = Array.Empty<string>()
        };
        await WriteJsonAsync(stream, method, 200, obj, ct, EmbyJson).ConfigureAwait(false);
    }

    private async Task HandleEmbyLoginAsync(NetworkStream stream, HttpRequest request, CancellationToken ct)
    {
        var body = ReadBody<EmbyLoginRequest>(request);
        var user = _db.FindUser(body.Username.Trim());
        var hash = user is null ? null : _db.GetPasswordHash(user.Username);
        if (user is null || hash is null || !ServerCrypto.VerifyPassword(body.Pw, hash))
        {
            await WriteErrorAsync(stream, request.Method, 401, "INVALID_CREDENTIALS",
                "Invalid username or password.", ct).ConfigureAwait(false);
            return;
        }
        var obj = new Dictionary<string, object?>
        {
            ["User"] = EmbyUserDto(user),
            ["AccessToken"] = IssueToken(user.Id),
            ["ServerId"] = _config.ServerId,
            ["SessionInfo"] = new Dictionary<string, object?> { ["Id"] = ServerCrypto.NewId() }
        };
        await WriteJsonAsync(stream, request.Method, 200, obj, ct, EmbyJson).ConfigureAwait(false);
    }

    private async Task WriteEmbyItemsAsync(NetworkStream stream, string method,
        IEnumerable<(MediaItemDto Item, UserItemDataDto Data)> items, int total, CancellationToken ct)
    {
        var dtos = items.Select(x => EmbyItemDto(x.Item, x.Data)).ToList();
        await WriteJsonAsync(stream, method, 200,
            new Dictionary<string, object?> { ["Items"] = dtos, ["TotalRecordCount"] = total }, ct, EmbyJson)
            .ConfigureAwait(false);
    }

    private async Task HandleEmbyCompatAsync(NetworkStream stream, HttpRequest request, UserDto user, CancellationToken ct)
    {
        var method = request.Method;
        var path = request.Path.TrimEnd('/');
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (path == "/System/Info" && method == "GET")
        {
            await WriteEmbyPublicInfoAsync(stream, method, ct).ConfigureAwait(false);
            return;
        }
        if (path == "/System/Users" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = new[] { EmbyUserDto(user) } }, ct, EmbyJson)
                .ConfigureAwait(false);
            return;
        }
        if (path == "/Library/Refresh" && method == "POST")
        {
            foreach (var library in _db.GetLibraries())
            {
                try { _scanner.StartScan(library.Id); } catch { /* one active scan is enough */ }
            }
            await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (path == "/Sessions/Logout" && method == "POST")
        {
            await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (method == "POST" && path.StartsWith("/Sessions/Playing", StringComparison.Ordinal))
        {
            HandlePlaybackReport(path, request, user);
            await WriteStatusAsync(stream, 204, ct).ConfigureAwait(false);
            return;
        }
        if (path == "/Items/Filters" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200, new Dictionary<string, object?>
            {
                ["Genres"] = Array.Empty<string>(), ["OfficialRatings"] = Array.Empty<string>(),
                ["Tags"] = Array.Empty<string>(), ["Years"] = Array.Empty<int>()
            }, ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (path == "/Genres" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = Array.Empty<object>(), ["TotalRecordCount"] = 0 },
                ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (path == "/Shows/NextUp" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = Array.Empty<object>(), ["TotalRecordCount"] = 0 },
                ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && parts[0] == "Shows" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = Array.Empty<object>(), ["TotalRecordCount"] = 0 },
                ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "Shows" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = Array.Empty<object>(), ["TotalRecordCount"] = 0 },
                ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 2 && parts[0] == "Users" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200, EmbyUserDto(user), ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "Users" && parts[2] == "Views" && method == "GET")
        {
            var items = _db.GetLibraries().Select(l => new Dictionary<string, object?>
            {
                ["Id"] = l.Id,
                ["Name"] = l.Name,
                ["Type"] = "CollectionFolder",
                ["CollectionType"] = EmbyCollectionType(l.Type),
                ["IsFolder"] = true
            }).ToList();
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = items, ["TotalRecordCount"] = items.Count }, ct, EmbyJson)
                .ConfigureAwait(false);
            return;
        }
        if (parts.Length == 4 && parts[0] == "Users" && parts[2] == "Items" && method == "GET" &&
            parts[3] is not ("Resume" or "Latest"))
        {
            // /Users/{userId}/Items/{itemId}
            var item = _db.GetMediaItem(parts[3]) ?? throw new ServerException(404, "NOT_FOUND", "Item not found.");
            await WriteJsonAsync(stream, method, 200, EmbyItemDto(item, user.Id), ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 4 && parts[0] == "Users" && parts[2] == "Items" && parts[3] == "Resume" && method == "GET")
        {
            var mediaType = request.QueryValue("MediaTypes").ToLowerInvariant();
            mediaType = mediaType.Contains("video") ? "video" : mediaType.Contains("audio") ? "audio" : string.Empty;
            int.TryParse(request.QueryValue("Limit"), out var limit);
            var resume = _db.GetResumeItems(user.Id, mediaType.Length == 0 ? null : mediaType, limit > 0 ? limit : 24);
            await WriteEmbyItemsAsync(stream, method, resume, resume.Count, ct).ConfigureAwait(false);
            return;
        }
        if (parts.Length == 4 && parts[0] == "Users" && parts[2] == "Items" && parts[3] == "Latest" && method == "GET")
        {
            var parentId = request.QueryValue("ParentId");
            int.TryParse(request.QueryValue("Limit"), out var limit);
            var latest = _db.GetLatestMediaItems(string.IsNullOrWhiteSpace(parentId) ? null : parentId, limit > 0 ? limit : 16);
            var dataMap = _db.GetUserItemDataMap(user.Id);
            var rows = latest.Select(i => (Item: i, Data: dataMap.TryGetValue(i.Id, out var d) ? d : new UserItemDataDto { ItemId = i.Id })).ToList();
            var dtos = rows.Select(r => EmbyItemDto(r.Item, r.Data)).ToList();
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = dtos, ["TotalRecordCount"] = dtos.Count }, ct, EmbyJson)
                .ConfigureAwait(false);
            return;
        }
        if (parts.Length == 3 && parts[0] == "Users" && parts[2] == "Items" && method == "GET")
        {
            var libraryId = request.QueryValue("ParentId");
            if (string.IsNullOrWhiteSpace(libraryId)) libraryId = request.QueryValue("libraryId");
            var items = _db.GetMediaItems(
                string.IsNullOrWhiteSpace(libraryId) ? null : libraryId,
                null, null,
                string.IsNullOrWhiteSpace(request.QueryValue("SearchTerm")) ? null : request.QueryValue("SearchTerm"),
                5000, 0);
            var dataMap = _db.GetUserItemDataMap(user.Id);
            var rows = items.Select(i => (Item: i, Data: dataMap.TryGetValue(i.Id, out var d) ? d : new UserItemDataDto { ItemId = i.Id })).ToList();
            var onlyFavorites = request.QueryValue("Filters").Contains("IsFavorite", StringComparison.OrdinalIgnoreCase) ||
                                request.QueryValue("IsFavorite").Equals("true", StringComparison.OrdinalIgnoreCase);
            if (onlyFavorites) rows = rows.Where(r => r.Data.Favorite).ToList();
            var dtos = rows.Select(r => EmbyItemDto(r.Item, r.Item2)).ToList();
            var includeTypes = request.QueryValue("IncludeItemTypes");
            if (!string.IsNullOrWhiteSpace(includeTypes))
            {
                var allowed = includeTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                dtos = dtos.Where(d => allowed.Any(t =>
                    string.Equals(d["Type"] as string, t, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            var sortBy = request.QueryValue("SortBy").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var descending = !request.QueryValue("SortOrder").Equals("Ascending", StringComparison.OrdinalIgnoreCase);
            if (sortBy.Any(s => s.Contains("DateCreated", StringComparison.OrdinalIgnoreCase)))
                dtos = (descending ? dtos.OrderByDescending(d => d["DateCreated"] as string) : dtos.OrderBy(d => d["DateCreated"] as string)).ToList();
            int.TryParse(request.QueryValue("StartIndex"), out var start);
            int.TryParse(request.QueryValue("Limit"), out var limit);
            var total = dtos.Count;
            if (limit > 0) dtos = dtos.Skip(Math.Max(0, start)).Take(limit).ToList();
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = dtos, ["TotalRecordCount"] = total }, ct, EmbyJson)
                .ConfigureAwait(false);
            return;
        }
        if (parts.Length == 4 && parts[0] == "Users" &&
            (parts[2] == "FavoriteItems" || parts[2] == "PlayedItems") && method is "POST" or "DELETE")
        {
            var itemId = parts[3];
            if (_db.GetMediaItem(itemId) is null) throw new ServerException(404, "NOT_FOUND", "Item not found.");
            var value = method == "POST";
            var data = parts[2] == "FavoriteItems"
                ? _db.UpsertUserItemData(user.Id, itemId, favorite: value)
                : _db.UpsertUserItemData(user.Id, itemId, played: value);
            await WriteJsonAsync(stream, method, 200, EmbyUserDataDict(data), ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 3 && parts[0] == "Items" && parts[1] == "Filters" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200, new Dictionary<string, object?>
            {
                ["Genres"] = Array.Empty<string>(), ["OfficialRatings"] = Array.Empty<string>(),
                ["Tags"] = Array.Empty<string>(), ["Years"] = Array.Empty<int>()
            }, ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 3 && parts[0] == "Items" && parts[2] == "Similar" && method == "GET")
        {
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?> { ["Items"] = Array.Empty<object>(), ["TotalRecordCount"] = 0 },
                ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 3 && parts[0] == "Items" && parts[2] == "PlaybackInfo" && method == "POST")
        {
            var item = _db.GetMediaItem(parts[1]) ?? throw new ServerException(404, "NOT_FOUND", "Item not found.");
            await WriteJsonAsync(stream, method, 200,
                new Dictionary<string, object?>
                {
                    ["PlaySessionId"] = ServerCrypto.NewId(),
                    ["MediaSources"] = EmbyItemDto(item, user.Id)["MediaSources"]
                }, ct, EmbyJson).ConfigureAwait(false);
            return;
        }
        if (parts.Length >= 4 && parts[0] == "Items" && parts[2] == "Images" && method == "GET")
        {
            await ServeArtworkAsync(stream, method, parts[1], "landscape", ct).ConfigureAwait(false);
            return;
        }
        if (method is "GET" or "HEAD" &&
            ((parts.Length >= 3 && parts[0] == "Videos" && parts[2].StartsWith("stream", StringComparison.OrdinalIgnoreCase)) ||
             (parts.Length >= 3 && parts[0] == "Audio" && parts[2].Equals("universal", StringComparison.OrdinalIgnoreCase)) ||
             (parts.Length >= 3 && parts[0] == "Items" && (parts[2] == "Download" || parts[2] == "File"))) &&
            parts.Length >= 2)
        {
            var item = _db.GetMediaItem(parts[1]) ?? throw new ServerException(404, "NOT_FOUND", "Item not found.");
            await StreamMediaAsync(stream, request, item, ct).ConfigureAwait(false);
            return;
        }
        throw new ServerException(404, "NOT_FOUND", "Emby-compatible endpoint not found.");
    }

    private void HandlePlaybackReport(string path, HttpRequest request, UserDto user)
    {
        if (request.Body.Length == 0) return;
        try
        {
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(request.Body));
            var root = doc.RootElement;
            var itemId = root.TryGetProperty("ItemId", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(itemId)) return;
            var item = _db.GetMediaItem(itemId);
            if (item is null) return;
            double position = 0;
            if (root.TryGetProperty("PositionTicks", out var ticksEl) && ticksEl.ValueKind is JsonValueKind.Number &&
                ticksEl.TryGetInt64(out var ticks))
                position = ticks / 10_000_000.0;
            if (path.EndsWith("/Stopped", StringComparison.Ordinal))
            {
                var duration = item.DurationSeconds ?? 0;
                var completed = duration > 0 && position >= duration * 0.9;
                if (completed) _db.UpsertUserItemData(user.Id, itemId, played: true);
                else _db.UpsertUserItemData(user.Id, itemId, positionSeconds: position);
            }
            else
            {
                _db.UpsertUserItemData(user.Id, itemId, positionSeconds: position, played: false);
            }
        }
        catch { /* malformed playback report must never break the response */ }
    }

    // ---------------------------------------------------------- HTTP primitives

    private static async Task WriteHeadersAsync(NetworkStream stream, int status,
        Dictionary<string, string> extra, CancellationToken ct)
    {
        var reason = status switch { 200 => "OK", 201 => "Created", 202 => "Accepted", 204 => "No Content",
            206 => "Partial Content", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden",
            404 => "Not Found", 409 => "Conflict", 410 => "Gone", 413 => "Payload Too Large",
            416 => "Range Not Satisfiable", _ => "Internal Server Error" };
        var sb = new StringBuilder($"HTTP/1.1 {status} {reason}\r\n");
        foreach (var kv in extra) sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
    }

    private static async Task WriteBytesAsync(NetworkStream stream, string method, int status,
        string contentType, byte[] body, string? contentRange, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = contentType,
            ["Content-Length"] = body.Length.ToString(CultureInfo.InvariantCulture),
            ["X-Content-Type-Options"] = "nosniff"
        };
        if (contentRange is not null) headers["Content-Range"] = contentRange;
        await WriteHeadersAsync(stream, status, headers, ct).ConfigureAwait(false);
        if (method != "HEAD" && body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(NetworkStream stream, string method, int status,
        string contentType, string text, CancellationToken ct) =>
        await WriteBytesAsync(stream, method, status, contentType, Encoding.UTF8.GetBytes(text), null, ct)
            .ConfigureAwait(false);

    private static async Task WriteJsonAsync(NetworkStream stream, string method, int status,
        object payload, CancellationToken ct, JsonSerializerOptions? options = null) =>
        await WriteTextAsync(stream, method, status, "application/json; charset=utf-8",
            JsonSerializer.Serialize(payload, options ?? ServerJson.Options), ct).ConfigureAwait(false);

    private static async Task WriteErrorAsync(NetworkStream stream, string method, int status,
        string code, string message, CancellationToken ct) =>
        await WriteJsonAsync(stream, method, status, new ErrorDto { Code = code, Message = message }, ct)
            .ConfigureAwait(false);

    private static async Task WriteStatusAsync(NetworkStream stream, int status, CancellationToken ct) =>
        await WriteHeadersAsync(stream, status, new Dictionary<string, string>(), ct).ConfigureAwait(false);

    public void Dispose() => Stop();
}
