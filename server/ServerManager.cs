using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using EmbyLauncher.Server.Core;
using EmbyLauncher.Server.Host;
using EmbyLauncher.Server.Models;
using EmbyLauncher.Server.Services;
using EmbyLauncher.Server.Storage;

namespace EmbyLauncher.Server;

/// <summary>
/// Owns the Windows standalone server lifecycle (load config/DB, start/stop
/// host, initialize a new server through the exact same HTTP API used by remote
/// clients). Server data stays under &lt;data root&gt;/server/.
/// </summary>
public sealed class ServerManager : IDisposable
{
    private readonly string _serverRoot;
    private readonly Action<string>? _log;
    private readonly string _configPath;
    private readonly string _databasePath;
    private readonly string _artworkDirectory;

    private ServerConfig _config;
    private ServerDatabase _db;
    private MediaProbeService _probe;
    private LibraryScanner _scanner;
    private ArtworkGenerator _artwork;
    private StandaloneServerHost? _host;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public string BaseUrl => _host?.BaseUrl ?? $"http://127.0.0.1:{_config.Port}";
    public bool IsRunning => _host?.IsRunning == true;
    public ServerConfig Config => _config;
    public ServerInfoDto Info => _host is null ? _config.ToDto() : BuildInfo();
    /// <summary>In-memory-only admin bearer token for the integrated control panel.</summary>
    public string LocalAdminToken { get; private set; } = string.Empty;

    public ServerManager(string serverRoot, Action<string>? log = null)
    {
        _serverRoot = Path.GetFullPath(serverRoot);
        _log = log;
        _configPath = Path.Combine(_serverRoot, "server.json");
        _databasePath = Path.Combine(_serverRoot, "server.db");
        _artworkDirectory = Path.Combine(_serverRoot, "artwork");
        Directory.CreateDirectory(_serverRoot);
        Directory.CreateDirectory(_artworkDirectory);
        _config = ServerConfigStore.Load(_configPath);
        _db = new ServerDatabase(_databasePath);
        _probe = new MediaProbeService();
        _scanner = new LibraryScanner(_db, _probe);
        _artwork = new ArtworkGenerator(_db, _probe, _artworkDirectory);
    }

    public void Start()
    {
        if (_host is not null) return;
        var host = new StandaloneServerHost(_config, _db, _scanner, _artwork, _artworkDirectory, _log);
        host.Start();
        _host = host;
        if (_config.Initialized)
        {
            ServerConfigStore.Save(_configPath, _config);
            EnsureLocalAdminToken();
        }
    }

    public void Stop()
    {
        _host?.Stop();
        _host = null;
        LocalAdminToken = string.Empty;
    }

    /// <summary>
    /// Issues (or reuses) a local admin token for the integrated management UI.
    /// Never persisted in plaintext; only its SHA-256 hash is stored in the DB.
    /// </summary>
    public string EnsureLocalAdminToken()
    {
        if (!string.IsNullOrWhiteSpace(LocalAdminToken) &&
            _db.ValidateToken(ServerCrypto.Sha256Base64Url(LocalAdminToken)) is not null)
            return LocalAdminToken;
        var token = ServerCrypto.NewToken();
        _db.IssueLocalAdminToken(ServerCrypto.Sha256Base64Url(token), DateTime.UtcNow.AddDays(1));
        LocalAdminToken = token;
        return token;
    }

    /// <summary>
    /// Initializes the server via POST /api/v1/setup/initialize, then persists
    /// identity/config and starts listening. Idempotent: refuses to recreate an
    /// existing server database.
    /// </summary>
    public async Task<AuthResponseDto> CreateServerAsync(string serverName, string username, string password)
    {
        if (_db.CountUsers() > 0 || _config.Initialized)
            throw new ServerException(409, "SERVER_ALREADY_INITIALIZED",
                "A server already exists in this data directory.");
        Start();
        var payload = new InitializeRequest
        {
            ServerName = serverName,
            Username = username,
            Password = password,
            ConfirmPassword = password
        };
        var auth = await PostAsync<AuthResponseDto>("/api/v1/setup/initialize", payload).ConfigureAwait(false);
        LocalAdminToken = auth.Token;
        return auth;
    }

    public Task<T> GetAsync<T>(string path, string? token = null, CancellationToken ct = default) =>
        SendAsync<T>(HttpMethod.Get, path, null, token, ct);

    public Task<T> PostAsync<T>(string path, object? body, string? token = null, CancellationToken ct = default) =>
        SendAsync<T>(HttpMethod.Post, path, body, token, ct);

    public async Task<T> SendAsync<T>(HttpMethod method, string path, object? body,
        string? token = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = new StringContent(ServerJson.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            ErrorDto? err = null;
            try { err = ServerJson.Deserialize<ErrorDto>(text); } catch { /* ignore */ }
            throw new ServerException((int)response.StatusCode, err?.Code ?? "HTTP_ERROR",
                err?.Message ?? $"HTTP {(int)response.StatusCode}");
        }
        if (string.IsNullOrWhiteSpace(text)) return default!;
        return ServerJson.Deserialize<T>(text) ?? default!;
    }

    private ServerInfoDto BuildInfo()
    {
        var info = _config.ToDto();
        info.LanAddresses = NetworkGuard.GetLanAddresses(_host!.Port);
        return info;
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
        _db.Dispose();
    }
}
