using System.Net;
using System.Net.Http;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Client for the Emby Connect cloud service (https://connect.emby.media/service/).
///
/// The endpoints and request shapes follow the verified Emby web client
/// implementation:
///  - POST  user/authenticate   form {nameOrEmail, rawpw}, header X-Application
///          → { AccessToken, User: { Id, Name, ... } }
///  - GET   user?id=...         headers X-Connect-UserToken, X-Application
///  - GET   servers?userId=...  headers X-Connect-UserToken, X-Application
///          → [ { Id, SystemId, Name, AccessKey, Url, LocalAddress }, ... ]
///
/// Emby Connect only identifies the account and its servers. Media traffic
/// always goes directly to the selected Emby Server after the exchange key is
/// traded for a local server access token via the server's Connect/Exchange
/// endpoint (see <see cref="EmbyApiClient.AuthenticateConnectExchangeAsync"/>).
/// </summary>
public sealed class EmbyConnectService : IDisposable
{
    public const string DefaultBaseUrl = "https://connect.emby.media/service/";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    // One shared handler keeps connections pooled across all cloud requests.
    private static readonly SocketsHttpHandler SharedHandler = new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All
    };

    private readonly AppLogger _logger;
    private readonly string _baseUrl;
    private readonly TimeSpan _timeout;
    private readonly HttpClient _http;

    public EmbyConnectService(AppLogger logger, string? baseUrl = null, TimeSpan? timeout = null)
    {
        _logger = logger;
        _baseUrl = EnsureTrailingSlash(baseUrl ?? DefaultBaseUrl);
        _timeout = timeout ?? DefaultTimeout;
        _http = new HttpClient(SharedHandler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private static string EnsureTrailingSlash(string value) =>
        value.EndsWith('/') ? value : value + "/";

    private static string ApplicationHeader =>
        EmbyApiClient.ClientName + "/" + EmbyApiClient.ClientVersion;

    // ------------------------------------------------------------------ login

    /// <summary>Sign in with Emby Connect credentials (username or email + password).</summary>
    public async Task<ConnectSignInResult> SignInAsync(string username, string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new ConnectSignInResult { Issue = AuthIssue.MissingCredential, Error = "Enter your Emby Connect username or email." };
        if (string.IsNullOrEmpty(password))
            return new ConnectSignInResult { Issue = AuthIssue.MissingCredential, Error = "Enter your Emby Connect password." };

        try
        {
            // The documented web-client path is lowercase. The live service
            // (observed 2026-12-20) answers 404 for that casing and accepts
            // the PascalCase action segment, so retry once on 404 before
            // reporting the endpoint as missing.
            SendResult send;
            var form = new Dictionary<string, string>
            {
                ["nameOrEmail"] = username.Trim(),
                ["rawpw"] = password
            };
            using (var content = new FormUrlEncodedContent(form))
            {
                send = await SendAsync(HttpMethod.Post, "user/authenticate", content, null, ct, signIn: true)
                    .ConfigureAwait(false);
            }
            if (!send.Ok && send.StatusCode == 404)
            {
                using var retryContent = new FormUrlEncodedContent(form);
                send = await SendAsync(HttpMethod.Post, "user/Authenticate", retryContent, null, ct, signIn: true)
                    .ConfigureAwait(false);
            }
            if (!send.Ok)
                return new ConnectSignInResult { Issue = send.Issue, Error = send.Error };

            var session = ParseSignIn(send.Body, username.Trim());
            if (session is null)
                return new ConnectSignInResult
                {
                    Issue = AuthIssue.InvalidResponse,
                    Error = "The Emby Connect service returned an unexpected response."
                };

            _logger.Info("EmbyConnect", $"Signed in to Emby Connect as '{session.DisplayName ?? session.UserName}'.");
            return new ConnectSignInResult { Success = true, Session = session };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var (issue, message) = Classify(ex);
            _logger.Warning("EmbyConnect", $"Sign-in failed: {message}");
            return new ConnectSignInResult { Issue = issue, Error = message };
        }
    }

    // ------------------------------------------------------------- account user

    /// <summary>Fetch the Connect account profile for a stored session (validates the token).</summary>
    public async Task<(bool Success, AuthIssue Issue, string? Error, EmbyConnectSession? Session)> GetUserAsync(
        EmbyConnectSession session, CancellationToken ct = default)
    {
        if (!session.IsValid)
            return (false, AuthIssue.MissingCredential, "No saved Emby Connect session.", null);

        try
        {
            var send = await SendAsync(HttpMethod.Get, "user?id=" + Uri.EscapeDataString(session.ConnectUserId),
                null, TokenHeaders(session.ConnectAccessToken), ct).ConfigureAwait(false);
            if (!send.Ok)
                return (false, send.Issue, send.Error, null);

            ConnectUserInfo user;
            try
            {
                using var doc = JsonDocument.Parse(send.Body);
                user = ParseConnectUser(doc.RootElement);
            }
            catch (JsonException)
            {
                return (false, AuthIssue.InvalidResponse, "The Emby Connect service returned an unexpected response.", null);
            }
            var updated = new EmbyConnectSession
            {
                ConnectUserId = user.Id ?? session.ConnectUserId,
                ConnectAccessToken = session.ConnectAccessToken,
                UserName = user.Name ?? session.UserName,
                DisplayName = user.DisplayName ?? user.Name,
                Email = user.Email,
                DateLastAccessed = DateTime.UtcNow
            };
            return (true, AuthIssue.None, null, updated);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var (issue, message) = Classify(ex);
            return (false, issue, message, null);
        }
    }

    // ------------------------------------------------------------ linked servers

    /// <summary>List the Emby Servers linked to the signed-in Emby Connect account.</summary>
    public async Task<ConnectServersResult> GetServersAsync(EmbyConnectSession session,
        CancellationToken ct = default)
    {
        if (!session.IsValid)
            return new ConnectServersResult { Issue = AuthIssue.MissingCredential, Error = "Sign in to Emby Connect first." };

        try
        {
            var send = await SendAsync(HttpMethod.Get,
                "servers?userId=" + Uri.EscapeDataString(session.ConnectUserId),
                null, TokenHeaders(session.ConnectAccessToken), ct).ConfigureAwait(false);
            if (!send.Ok)
            {
                session.DateLastAccessed = DateTime.UtcNow;
                return new ConnectServersResult { Issue = send.Issue, Error = send.Error };
            }

            var servers = ParseServers(send.Body);
            session.DateLastAccessed = DateTime.UtcNow;
            _logger.Info("EmbyConnect", $"Emby Connect returned {servers.Count} linked server(s).");
            return new ConnectServersResult { Success = true, Servers = servers };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var (issue, message) = Classify(ex);
            _logger.Warning("EmbyConnect", $"Could not retrieve linked servers: {message}");
            return new ConnectServersResult { Issue = issue, Error = message };
        }
    }

    private static Dictionary<string, string> TokenHeaders(string accessToken) => new()
    {
        ["X-Connect-UserToken"] = accessToken
    };

    // -------------------------------------------------------------- HTTP plumbing

    private sealed class SendResult
    {
        public bool Ok { get; init; }
        public int StatusCode { get; init; }
        public string Body { get; init; } = string.Empty;
        public AuthIssue Issue { get; init; }
        public string? Error { get; init; }
    }

    private async Task<SendResult> SendAsync(HttpMethod method, string relative, HttpContent? content,
        IDictionary<string, string>? headers, CancellationToken ct, bool signIn = false)
    {
        using var request = new HttpRequestMessage(method, new Uri(new Uri(_baseUrl), relative));
        request.Headers.TryAddWithoutValidation("X-Application", ApplicationHeader);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (headers is not null)
        {
            foreach (var pair in headers)
                request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        }
        request.Content = content;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new SendResult { Issue = AuthIssue.Timeout, Error = "The Emby Connect service did not respond before the timeout." };
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new SendResult { Issue = AuthIssue.Timeout, Error = "The Emby Connect service did not respond before the timeout." };
            }

            if (response.IsSuccessStatusCode)
                return new SendResult { Ok = true, StatusCode = (int)response.StatusCode, Body = body };

            var status = (int)response.StatusCode;
            var (issue, error) = status switch
            {
                400 when signIn => (AuthIssue.InvalidCredential,
                    "The Emby Connect service rejected the username/email or password. Check your Emby Connect credentials."),
                401 or 403 => (status == 401 ? AuthIssue.InvalidCredential : AuthIssue.Forbidden,
                    "Emby Connect rejected the account or session. Check your username/email and password, or sign in again."),
                404 => (AuthIssue.InvalidResponse, "The Emby Connect service endpoint was not found."),
                429 => (AuthIssue.HttpError, "The Emby Connect service is rate limiting requests. Try again shortly."),
                >= 500 => (AuthIssue.HttpError, $"The Emby Connect service returned HTTP {status}. Try again later."),
                _ => (AuthIssue.InvalidResponse, $"The Emby Connect service returned HTTP {status}.")
            };
            _logger.Warning("EmbyConnect", $"Request '{relative.Split('?')[0]}' failed with HTTP {status}.");
            return new SendResult { StatusCode = status, Issue = issue, Error = error };
        }
    }

    private static (AuthIssue Issue, string Message) Classify(Exception ex)
    {
        var described = NetworkErrors.Describe(ex);
        if (NetworkErrors.ContainsTls(ex)) return (AuthIssue.TlsError, described!);
        if (NetworkErrors.ContainsDns(ex)) return (AuthIssue.ServerUnreachable, described!);
        if (NetworkErrors.ContainsConnectionRefused(ex)) return (AuthIssue.ServerUnreachable, described!);
        if (ex is OperationCanceledException or TaskCanceledException or TimeoutException)
            return (AuthIssue.Timeout, described ?? "The Emby Connect service did not respond before the timeout.");
        if (ex is HttpRequestException hre && hre.StatusCode is { } status)
        {
            var code = (int)status;
            if (code is 401 or 403) return (AuthIssue.InvalidCredential, "Emby Connect rejected the account or session.");
            return (AuthIssue.HttpError, $"The Emby Connect service returned HTTP {code}.");
        }
        return (AuthIssue.ServerUnreachable,
            described ?? "Could not reach the Emby Connect service. Check your network connection.");
    }

    // ------------------------------------------------------------------ parsing

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        if (obj.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetProperty(obj, name, out var value))
            {
                if (value.ValueKind == JsonValueKind.String) return value.GetString();
                if (value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    return value.ToString();
            }
        }
        return null;
    }

    private sealed class ConnectUserInfo
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? DisplayName { get; set; }
        public string? Email { get; set; }
    }

    private static ConnectUserInfo ParseConnectUser(JsonElement root)
    {
        var user = root;
        if (TryGetProperty(root, "User", out var nested) && nested.ValueKind == JsonValueKind.Object)
            user = nested;
        return new ConnectUserInfo
        {
            Id = GetString(user, "Id", "UserId"),
            Name = GetString(user, "Name", "UserName", "Username"),
            DisplayName = GetString(user, "DisplayName", "Name"),
            Email = GetString(user, "Email")
        };
    }

    private static EmbyConnectSession? ParseSignIn(string body, string fallbackUsername)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var token = GetString(root, "AccessToken");
        if (string.IsNullOrWhiteSpace(token)) return null;

        var user = TryGetProperty(root, "User", out var userElement)
            ? ParseConnectUser(userElement)
            : new ConnectUserInfo();
        var userId = user.Id;
        if (string.IsNullOrWhiteSpace(userId)) return null;

        return new EmbyConnectSession
        {
            ConnectUserId = userId!,
            ConnectAccessToken = token!,
            UserName = user.Name ?? fallbackUsername,
            DisplayName = user.DisplayName ?? user.Name ?? fallbackUsername,
            Email = user.Email,
            DateLastAccessed = DateTime.UtcNow
        };
    }

    private static List<EmbyConnectServer> ParseServers(string body)
    {
        var result = new List<EmbyConnectServer>();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        JsonElement array;
        if (root.ValueKind == JsonValueKind.Array)
        {
            array = root;
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 TryGetProperty(root, "Servers", out var nested) && nested.ValueKind == JsonValueKind.Array)
        {
            array = nested;
        }
        else
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var exchangeToken = GetString(item, "AccessKey", "ExchangeToken");
            var systemId = GetString(item, "SystemId", "Id");
            var connectId = GetString(item, "Id") ?? systemId ?? string.Empty;
            var name = GetString(item, "Name") ?? "Emby server";
            if (string.IsNullOrWhiteSpace(exchangeToken) || string.IsNullOrWhiteSpace(systemId))
            {
                // Without an exchange key the server cannot be authenticated
                // directly; log only the fact, never token values.
                continue;
            }

            var dedupeKey = string.IsNullOrWhiteSpace(systemId) ? connectId : systemId;
            if (!seen.Add(dedupeKey)) continue;

            result.Add(new EmbyConnectServer
            {
                ConnectServerId = connectId,
                SystemId = systemId!,
                Name = name,
                ExchangeToken = exchangeToken!,
                RemoteAddress = GetString(item, "Url", "RemoteAddress"),
                LocalAddress = GetString(item, "LocalAddress")
            });
        }
        return result;
    }

    public void Dispose() => _http.Dispose();
}
