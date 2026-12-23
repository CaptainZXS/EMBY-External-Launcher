using System.Net;
using System.Reflection;
using Emby.ApiClient.Api;
using Emby.ApiClient.Client;
using Emby.ApiClient.Client.Authentication;
using EmbyLauncher.Core.Models;
using RestSharp;
using RestSharp.Authenticators;

namespace EmbyLauncher.Core.Services;

public sealed class UnauthorizedException : Exception
{
    public UnauthorizedException(string message) : base(message) { }
}

/// <summary>API keys and user access tokens are deliberately kept distinct.</summary>
public enum EmbyCredentialKind
{
    None,
    ApiKey,
    UserAccessToken
}

public sealed class ConnectionTestResult
{
    public bool Success { get; set; }
    public string Url { get; set; } = string.Empty;
    public PublicSystemInfo? Info { get; set; }
    public string? Error { get; set; }
    public long DurationMs { get; set; }
    /// <summary>True only when the endpoint answered as an Emby Server (System/Info/Public with an identity).</summary>
    public bool IsEmby { get; set; }
    public AuthIssue Issue { get; set; }
}

public sealed class AuthResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public AuthIssue Issue { get; set; }
    public UserDto? User { get; set; }
    public SystemInfo? SystemInfo { get; set; }
    public string? Token { get; set; }
    public string? UserId { get; set; }
    public string? SessionId { get; set; }
    public string? ServerId { get; set; }

    /// <summary>Users the server exposes when the credential is server-level.</summary>
    public IReadOnlyList<UserDto> AvailableUsers { get; set; } = Array.Empty<UserDto>();

    /// <summary>True when the credential works but the server needs an explicit user choice.</summary>
    public bool RequiresUserSelection { get; set; }

    /// <summary>The credential was accepted but the server exposes no user identity (server-level key).</summary>
    public bool ServerOnly => Success && string.IsNullOrWhiteSpace(UserId);
}

/// <summary>
/// Per-server adapter around the official <see cref="Emby.ApiClient.Client.ApiClient"/>.
/// It owns exactly one official client instance (never a global one), delegates
/// every REST operation to the generated Emby service APIs and adds only the
/// pieces the official C# client does not provide: binary artwork/external
/// player URLs and WebSocket support. No HTTP request is hand-written here.
/// </summary>
public sealed class EmbyApiClient : IDisposable
{
    public const string ClientName = "Emby External Launcher";
    public const string ClientVersion = "1.0.0.0";

    private static readonly string DeviceName = Environment.MachineName;

    private readonly AppLogger _logger;
    private readonly string _baseUrl;
    private readonly string _deviceId;
    private readonly TimeSpan _timeout;

    private Emby.ApiClient.Client.ApiClient _client;
    private SystemServiceApi _systemApi = null!;
    private UserServiceApi _userApi = null!;
    private UserViewsServiceApi _userViewsApi = null!;
    private ItemsServiceApi _itemsApi = null!;
    private UserLibraryServiceApi _userLibraryApi = null!;
    private PlaystateServiceApi _playstateApi = null!;
    private SessionsServiceApi _sessionsApi = null!;
    private ImageServiceApi _imageApi = null!;
    private MediaInfoServiceApi _mediaInfoApi = null!;
    private ContentServiceApi _contentApi = null!;
    private TvShowsServiceApi _tvShowsApi = null!;
    private ConnectServiceApi _connectApi = null!;

    private string? _token;
    private string? _userId;
    private string? _sessionId;

    // Public server probe cache: one System/Info/Public request per client
    // instance within a short window, so preflight checks in the connection
    // manager and the auth methods do not duplicate traffic.
    private ConnectionTestResult? _lastProbe;
    private DateTime _lastProbeUtc = DateTime.MinValue;

    public event EventHandler<string>? Unauthorized;

    public string BaseUrl => _baseUrl;

    /// <summary>URL-escaped session token for server-provided relative stream URLs.</summary>
    public string TokenForUrl => Uri.EscapeDataString(_token ?? string.Empty);
    public string? Token => _token;
    public string? UserId => _userId;
    public string? SessionId => _sessionId;
    public bool IsAuthenticated => !string.IsNullOrWhiteSpace(_token);
    public EmbyCredentialKind CredentialKind { get; private set; } = EmbyCredentialKind.None;

    /// <summary>
    /// The official generated client owned by this instance. Used by
    /// <see cref="ServerAdministrationService"/> to instantiate the official
    /// service APIs; never used for hand-written HTTP.
    /// </summary>
    internal Emby.ApiClient.Client.ApiClient OfficialClient => _client;

    public EmbyApiClient(string baseUrl, string deviceId, AppLogger logger, int timeoutSeconds = 20)
    {
        _baseUrl = NormalizeUrl(baseUrl);
        _deviceId = Sanitize(deviceId);
        _logger = logger;
        _timeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds));

        // Public endpoints (connection test) need no credentials.
        _client = CreateClient(new AnonymousAuthenticator());
        BuildServices();
    }

    // ------------------------------------------------------------ identity

    public static string NormalizeUrl(string url) => ServerAddress.Normalize(url);

    /// <summary>Validate user-supplied server URL before any credential is sent.</summary>
    public static bool TryValidateUrl(string input, out string normalized, out string error) =>
        ServerAddress.TryValidate(input, out normalized, out error);

    private static string Sanitize(string value) =>
        value.Replace("\"", string.Empty).Replace(",", " ").Replace("\r", " ").Replace("\n", " ");

    private EmbyAuthInfo AuthInfo(string? userIdHint) =>
        new(userIdHint ?? "anonymous", ClientName, DeviceName, _deviceId, ClientVersion);

    private Emby.ApiClient.Client.ApiClient CreateClient(IEmbyAuthenticator authenticator)
    {
        var options = new RestClientOptions(_baseUrl) { Timeout = _timeout };
        return new Emby.ApiClient.Client.ApiClient(options, authenticator);
    }

    private void ReplaceClient(IEmbyAuthenticator authenticator)
    {
        var old = _client;
        _client = CreateClient(authenticator);
        BuildServices();
        try { old.RestClient.Dispose(); } catch { /* already gone */ }
    }

    private void BuildServices()
    {
        _systemApi = new SystemServiceApi(_client);
        _userApi = new UserServiceApi(_client);
        _userViewsApi = new UserViewsServiceApi(_client);
        _itemsApi = new ItemsServiceApi(_client);
        _userLibraryApi = new UserLibraryServiceApi(_client);
        _playstateApi = new PlaystateServiceApi(_client);
        _sessionsApi = new SessionsServiceApi(_client);
        _imageApi = new ImageServiceApi(_client);
        _mediaInfoApi = new MediaInfoServiceApi(_client);
        _contentApi = new ContentServiceApi(_client);
        _tvShowsApi = new TvShowsServiceApi(_client);
        _connectApi = new ConnectServiceApi(_client);
    }

    // -------------------------------------------------------- connection/auth

    /// <summary>True only for a genuine Emby public system info payload.</summary>
    public static bool IsEmbyPublicInfo(PublicSystemInfo? info) =>
        info is not null &&
        !string.IsNullOrWhiteSpace(info.Id) &&
        !string.IsNullOrWhiteSpace(info.ServerName);

    /// <summary>
    /// Probes GET System/Info/Public and verifies the endpoint really is an
    /// Emby Server. Sends no credential. This is the preflight used before
    /// any login credential is transmitted.
    /// </summary>
    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        if (_lastProbe is not null && DateTime.UtcNow - _lastProbeUtc < TimeSpan.FromSeconds(30))
            return _lastProbe;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new ConnectionTestResult { Url = _baseUrl };
        try
        {
            ct.ThrowIfCancellationRequested();
            _logger.Debug("Connection", $"HTTP probe: GET {_baseUrl}/System/Info/Public");
            var probeTask = _systemApi.GetSystemInfoPublic();
            var response = await WaitWithCancellationAsync(probeTask, ct).ConfigureAwait(false);
            if (response.IsSuccessful)
            {
                if (IsEmbyPublicInfo(response.Data))
                {
                    result.Info = response.Data;
                    result.IsEmby = true;
                    result.Success = true;
                    result.Issue = AuthIssue.None;
                    _logger.Info("Connection", $"Test OK: {response.Data!.ServerName} {response.Data.Version} at {_baseUrl} (serverId={response.Data.Id})");
                }
                else
                {
                    result.Issue = AuthIssue.NotEmbyServer;
                    result.Error = "The address responded, but it does not identify as an Emby Server. Check the address, port, base path and that the device is running Emby.";
                    _logger.Warning("Connection", $"Test failed for {_baseUrl}: response is not Emby public system info.");
                }
            }
            else
            {
                var status = (int)response.StatusCode;
                if (status == 0)
                {
                    if (response.ErrorException is not null)
                    {
                        result.Issue = Classify(response.ErrorException);
                        result.Error = FriendlyError(response.ErrorException);
                    }
                    else
                    {
                        result.Issue = AuthIssue.ServerUnreachable;
                        result.Error = "Cannot reach the server. Check the address, port and firewall.";
                    }
                }
                else if (status == 404)
                {
                    result.Issue = AuthIssue.NotEmbyServer;
                    result.Error = "The address responded with HTTP 404, but no Emby Server API was found there. Check the address, port and base path.";
                }
                else if (status is 401 or 403)
                {
                    result.Issue = status == 403 ? AuthIssue.Forbidden : AuthIssue.WrongAddress;
                    result.Error = $"The server answered the Emby public info request with HTTP {status}. Check the address and base path.";
                }
                else if (status >= 500)
                {
                    result.Issue = AuthIssue.HttpError;
                    result.Error = $"The server returned HTTP {status}. The server may be starting or unhealthy.";
                }
                else
                {
                    result.Issue = AuthIssue.NotEmbyServer;
                    result.Error = $"The address responded with HTTP {status}, but it does not identify as an Emby Server.";
                }
                _logger.Warning("Connection", $"Test failed ({result.Issue}) for {_baseUrl}: {result.Error}");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Issue = Classify(ex);
            result.Error = FriendlyError(ex);
            if (result.Issue == AuthIssue.NetworkError)
            {
                // A malformed 200 response from an unrelated HTTP server is a
                // deserialization failure, not an Emby server.
                result.Issue = AuthIssue.NotEmbyServer;
                result.Error = "The address responded, but it does not identify as an Emby Server.";
            }
            _logger.Warning("Connection", $"Test failed for {_baseUrl} ({ex.GetType().Name}): {result.Error}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }

        if (result.Success)
        {
            _lastProbe = result;
            _lastProbeUtc = DateTime.UtcNow;
        }
        return result;
    }

    private async Task<AuthResult?> PreflightAsync(CancellationToken ct)
    {
        var probe = await TestConnectionAsync(ct).ConfigureAwait(false);
        if (probe.Success) return null;
        return new AuthResult
        {
            Success = false,
            Issue = probe.Issue == AuthIssue.None ? AuthIssue.NotEmbyServer : probe.Issue,
            Error = probe.Error ?? "The server could not be identified as an Emby Server."
        };
    }

    public async Task<AuthResult> AuthenticatePasswordAsync(string username, string password,
        string? userIdHint = null, CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            // Login is anonymous by definition. The official generated endpoint
            // returns both the access token and the authenticated user, so the
            // user identity never has to be guessed from the user list.
            ReplaceClient(new AnonymousAuthenticator());

            // Never transmit a password to an endpoint that has not first
            // identified itself as an Emby Server. The preflight uses the
            // anonymous client (no credentials in the request).
            var preflight = await PreflightAsync(ct).ConfigureAwait(false);
            if (preflight is not null)
            {
                _logger.Warning("Auth", $"Login not attempted: {preflight.Error}");
                return preflight;
            }
            var probeInfo = _lastProbe?.Info;
            _logger.Info("Auth", $"Password login: POST {_baseUrl}/Users/AuthenticateByName as '{username}'");

            var login = await ExecuteAsync(
                () => _userApi.PostUsersAuthenticatebyname(
                    new AuthenticateUserByName { Username = username, Pw = password },
                    AuthInfo(null).ToString()),
                ct, authenticated: false).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(login?.AccessToken))
            {
                result.Error = "Server did not return an access token.";
                result.Issue = AuthIssue.InvalidResponse;
                return result;
            }

            var user = login.User;
            _token = login.AccessToken;
            _userId = user?.Id;
            ReplaceClient(new EmbyKnownTokenAuthenticator(AuthInfo(_userId), _token));
            CredentialKind = EmbyCredentialKind.UserAccessToken;

            // The login response already returns the authenticated user and
            // server identity, and the preflight returned the public server
            // info. Avoid a third sequential network round-trip that only
            // delayed Android remote sign-in and created another timeout point.
            if (user is null)
                user = await ResolveUserAsync(username, userIdHint, null, ct).ConfigureAwait(false);

            var resolvedServerId = !string.IsNullOrWhiteSpace(login.ServerId)
                ? login.ServerId
                : probeInfo?.Id ?? user?.ServerId;
            result.SystemInfo = new SystemInfo
            {
                Id = resolvedServerId ?? probeInfo?.Id ?? string.Empty,
                ServerName = probeInfo?.ServerName ?? string.Empty,
                Version = probeInfo?.Version ?? string.Empty
            };
            result.User = user;
            result.UserId = user?.Id ?? _userId;
            result.Token = _token;
            result.ServerId = resolvedServerId;
            result.Success = true;
            _logger.Info("Auth", $"User '{username}' authenticated.");
        }
        catch (Exception ex)
        {
            result.Issue = Classify(ex);
            result.Error = FriendlyError(ex);
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"Login failed ({ex.GetType().Name}): {result.Error}");
        }
        return result;
    }

    public async Task<AuthResult> AuthenticateApiKeyAsync(string apiKey, string? userIdHint = null,
        CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            ReplaceClient(new AnonymousAuthenticator());
            var preflight = await PreflightAsync(ct).ConfigureAwait(false);
            if (preflight is not null) return preflight;
            ReplaceClient(new EmbyApiKeyAuthenticator(apiKey));
            _token = apiKey;

            result.SystemInfo = await GetSystemInfoAsync(ct).ConfigureAwait(false);
            if (result.SystemInfo is null)
            {
                result.Error = "The server returned an empty system information response.";
                result.Issue = AuthIssue.InvalidResponse;
                return result;
            }

            // An API key is server-level: it does not necessarily identify a
            // user. A failed user lookup must never invalidate a working key.
            var users = await TryGetUsersAsync(ct).ConfigureAwait(false);
            var user = await ResolveUserAsync(null, userIdHint, users, ct).ConfigureAwait(false);

            result.AvailableUsers = users;
            result.RequiresUserSelection = user is null && users.Count > 0;
            result.User = user;
            result.UserId = _userId;
            result.Token = _token;
            result.ServerId = result.SystemInfo?.Id ?? user?.ServerId;
            result.Success = true;
            CredentialKind = EmbyCredentialKind.ApiKey;
            _logger.Info("Auth", user is null
                ? result.RequiresUserSelection
                    ? "Authenticated with an API key; the server has multiple users, awaiting an explicit choice."
                    : "Authenticated with an API key (server-level access, no user identity)."
                : $"Authenticated with an API key as '{user.Name}'.");
        }
        catch (Exception ex)
        {
            result.Issue = Classify(ex);
            result.Error = FriendlyError(ex);
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"API key authentication failed: {result.Error}");
        }
        return result;
    }

    public async Task<AuthResult> AuthenticateTokenAsync(string accessToken, string? userId,
        CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            ReplaceClient(new AnonymousAuthenticator());
            var preflight = await PreflightAsync(ct).ConfigureAwait(false);
            if (preflight is not null) return preflight;
            ReplaceClient(new EmbyKnownTokenAuthenticator(AuthInfo(userId), accessToken));
            _token = accessToken;

            result.SystemInfo = await GetSystemInfoAsync(ct).ConfigureAwait(false);
            if (result.SystemInfo is null)
            {
                result.Error = "The server returned an empty system information response.";
                result.Issue = AuthIssue.InvalidResponse;
                return result;
            }

            UserDto? user = null;
            var users = await TryGetUsersAsync(ct).ConfigureAwait(false);
            try
            {
                user = await ResolveUserAsync(null, userId, users, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Debug("Auth", $"Token accepted, but no user context is available: {ex.Message}");
            }

            result.AvailableUsers = users;
            result.RequiresUserSelection = user is null && users.Count > 0;
            result.User = user;
            result.UserId = _userId;
            result.Token = _token;
            result.ServerId = result.SystemInfo?.Id ?? user?.ServerId;
            result.Success = true;
            CredentialKind = EmbyCredentialKind.UserAccessToken;
            _logger.Info("Auth", "Restored a previously stored access token.");
        }
        catch (Exception ex)
        {
            result.Issue = Classify(ex);
            result.Error = FriendlyError(ex);
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"Token restoration failed ({ex.GetType().Name}): {result.Error}");
        }
        return result;
    }

    /// <summary>
    /// Authenticates against a specific Emby Server using an Emby Connect
    /// account and an exchange key obtained from connect.emby.media.
    ///
    /// Verified reference flow (connectionmanager.js
    /// <c>addAuthenticationInfoFromConnect</c>): the server's
    /// <c>GET /Connect/Exchange</c> endpoint is called with the Connect user id
    /// and the server ExchangeToken in the Emby token header; the reply carries
    /// <c>LocalUserId</c> and a local <c>AccessToken</c> that is then used for
    /// all direct server traffic. Connect credentials are never accepted by
    /// ordinary server endpoints and are never reused for media requests.
    /// </summary>
    /// <summary>
    /// Development-only: binds a local demo session to a client created against
    /// a loopback demo server, without any credential exchange. Production
    /// authentication paths are not affected; callers must verify the base URL
    /// is loopback and must never persist the resulting profile.
    /// </summary>
    public void AttachDemoSession(string token, string userId)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("Demo session requires a local token and user id.");
        if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback)
            throw new InvalidOperationException("Demo sessions are only allowed against a loopback endpoint.");
        _token = token;
        _userId = userId;
        ReplaceClient(new EmbyKnownTokenAuthenticator(AuthInfo(userId), token));
    }

    public async Task<AuthResult> AuthenticateConnectExchangeAsync(string connectUserId, string exchangeToken,
        string? userIdHint = null, CancellationToken ct = default)
    {
        var result = new AuthResult();
        if (string.IsNullOrWhiteSpace(connectUserId) || string.IsNullOrWhiteSpace(exchangeToken))
        {
            result.Issue = AuthIssue.MissingCredential;
            result.Error = "The Emby Connect session has no exchange key for this server. Sign in again.";
            return result;
        }

        try
        {
            ReplaceClient(new AnonymousAuthenticator());
            var preflight = await PreflightAsync(ct).ConfigureAwait(false);
            if (preflight is not null) return preflight;

            ReplaceClient(new ExchangeTokenAuthenticator(exchangeToken, ClientName, DeviceName, _deviceId,
                ClientVersion));
            var exchange = await ExecuteAsync(() => _connectApi.GetConnectExchange(connectUserId), ct)
                .ConfigureAwait(false);

            if (exchange is null || string.IsNullOrWhiteSpace(exchange.AccessToken) ||
                string.IsNullOrWhiteSpace(exchange.LocalUserId))
            {
                result.Issue = AuthIssue.ServerNotLinked;
                result.Error = "This Emby Server did not accept the Emby Connect sign-in. The account may not be linked to this server, or the exchange key has expired.";
                _logger.Warning("Auth", "Connect exchange returned no local access token.");
                return result;
            }

            _token = exchange.AccessToken;
            _userId = exchange.LocalUserId;
            ReplaceClient(new EmbyKnownTokenAuthenticator(AuthInfo(_userId), _token));
            CredentialKind = EmbyCredentialKind.UserAccessToken;

            result.SystemInfo = await GetSystemInfoAsync(ct).ConfigureAwait(false);
            if (result.SystemInfo is null)
            {
                result.Error = "The server returned an empty system information response.";
                result.Issue = AuthIssue.InvalidResponse;
                return result;
            }

            UserDto? user = null;
            try
            {
                user = await ExecuteAsync(() => _userApi.GetUsersById(_userId!), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not UnauthorizedException and not OperationCanceledException)
            {
                _logger.Debug("Auth", $"Connect exchange user lookup failed: {ex.Message}");
            }
            user ??= await ResolveUserAsync(null, _userId, null, ct).ConfigureAwait(false);

            result.User = user;
            result.UserId = _userId;
            result.Token = _token;
            result.ServerId = result.SystemInfo.Id ?? user?.ServerId;
            result.Success = true;
            _logger.Info("Auth", $"Emby Connect exchange succeeded; signed in as '{user?.Name ?? _userId}'.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Issue = Classify(ex);
            result.Error = FriendlyError(ex);
            if (result.Issue == AuthIssue.InvalidCredential)
            {
                result.Issue = AuthIssue.ServerNotLinked;
                result.Error = "This Emby Server rejected the Emby Connect exchange key. Sign in to Emby Connect again or link the account to this server.";
            }
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"Emby Connect exchange failed: {result.Error}");
        }
        return result;
    }

    private async Task<UserDto?> ResolveUserAsync(string? username, string? userIdHint,
        IReadOnlyList<UserDto>? preloaded, CancellationToken ct)
    {
        // Rule: an explicit hint wins, then an exact username match, then the
        // only user on the server. The first of several users is NEVER assumed
        // to be the authenticated user; the UI has to ask.
        if (!string.IsNullOrWhiteSpace(userIdHint))
        {
            var known = preloaded?.FirstOrDefault(u => string.Equals(u.Id, userIdHint, StringComparison.OrdinalIgnoreCase));
            if (known is not null)
            {
                _userId = known.Id;
                return known;
            }

            try
            {
                var byId = await ExecuteAsync(() => _userApi.GetUsersById(userIdHint), ct).ConfigureAwait(false);
                if (byId is not null)
                {
                    _userId = byId.Id;
                    return byId;
                }
            }
            catch (Exception ex) when (ex is not UnauthorizedException and not OperationCanceledException)
            {
                _logger.Debug("Auth", $"User id hint could not be resolved: {ex.Message}");
            }
        }

        var users = preloaded ?? await TryGetUsersAsync(ct).ConfigureAwait(false);
        var user = !string.IsNullOrWhiteSpace(username)
            ? users.FirstOrDefault(u => string.Equals(u.Name, username, StringComparison.OrdinalIgnoreCase))
            : null;
        user ??= users.Count == 1 ? users[0] : null;
        _userId = user?.Id;
        return user;
    }

    /// <summary>
    /// Official user list (falls back to Users/Public when the credential may
    /// not query accounts). Never throws for permission problems.
    /// </summary>
    public async Task<IReadOnlyList<UserDto>> TryGetUsersAsync(CancellationToken ct = default)
    {
        try
        {
            var query = await ExecuteAsync(
                () => _userApi.GetUsersQuery(null, null, null, null, null, null), ct).ConfigureAwait(false);
            return query?.Items ?? new List<UserDto>();
        }
        catch (UnauthorizedException) { throw; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Debug("Auth", $"Users/Query unavailable, falling back to Users/Public: {ex.Message}");
            try
            {
                var publicUsers = await ExecuteAsync(() => _userApi.GetUsersPublic(), ct).ConfigureAwait(false);
                return publicUsers ?? new List<UserDto>();
            }
            catch (Exception inner) when (inner is not UnauthorizedException and not OperationCanceledException)
            {
                _logger.Debug("Auth", $"Users/Public unavailable too: {inner.Message}");
                return Array.Empty<UserDto>();
            }
        }
    }

    /// <summary>
    /// Attach a user identity to a server-level credential (API key / token).
    /// Only the user id is needed: it is a URL parameter, not a credential.
    /// </summary>
    public void SelectUser(UserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);
        _userId = user.Id;
        _logger.Info("Auth", $"User context set to '{user.Name}'.");
    }

    // ------------------------------------------------------------ verification

    /// <summary>
    /// Verifies an API key against the live server: the key must be accepted by
    /// an authenticated endpoint before it is reported as valid. User identity
    /// is best-effort because API keys are server-level credentials.
    /// </summary>
    public async Task<TokenValidationResult> VerifyApiKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return TokenValidationResult.Fail(AuthIssue.MissingCredential, "Enter an API key.");

        ReplaceClient(new EmbyApiKeyAuthenticator(apiKey.Trim()));
        _token = apiKey.Trim();
        _userId = null;
        CredentialKind = EmbyCredentialKind.ApiKey;
        return await ValidateCurrentCredentialAsync(allowUserLookup: true, ct).ConfigureAwait(false);
    }

    /// <summary>Verifies an access token (and optional user id hint) against the live server.</summary>
    public async Task<TokenValidationResult> VerifyAccessTokenAsync(string? accessToken, string? userId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
            return TokenValidationResult.Fail(AuthIssue.MissingCredential, "Enter an access token.");

        ReplaceClient(new EmbyKnownTokenAuthenticator(AuthInfo(userId), accessToken.Trim()));
        _token = accessToken.Trim();
        _userId = userId;
        CredentialKind = EmbyCredentialKind.UserAccessToken;
        return await ValidateCurrentCredentialAsync(allowUserLookup: true, ct).ConfigureAwait(false);
    }

    /// <summary>Re-checks the credential this client is already configured with.</summary>
    public async Task<TokenValidationResult> ValidateCurrentCredentialAsync(bool allowUserLookup = true,
        CancellationToken ct = default)
    {
        if (!IsAuthenticated)
            return TokenValidationResult.Fail(AuthIssue.MissingCredential, "No credential is configured.");

        try
        {
            var info = await GetSystemInfoAsync(ct).ConfigureAwait(false);
            if (info is null)
                return TokenValidationResult.Fail(AuthIssue.InvalidResponse,
                    "The server returned an empty system information response.");

            var result = TokenValidationResult.Ok(info, info.Id);
            try
            {
                var user = allowUserLookup
                    ? await ResolveUserAsync(null, _userId, null, ct).ConfigureAwait(false)
                    : null;
                if (user is not null)
                {
                    result.User = user;
                    result.UserId = _userId;
                    result.Message = $"Server verified. Signed in as {user.Name}.";
                }
                else
                {
                    result.Message = "Server verified. This credential is server-level and exposes no user identity.";
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Debug("Auth", $"Credential accepted, but user lookup failed: {ex.Message}");
                result.Message = "Server verified. No user identity is available for this credential.";
            }
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TokenValidationResult.Fail(Classify(ex), FriendlyError(ex));
        }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            await ExecuteAsync(() => _sessionsApi.PostSessionsLogout(), ct).ConfigureAwait(false);
            _logger.Info("Auth", "Logged out; server revoked the access token.");
        }
        catch (Exception ex)
        {
            _logger.Warning("Auth", $"Logout request failed: {ex.Message}");
        }
        finally
        {
            _token = null;
            _userId = null;
            _sessionId = null;
            CredentialKind = EmbyCredentialKind.None;
            ReplaceClient(new AnonymousAuthenticator());
        }
    }

    // ---------------------------------------------------------------- server

    public Task<SystemInfo?> GetSystemInfoAsync(CancellationToken ct = default) =>
        ExecuteAsync(() => _systemApi.GetSystemInfo(), ct);

    /// <summary>
    /// Connected sessions. The generated client in this snapshot does not
    /// expose /Sessions, so this goes through the same official RestClient.
    /// </summary>
    public async Task<List<SessionSessionInfo>> GetSessionsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var request = new RestRequest("/Sessions", Method.Get);
        var response = await WaitWithCancellationAsync(
            _client.RestClient.ExecuteAsync<List<SessionSessionInfo>>(request), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw RejectToken(true);
        if (!response.IsSuccessful)
            throw new HttpRequestException($"HTTP {(int?)response.StatusCode ?? 0} while listing sessions.",
                null, response.StatusCode);
        return response.Data ?? new List<SessionSessionInfo>();
    }

    /// <summary>Full account record (display name, permissions) for a user id.</summary>
    public Task<UserDto?> GetUserAsync(string userId, CancellationToken ct = default) =>
        ExecuteAsync(() => _userApi.GetUsersById(userId), ct);

    // ----------------------------------------------------------------- users

    public Task<QueryResultBaseItemDto?> GetUserViewsAsync(CancellationToken ct = default)
    {
        EnsureUser();
        // IncludeExternalContent is a required query parameter in the official
        // client; passing null used to throw before any request was sent, which
        // silently left every library list empty. External views (channels,
        // Live TV) are excluded so only real media libraries are returned.
        return ExecuteAsync(() => _userViewsApi.GetUsersByUseridViews(_userId!, includeExternalContent: false), ct);
    }

    // ----------------------------------------------------------------- items

    public Task<QueryResultBaseItemDto?> GetItemsAsync(ItemQuery query, CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(
            () => _itemsApi.GetUsersByUseridItems(
                artistType: null, maxOfficialRating: null, hasThemeSong: null, hasThemeVideo: null,
                hasSubtitles: null, hasSpecialFeature: null, hasTrailer: null, isSpecialSeason: null,
                adjacentTo: null, startItemId: null, minIndexNumber: null, minStartDate: null,
                maxStartDate: null, minEndDate: null, maxEndDate: null, minPlayers: null,
                maxPlayers: null, parentIndexNumber: null, hasParentalRating: null, isHD: null,
                isUnaired: null, minCommunityRating: null, minCriticRating: null,
                airedDuringSeason: null, minPremiereDate: null, minDateLastSaved: null,
                minDateLastSavedForUser: null, maxPremiereDate: null, hasOverview: null,
                hasImdbId: null, hasTmdbId: null, hasTvdbId: null, excludeItemIds: null,
                startIndex: query.StartIndex, limit: query.Limit,
                recursive: query.Recursive ? true : null, searchTerm: query.SearchTerm,
                sortOrder: query.SortOrder, parentId: query.ParentId, fields: query.Fields,
                excludeItemTypes: query.ExcludeItemTypes, includeItemTypes: query.IncludeItemTypes,
                anyProviderIdEquals: null, filters: query.Filters, isFavorite: query.IsFavorite,
                isMovie: null, isSeries: null, isFolder: null, isNews: null, isKids: null,
                isSports: null, isNew: null, isPremiere: null, isNewOrPremiere: null,
                isRepeat: null, projectToMedia: null, mediaTypes: query.MediaTypes, imageTypes: null,
                sortBy: query.SortBy, isPlayed: query.IsPlayed, genres: query.Genres,
                officialRatings: null, tags: null, excludeTags: null, years: query.Years,
                enableImages: true, enableUserData: true, imageTypeLimit: null,
                enableImageTypes: null, person: query.Person, personIds: null, personTypes: null,
                studios: query.Studios, studioIds: null, artists: null, artistIds: null,
                albums: null, ids: query.Ids, videoTypes: null, containers: null, audioCodecs: null,
                audioLayouts: null, videoCodecs: null, extendedVideoTypes: null,
                subtitleCodecs: null, path: null, userId: _userId, minOfficialRating: null,
                isLocked: null, isPlaceHolder: null, hasOfficialRating: null,
                groupItemsIntoCollections: null, is3D: null, seriesStatus: null,
                nameStartsWithOrGreater: null, artistStartsWithOrGreater: null,
                albumArtistStartsWithOrGreater: null, nameStartsWith: null, nameLessThan: null),
            ct);
    }

    public Task<QueryResultBaseItemDto?> GetResumeItemsAsync(int limit = 20, CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(
            () => _itemsApi.GetUsersByUseridItemsResume(
                artistType: null, maxOfficialRating: null, hasThemeSong: null, hasThemeVideo: null,
                hasSubtitles: null, hasSpecialFeature: null, hasTrailer: null, isSpecialSeason: null,
                adjacentTo: null, startItemId: null, minIndexNumber: null, minStartDate: null,
                maxStartDate: null, minEndDate: null, maxEndDate: null, minPlayers: null,
                maxPlayers: null, parentIndexNumber: null, hasParentalRating: null, isHD: null,
                isUnaired: null, minCommunityRating: null, minCriticRating: null,
                airedDuringSeason: null, minPremiereDate: null, minDateLastSaved: null,
                minDateLastSavedForUser: null, maxPremiereDate: null, hasOverview: null,
                hasImdbId: null, hasTmdbId: null, hasTvdbId: null, excludeItemIds: null,
                startIndex: null, limit: limit, recursive: true, searchTerm: null,
                sortOrder: "Descending", parentId: null,
                fields: "Path,MediaSources,RunTimeTicks,PrimaryImageAspectRatio",
                excludeItemTypes: null, includeItemTypes: null, anyProviderIdEquals: null,
                filters: "IsResumable", isFavorite: null, isMovie: null, isSeries: null,
                isFolder: null, isNews: null, isKids: null, isSports: null, isNew: null,
                isPremiere: null, isNewOrPremiere: null, isRepeat: null, projectToMedia: null,
                mediaTypes: null, imageTypes: null, sortBy: "DatePlayed", isPlayed: null,
                genres: null, officialRatings: null, tags: null, excludeTags: null, years: null,
                enableImages: true, enableUserData: true, imageTypeLimit: null,
                enableImageTypes: null, person: null, personIds: null, personTypes: null,
                studios: null, studioIds: null, artists: null, artistIds: null, albums: null,
                ids: null, videoTypes: null, containers: null, audioCodecs: null,
                audioLayouts: null, videoCodecs: null, extendedVideoTypes: null,
                subtitleCodecs: null, path: null, userId: _userId, minOfficialRating: null,
                isLocked: null, isPlaceHolder: null, hasOfficialRating: null,
                groupItemsIntoCollections: null, is3D: null, seriesStatus: null,
                nameStartsWithOrGreater: null, artistStartsWithOrGreater: null,
                albumArtistStartsWithOrGreater: null, nameStartsWith: null, nameLessThan: null),
            ct);
    }

    public Task<QueryResultBaseItemDto?> GetRecentItemsAsync(int limit = 20, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            Recursive = true,
            SortBy = "DateCreated",
            SortOrder = "Descending",
            Limit = limit,
            Filters = "IsNotFolder"
        }, ct);

    /// <summary>
    /// Recently added media through the documented endpoint
    /// <c>GET Users/{userId}/Items/Latest</c> (official
    /// <c>GetUsersByUseridItemsLatest</c>), same ordering as the Emby web UI.
    /// </summary>
    public async Task<QueryResultBaseItemDto?> GetLatestItemsAsync(int limit = 20, CancellationToken ct = default)
    {
        var items = await GetLatestItemsViaLatestAsync(limit, ct).ConfigureAwait(false);
        if (items is null) return null;
        return new QueryResultBaseItemDto { Items = items, TotalRecordCount = items.Count };
    }

    public Task<List<BaseItemDto>?> GetLatestItemsViaLatestAsync(int limit = 20, CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(
            () => _userLibraryApi.GetUsersByUseridItemsLatest(
                userId: _userId!, limit: limit, parentId: null, fields: ItemQuery.DefaultFields,
                includeItemTypes: null, mediaTypes: null, isFolder: null, isPlayed: null,
                groupItems: true, enableImages: true, imageTypeLimit: null, enableImageTypes: null,
                enableUserData: true), ct);
    }

    /// <summary>
    /// Server-provided home screen sections for the authenticated user
    /// (<c>GET Users/{userId}/HomeSections</c>, Emby Server 4.10.0.4+).
    /// </summary>
    public Task<List<ContentSection>?> GetHomeSectionsAsync(CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(() => _contentApi.GetUsersByUseridHomesections(_userId!), ct);
    }

    /// <summary>
    /// Items for one server-provided home section
    /// (<c>GET Users/{userId}/Sections/{sectionId}/Items</c>).
    /// </summary>
    public Task<QueryResultBaseItemDto?> GetHomeSectionItemsAsync(string sectionId, int limit = 12,
        CancellationToken ct = default)
    {
        EnsureUser();
        if (string.IsNullOrWhiteSpace(sectionId))
            return Task.FromResult<QueryResultBaseItemDto?>(null);
        return ExecuteAsync(
            () => _contentApi.GetUsersByUseridSectionsBySectionidItems(
                sectionId: sectionId, artistType: null, maxOfficialRating: null, hasThemeSong: null,
                hasThemeVideo: null, hasSubtitles: null, hasSpecialFeature: null, hasTrailer: null,
                isSpecialSeason: null, adjacentTo: null, startItemId: null, minIndexNumber: null,
                minStartDate: null, maxStartDate: null, minEndDate: null, maxEndDate: null,
                minPlayers: null, maxPlayers: null, parentIndexNumber: null, hasParentalRating: null,
                isHD: null, isUnaired: null, minCommunityRating: null, minCriticRating: null,
                airedDuringSeason: null, minPremiereDate: null, minDateLastSaved: null,
                minDateLastSavedForUser: null, maxPremiereDate: null, hasOverview: null,
                hasImdbId: null, hasTmdbId: null, hasTvdbId: null, excludeItemIds: null,
                startIndex: 0, limit: limit, recursive: null, searchTerm: null, sortOrder: null,
                parentId: null, fields: ItemQuery.DefaultFields, excludeItemTypes: null,
                includeItemTypes: null, anyProviderIdEquals: null, filters: null, isFavorite: null,
                isMovie: null, isSeries: null, isFolder: null, isNews: null, isKids: null,
                isSports: null, isNew: null, isPremiere: null, isNewOrPremiere: null, isRepeat: null,
                projectToMedia: null, mediaTypes: null, imageTypes: null, sortBy: null,
                isPlayed: null, genres: null, officialRatings: null, tags: null, excludeTags: null,
                years: null, enableImages: true, enableUserData: true, imageTypeLimit: null,
                enableImageTypes: null, person: null, personIds: null, personTypes: null,
                studios: null, studioIds: null, artists: null, artistIds: null, albums: null,
                ids: null, videoTypes: null, containers: null, audioCodecs: null, audioLayouts: null,
                videoCodecs: null, extendedVideoTypes: null, subtitleCodecs: null, path: null,
                userId: _userId!, minOfficialRating: null, isLocked: null, isPlaceHolder: null,
                hasOfficialRating: null, groupItemsIntoCollections: null, is3D: null,
                seriesStatus: null, nameStartsWithOrGreater: null, artistStartsWithOrGreater: null,
                albumArtistStartsWithOrGreater: null, nameStartsWith: null, nameLessThan: null), ct);
    }

    /// <summary>Next up episodes across the user's TV libraries (<c>GET Shows/NextUp</c>).</summary>
    public Task<QueryResultBaseItemDto?> GetNextUpAsync(int limit = 20, CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(
            () => _tvShowsApi.GetShowsNextup(
                userId: _userId!, startIndex: null, limit: limit, fields: ItemQuery.DefaultFields,
                seriesId: null, parentId: null, enableImages: true, imageTypeLimit: null,
                enableImageTypes: null, enableUserData: true), ct);
    }

    /// <summary>Favorites of the authenticated user (never a server-wide list).</summary>
    public Task<QueryResultBaseItemDto?> GetFavoritesAsync(int limit = 20, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            Recursive = true,
            IsFavorite = true,
            SortBy = "SortName",
            SortOrder = "Ascending",
            Limit = limit,
            MediaTypes = "Video,Audio"
        }, ct);

    public Task<QueryResultBaseItemDto?> GetSeasonsAsync(string seriesId, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            ParentId = seriesId,
            IncludeItemTypes = "Season",
            SortBy = "SortName",
            SortOrder = "Ascending",
            Limit = 100
        }, ct);

    public Task<QueryResultBaseItemDto?> GetEpisodesAsync(string seriesId, string? seasonId,
        CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            ParentId = seasonId ?? seriesId,
            IncludeItemTypes = "Episode",
            SortBy = "ParentIndexNumber,IndexNumber",
            SortOrder = "Ascending",
            Limit = 500
        }, ct);

    /// <summary>
    /// All episodes of one series in broadcast order (across seasons), used for
    /// previous/next episode navigation.
    /// </summary>
    public Task<QueryResultBaseItemDto?> GetSeriesEpisodesAsync(string seriesId, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            ParentId = seriesId,
            Recursive = true,
            IncludeItemTypes = "Episode",
            SortBy = "ParentIndexNumber,IndexNumber",
            SortOrder = "Ascending",
            Limit = 2000
        }, ct);

    /// <summary>Server-side search across the media types the UI can open.</summary>
    public Task<QueryResultBaseItemDto?> SearchAsync(string term, int limit = 60, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            SearchTerm = term,
            Recursive = true,
            Limit = limit,
            IncludeItemTypes = "Movie,Series,Episode,MusicAlbum,Audio,MusicVideo,Video,BoxSet,Trailer,Person",
            SortBy = "SortName",
            SortOrder = "Ascending"
        }, ct);

    public Task<BaseItemDto?> GetItemAsync(string itemId, CancellationToken ct = default)
    {
        EnsureUser();
        return ExecuteAsync(() => _userLibraryApi.GetUsersByUseridItemsById(_userId!, itemId), ct);
    }

    /// <summary>
    /// Loads one item with an explicit Fields list (including Chapters and
    /// MediaSources) using the documented user items query; falls back to the
    /// single-item endpoint when the query is unavailable.
    /// </summary>
    public async Task<BaseItemDto?> GetItemWithFieldsAsync(string itemId,
        string? fields = null, CancellationToken ct = default)
    {
        try
        {
            var result = await GetItemsAsync(new ItemQuery
            {
                Ids = itemId,
                Fields = fields ?? ItemQuery.DefaultFields,
                Limit = 1
            }, ct).ConfigureAwait(false);
            var item = result?.Items?.FirstOrDefault();
            if (item is not null) return item;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Debug("API", $"Fields query for item '{itemId}' failed; using item endpoint: {ex.Message}");
        }
        return await GetItemAsync(itemId, ct).ConfigureAwait(false);
    }

    public Task SetPlayedAsync(string itemId, bool played, CancellationToken ct = default)
    {
        EnsureUser();
        return played
            ? ExecuteAsync(() => _playstateApi.PostUsersByUseridPlayeditemsById(_userId!, null, itemId), ct)
            : ExecuteAsync(() => _playstateApi.DeleteUsersByUseridPlayeditemsById(_userId!, itemId), ct);
    }

    public Task SetFavoriteAsync(string itemId, bool favorite, CancellationToken ct = default)
    {
        EnsureUser();
        return favorite
            ? ExecuteAsync(() => _userLibraryApi.PostUsersByUseridFavoriteitemsById(_userId!, itemId), ct)
            : ExecuteAsync(() => _userLibraryApi.DeleteUsersByUseridFavoriteitemsById(_userId!, itemId), ct);
    }

    // --------------------------------------------------------------- artwork

    /// <summary>
    /// Binary artwork through the official ImageServiceApi. Returns null when
    /// the server does not return image bytes (the UI falls back to the URL).
    /// </summary>
    public async Task<byte[]?> GetImageBytesAsync(string itemId, string imageType, string? tag,
        int? maxWidth, int? maxHeight, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ImageType>(imageType, true, out var type)) type = ImageType.Primary;
        try
        {
            var response = await _imageApi.GetItemsByIdImagesByType(
                id: itemId, maxWidth: maxWidth, maxHeight: maxHeight, width: null, height: null,
                quality: null, tag: tag, cropWhitespace: null, enableImageEnhancers: null,
                format: "jpg", backgroundColor: null, foregroundLayer: null, autoOrient: null,
                keepAnimation: null, index: null, type: type).ConfigureAwait(false);
            if (response.IsSuccessful && response.RawBytes is { Length: > 0 })
                return response.RawBytes;
        }
        catch (Exception ex)
        {
            _logger.Debug("Images", $"Official image request failed for {itemId}/{imageType}: {ex.Message}");
        }

        // The generated method deserializes into object, which cannot represent
        // binary image data. Reuse the official RestClient and read raw bytes.
        try
        {
            var request = new RestRequest("/Items/{Id}/Images/{Type}", Method.Get);
            request.AddParameter("Id", itemId, ParameterType.UrlSegment);
            request.AddParameter("Type", imageType, ParameterType.UrlSegment);
            if (!string.IsNullOrWhiteSpace(tag)) request.AddQueryParameter("Tag", tag);
            if (maxWidth.HasValue) request.AddQueryParameter("MaxWidth", maxWidth.Value.ToString());
            if (maxHeight.HasValue) request.AddQueryParameter("MaxHeight", maxHeight.Value.ToString());

            var raw = await _client.RestClient.ExecuteAsync(request).ConfigureAwait(false);
            return raw.IsSuccessful && raw.RawBytes is { Length: > 0 } ? raw.RawBytes : null;
        }
        catch (Exception ex)
        {
            _logger.Debug("Images", $"Raw image request failed for {itemId}/{imageType}: {ex.Message}");
            return null;
        }
    }

    public string GetImageUrl(string itemId, string imageType = "Primary", string? tag = null,
        int? maxWidth = null, int? maxHeight = null)
    {
        var q = new Dictionary<string, string?> { ["api_key"] = _token };
        if (!string.IsNullOrWhiteSpace(tag)) q["Tag"] = tag;
        if (maxWidth.HasValue) q["MaxWidth"] = maxWidth.Value.ToString();
        if (maxHeight.HasValue) q["MaxHeight"] = maxHeight.Value.ToString();
        return BuildUrl($"Items/{Esc(itemId)}/Images/{imageType}?{ToQuery(q)}");
    }

    // -------------------------------------------------------- media URLs
    // Emby has no "give me a URL" API method: an external player needs a URL,
    // so these two helpers compose the documented endpoints. They are the only
    // URL builders in the launcher.

    /// <summary>Direct HTTP media URL (no transcoding). Requires the token in the query string.</summary>
    public string GetDirectStreamUrl(string itemId, string? mediaSourceId = null)
    {
        var q = new Dictionary<string, string?> { ["api_key"] = _token };
        AddIf(q, "MediaSourceId", mediaSourceId);
        return BuildUrl($"Items/{Esc(itemId)}/file?{ToQuery(q)}");
    }

    public string GetTranscodeUrl(string itemId, string? mediaSourceId = null)
    {
        var q = new Dictionary<string, string?>
        {
            ["api_key"] = _token,
            ["VideoCodec"] = "h264",
            ["AudioCodec"] = "aac,mp3",
            ["MaxWidth"] = "1920",
            ["VideoBitrate"] = "8000000",
            ["AudioBitrate"] = "128000"
        };
        AddIf(q, "MediaSourceId", mediaSourceId);
        return BuildUrl($"Items/{Esc(itemId)}/Stream.mkv?{ToQuery(q)}");
    }

    /// <summary>
    /// Emby PlaybackInfo negotiation (<c>POST Items/{id}/PlaybackInfo</c>) through
    /// the official generated <see cref="MediaInfoServiceApi"/>. The response
    /// supplies negotiated MediaSources, stream URLs and the PlaySessionId used
    /// for every playback report.
    /// </summary>
    public Task<PlaybackInfoResponse?> GetPostedPlaybackInfoAsync(
        string itemId, PlaybackInfoRequest request, CancellationToken ct = default)
    {
        EnsureUser();
        request.UserId ??= _userId;
        request.Id ??= itemId;
        return ExecuteAsync(() => _mediaInfoApi.PostItemsByIdPlaybackinfo(request, itemId), ct);
    }

    /// <summary>Direct HTTP stream URL used by the internal players.</summary>
    public string GetStreamUrl(string itemId, string? mediaSourceId, string? container,
        string? mediaType = null, bool isAudio = false)
    {
        var prefix = isAudio || string.Equals(mediaType, "Audio", StringComparison.OrdinalIgnoreCase)
            ? "Audio" : "Videos";
        var extension = (container ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant()
            .Replace("m4v", "mp4");
        var path = string.IsNullOrWhiteSpace(extension)
            ? $"{prefix}/{Esc(itemId)}/stream"
            : $"{prefix}/{Esc(itemId)}/stream.{Esc(extension)}";
        var q = new Dictionary<string, string?>
        {
            ["Static"] = "true",
            ["api_key"] = _token
        };
        AddIf(q, "MediaSourceId", mediaSourceId);
        AddIf(q, "DeviceId", _deviceId);
        return BuildUrl($"{path}?{ToQuery(q)}");
    }

    /// <summary>Resolves a server-provided relative URL against the connected server.</summary>
    public string ResolveServerUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute)) return absolute.ToString();
        return BuildUrl(url);
    }

    /// <summary>Ensures the session token is present on a stream/subtitle URL.</summary>
    public string ApplyToken(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (url.Contains("api_key=", StringComparison.OrdinalIgnoreCase)) return url;
        var separator = url.Contains('?') ? '&' : '?';
        return $"{url}{separator}api_key={TokenForUrl}";
    }

    /// <summary>
    /// External subtitle stream URL for an internal player. Only used when the
    /// server reports a subtitle stream with an external delivery method.
    /// </summary>
    public string GetSubtitleUrl(string itemId, string? mediaSourceId, int streamIndex, string? codec)
    {
        var extension = string.IsNullOrWhiteSpace(codec) ? "srt" : codec.ToLowerInvariant() switch
        {
            "subrip" or "srt" => "srt",
            "webvtt" or "vtt" => "vtt",
            "ass" or "ssa" => "ass",
            _ => codec.ToLowerInvariant()
        };
        var q = new Dictionary<string, string?> { ["api_key"] = _token };
        AddIf(q, "MediaSourceId", mediaSourceId);
        return BuildUrl($"Videos/{Esc(itemId)}/{Esc(mediaSourceId ?? string.Empty)}/Subtitles/{streamIndex}/Stream.{extension}?{ToQuery(q)}");
    }

    // ------------------------------------------------------------- playback

    public Task ReportPlaybackStartAsync(PlaybackStartInfo info, CancellationToken ct = default) =>
        ExecuteAsync(() => _playstateApi.PostSessionsPlaying(info), ct);

    public Task ReportPlaybackProgressAsync(PlaybackProgressInfo info, CancellationToken ct = default) =>
        ExecuteAsync(() => _playstateApi.PostSessionsPlayingProgress(info), ct);

    public Task ReportPlaybackStoppedAsync(PlaybackStopInfo info, CancellationToken ct = default) =>
        ExecuteAsync(() => _playstateApi.PostSessionsPlayingStopped(info), ct);

    // ---------------------------------------------------------------- helpers

    private void EnsureUser()
    {
        if (!IsAuthenticated)
            throw new InvalidOperationException("Not authenticated. Connect to a server first.");
        if (string.IsNullOrWhiteSpace(_userId))
            throw new InvalidOperationException("No user context is available for this connection.");
    }

    private string BuildUrl(string relative) => _baseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');

    private static string Esc(string value) => Uri.EscapeDataString(value);

    private static void AddIf(IDictionary<string, string?> dict, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) dict[key] = value;
    }

    private static string ToQuery(IEnumerable<KeyValuePair<string, string?>> values) =>
        string.Join("&", values
            .Where(kv => kv.Value is not null)
            .Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value!)));

    /// <summary>
    /// Awaits a RestSharp call while honouring the caller's cancellation token.
    /// The generated API methods do not accept a token, so cancellation must
    /// release the caller promptly even if the internal HTTP task keeps running.
    /// </summary>
    private static async Task<T> WaitWithCancellationAsync<T>(Task<T> task, CancellationToken ct)
    {
        try
        {
            return await task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
    }

    private async Task<T?> ExecuteAsync<T>(Func<Task<RestResponse<T>>> call, CancellationToken ct,
        bool authenticated = true)
    {
        ct.ThrowIfCancellationRequested();

        RestResponse<T> response;
        try
        {
            // The generated API methods do not accept CancellationToken.
            // WaitAsync lets a cancelled remote client stop waiting immediately
            // instead of keeping the auth request alive for the whole timeout.
            var callTask = call();
            try
            {
                response = await callTask.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = callTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw;
            }
        }
        catch (ApiException ex) when (ex.ErrorCode == 401)
        {
            throw RejectToken(authenticated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new HttpRequestException("The Emby request failed: " + ex.Message, ex);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized && authenticated)
            throw RejectToken(authenticated);

        if (!response.IsSuccessful)
        {
            var status = response.StatusCode;
            var code = (int)status;
            if (code == 0)
            {
                // Transport-level failure: preserve the original exception so
                // TLS/DNS/refused/timeout can be classified accurately.
                var inner = response.ErrorException;
                var transportMessage = inner?.Message ?? response.ErrorMessage ?? "Connection failed.";
                throw new HttpRequestException("The Emby request failed: " + transportMessage, inner);
            }
            var body = response.Content is { Length: > 0 } content
                ? AppLogger.Redact(content.Length > 300 ? content[..300] : content)
                : response.ErrorMessage ?? string.Empty;
            throw new HttpRequestException($"HTTP {code}: {body}", null, status);
        }

        return response.Data;
    }

    private UnauthorizedException RejectToken(bool authenticated)
    {
        const string message = "The server rejected the token (401). Re-authenticate to continue.";
        _logger.Warning("API", message);
        if (authenticated && !string.IsNullOrWhiteSpace(_token))
            Unauthorized?.Invoke(this, message);
        return new UnauthorizedException(message);
    }

    /// <summary>
    /// Maps an exception to a precise authentication issue so the UI can tell a
    /// bad credential apart from an offline server, a wrong address or a
    /// permission problem.
    /// </summary>
    public static AuthIssue Classify(Exception ex)
    {
        if (ex is not UnauthorizedException)
        {
            if (NetworkErrors.ContainsTls(ex)) return AuthIssue.TlsError;
            if (NetworkErrors.ContainsDns(ex)) return AuthIssue.ServerUnreachable;
            if (NetworkErrors.ContainsConnectionRefused(ex)) return AuthIssue.ServerUnreachable;
        }

        switch (ex)
        {
            case UnauthorizedException:
                return AuthIssue.InvalidCredential;
            case OperationCanceledException:
            case TimeoutException:
                return AuthIssue.Timeout;
            case ApiException api:
                return api.ErrorCode switch
                {
                    0 => AuthIssue.ServerUnreachable,
                    401 => AuthIssue.InvalidCredential,
                    403 => AuthIssue.Forbidden,
                    404 => AuthIssue.WrongAddress,
                    >= 500 => AuthIssue.HttpError,
                    _ => AuthIssue.NetworkError
                };
            case HttpRequestException hre:
                // RestSharp reports connection failures with status code 0,
                // which is not an HTTP response: the server is unreachable.
                if (!hre.StatusCode.HasValue || (int)hre.StatusCode.Value == 0)
                    return AuthIssue.ServerUnreachable;
                if (hre.StatusCode is HttpStatusCode.Unauthorized) return AuthIssue.InvalidCredential;
                if (hre.StatusCode is HttpStatusCode.Forbidden) return AuthIssue.Forbidden;
                if (hre.StatusCode is HttpStatusCode.NotFound) return AuthIssue.WrongAddress;
                return AuthIssue.HttpError;
            default:
                return AuthIssue.NetworkError;
        }
    }

    private static string FriendlyError(Exception ex)
    {
        var described = NetworkErrors.Describe(ex);
        if (described is not null) return described;
        if (ex is UnauthorizedException)
            return "The server rejected this credential (401). It is invalid or has been revoked.";
        if (ex is OperationCanceledException || ex is TaskCanceledException || ex is TimeoutException)
            return "The server did not respond before the timeout.";
        if (ex is ApiException api)
        {
            return api.ErrorCode switch
            {
                0 => "Cannot reach the server. Check the address, port and firewall.",
                401 => "The server rejected this credential (401). It is invalid or has been revoked.",
                403 => "The server refused the request (403). The credential may lack permission, or the user is not authorized.",
                404 => "The server address is wrong or the Emby API was not found (404). Check the address, port and base path.",
                _ => $"The server returned HTTP {api.ErrorCode}."
            };
        }
        if (ex is HttpRequestException hre)
        {
            if (!hre.StatusCode.HasValue || (int)hre.StatusCode.Value == 0)
                return "Cannot reach the server. Check the address, port and firewall.";
            if (hre.StatusCode is HttpStatusCode.Unauthorized)
                return "The server rejected this credential (401). It is invalid or has been revoked.";
            if (hre.StatusCode is HttpStatusCode.Forbidden)
                return "The server refused the request (403). The credential may lack permission, or the user is not authorized.";
            if (hre.StatusCode is HttpStatusCode.NotFound)
                return "The server address is wrong or the Emby API was not found (404). Check the address, port and base path.";
            return $"Server returned HTTP {(int)hre.StatusCode.Value}.";
        }
        return ex.Message;
    }

    public void Dispose()
    {
        try { _client.RestClient.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>No-op authenticator used for public endpoints and after logout.</summary>
    private sealed class AnonymousAuthenticator : IEmbyAuthenticator
    {
        public ValueTask Authenticate(IRestClient client, RestRequest request) => default;
    }

    /// <summary>
    /// Authenticator for the server-side Connect/Exchange call. The exchange key
    /// from Emby Connect is sent as <c>X-Emby-Token</c> together with the
    /// client/device identity headers, matching the verified web client flow.
    /// </summary>
    private sealed class ExchangeTokenAuthenticator : IEmbyAuthenticator
    {
        private readonly EmbyAuthInfo _authInfo;
        private readonly string _token;
        private readonly string _client;
        private readonly string _deviceName;
        private readonly string _deviceId;
        private readonly string _version;

        public ExchangeTokenAuthenticator(string token, string client, string deviceName, string deviceId,
            string version)
        {
            _token = token;
            _client = client;
            _deviceName = deviceName;
            _deviceId = deviceId;
            _version = version;
            _authInfo = new EmbyAuthInfo("connect", client, deviceName, deviceId, version);
        }

        public ValueTask Authenticate(IRestClient client, RestRequest request)
        {
            request.AddOrUpdateParameter(new HeaderParameter("X-Emby-Token", _token));
            request.AddOrUpdateParameter(new HeaderParameter(KnownHeaders.Authorization, _authInfo.ToString(_token)));
            request.AddOrUpdateParameter(new HeaderParameter("X-Emby-Client", _client));
            request.AddOrUpdateParameter(new HeaderParameter("X-Emby-Device-Name", _deviceName));
            request.AddOrUpdateParameter(new HeaderParameter("X-Emby-Device-Id", _deviceId));
            request.AddOrUpdateParameter(new HeaderParameter("X-Emby-Client-Version", _version));
            return default;
        }
    }
}
