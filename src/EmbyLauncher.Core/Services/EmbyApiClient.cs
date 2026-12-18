using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

public sealed class UnauthorizedException : Exception
{
    public UnauthorizedException(string message) : base(message) { }
}

public sealed class ConnectionTestResult
{
    public bool Success { get; set; }
    public string Url { get; set; } = string.Empty;
    public PublicSystemInfo? Info { get; set; }
    public string? Error { get; set; }
    public long DurationMs { get; set; }
}

public sealed class AuthResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public UserDto? User { get; set; }
    public SystemInfo? SystemInfo { get; set; }
    public string? Token { get; set; }
    public string? UserId { get; set; }
    public string? SessionId { get; set; }
}

public sealed class ItemQuery
{
    public string? ParentId { get; set; }
    public string? SearchTerm { get; set; }
    public int StartIndex { get; set; }
    public int Limit { get; set; } = 60;
    public string? SortBy { get; set; }
    public string? SortOrder { get; set; }
    public string? IncludeItemTypes { get; set; }
    public string? Filters { get; set; }
    public bool Recursive { get; set; }
    public string? Fields { get; set; } = "Path,MediaSources,RunTimeTicks,PrimaryImageAspectRatio,Container,Size";
}

/// <summary>
/// Async REST client for a single Emby server. All API operations go through
/// SendAsync so timeouts, cancellation, redacted logging and 401 handling are
/// consistent. API-key and user tokens are carried in X-Emby-Token.
/// </summary>
public sealed class EmbyApiClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _http;
    private readonly AppLogger _logger;
    private readonly string _baseUrl;
    private readonly string _clientIdentity;

    private string? _token;
    private string? _userId;
    private string? _sessionId;

    public event EventHandler<string>? Unauthorized;

    public string BaseUrl => _baseUrl;
    public string? Token => _token;
    public string? UserId => _userId;
    public string? SessionId => _sessionId;
    public bool IsAuthenticated => !string.IsNullOrWhiteSpace(_token);

    public EmbyApiClient(string baseUrl, string deviceId, AppLogger logger, int timeoutSeconds = 20)
    {
        _baseUrl = NormalizeUrl(baseUrl);
        _logger = logger;
        _clientIdentity = BuildClientIdentity(deviceId);

        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds))
        };
        _http.DefaultRequestHeaders.Add("Accept", "application/json");
        _http.DefaultRequestHeaders.Add("X-Emby-Authorization", _clientIdentity);
    }

    public static string BuildClientIdentity(string deviceId)
    {
        // appName is mandatory on /Users/AuthenticateByName; Emby reads Client=
        // from this single comma-delimited header value.
        return "Emby Client=\"Emby External Launcher\", Device=\"" + Sanitize(Environment.MachineName) +
               "\", DeviceId=\"" + Sanitize(deviceId) + "\", Version=\"1.0.0.0\"";
    }

    private static string Sanitize(string value) =>
        value.Replace("\"", string.Empty).Replace(",", " ").Replace("\r", " ").Replace("\n", " ");

    public static string NormalizeUrl(string url)
    {
        var trimmed = url?.Trim().TrimEnd('/') ?? string.Empty;
        if (!trimmed.Contains("://")) trimmed = "http://" + trimmed;
        return trimmed;
    }

    /// <summary>Validate user-supplied server URL before any credential is sent.</summary>
    public static bool TryValidateUrl(string input, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Server address is required.";
            return false;
        }

        var candidate = NormalizeUrl(input);
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            error = "The server address is not a valid URL.";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Only http:// and https:// server addresses are supported.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "A hostname or IP address is required.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(uri.UserInfo))
        {
            error = "Do not include credentials in the server URL.";
            return false;
        }

        if (uri.Port < 1 || uri.Port > 65535)
        {
            error = "The port number is outside the valid range.";
            return false;
        }

        normalized = candidate;
        return true;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new ConnectionTestResult { Url = _baseUrl };
        try
        {
            // Public endpoint needs no credentials, so a wrong address/port is
            // reported before any password or key is transmitted.
            result.Info = await GetAsync<PublicSystemInfo>("System/Info/Public", ct, authenticated: false);
            result.Success = result.Info is not null;
            _logger.Info("Connection", $"Test OK: {result.Info?.ServerName} {result.Info?.Version}");
        }
        catch (Exception ex)
        {
            result.Error = FriendlyError(ex);
            _logger.Warning("Connection", $"Test failed for {_baseUrl}: {result.Error}");
        }
        finally
        {
            sw.Stop();
            result.DurationMs = sw.ElapsedMilliseconds;
        }
        return result;
    }

    public async Task<AuthResult> AuthenticatePasswordAsync(string username, string password, CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            // Emby 4.10 expects the plain password in the 'Pw' field. The client
            // identity header is already attached to every request.
            var response = await PostAsync<AuthenticationResult>(
                "Users/AuthenticateByName",
                new AuthenticateByNameRequest { Username = username, Pw = password },
                ct,
                authenticated: false);

            if (response?.AccessToken is null)
            {
                result.Error = "Server did not return an access token.";
                return result;
            }

            ApplyToken(response.AccessToken, response.User?.Id, response.SessionInfo?.Id);
            result.User = response.User;
            result.SystemInfo = await GetAsync<SystemInfo>("System/Info", ct);
            result.SessionId = _sessionId;
            result.Success = true;
            _logger.Info("Auth", $"User '{username}' authenticated.");
        }
        catch (Exception ex)
        {
            result.Error = FriendlyError(ex);
            _logger.Warning("Auth", $"Login failed: {result.Error}");
        }
        return result;
    }

    public async Task<AuthResult> AuthenticateApiKeyAsync(string apiKey, CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            ApplyToken(apiKey, null, null);

            // API keys are server-level credentials. Confirm the key works,
            // then choose a user context for library browsing.
            result.SystemInfo = await GetAsync<SystemInfo>("System/Info", ct);
            var users = await GetAsync<ItemsResult>("Users/Query", ct);
            var candidates = users?.Items ?? new List<BaseItemDto>();
            if (candidates.Count == 0)
            {
                result.Error = "The API key is valid but the server reported no users.";
                return result;
            }

            var selected = candidates.FirstOrDefault(u => !u.IsFolder && u.Id == _userId)
                           ?? candidates.FirstOrDefault()
                           ?? candidates[0];
            _userId = selected.Id;
            result.User = new UserDto
            {
                Id = selected.Id,
                Name = selected.Name,
                ServerId = result.SystemInfo?.Id
            };
            result.UserId = _userId;
            result.Success = true;
            _logger.Info("Auth", "Authenticated with an API key (server-level access).");
        }
        catch (Exception ex)
        {
            result.Error = FriendlyError(ex);
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"API key authentication failed: {result.Error}");
        }
        return result;
    }

    public async Task<AuthResult> AuthenticateTokenAsync(string accessToken, string? userId, CancellationToken ct = default)
    {
        var result = new AuthResult();
        try
        {
            ApplyToken(accessToken, userId, null);
            result.SystemInfo = await GetAsync<SystemInfo>("System/Info", ct);

            if (string.IsNullOrWhiteSpace(_userId))
            {
                var users = await GetAsync<ItemsResult>("Users/Query", ct);
                var first = users?.Items?.FirstOrDefault();
                if (first is null)
                {
                    result.Error = "No users were returned by the server.";
                    return result;
                }
                _userId = first.Id;
            }

            // /Users/{id} is the supported way to resolve the user with a token
            // on Emby 4.10 (there is no /Users/Me on that version).
            var user = await GetAsync<UserDto>($"Users/{Uri.EscapeDataString(_userId!)}", ct);
            result.User = user ?? new UserDto { Id = _userId, ServerId = result.SystemInfo?.Id };
            result.UserId = _userId;
            result.Success = true;
            _logger.Info("Auth", "Restored a previously stored access token.");
        }
        catch (Exception ex)
        {
            result.Error = FriendlyError(ex);
            _token = null;
            _userId = null;
            _logger.Warning("Auth", $"Token restoration failed: {result.Error}");
        }
        return result;
    }

    public void ApplyToken(string token, string? userId, string? sessionId)
    {
        _token = token;
        _userId = userId;
        _sessionId = sessionId;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        try
        {
            await PostAsync<object>("Sessions/Logout", new { }, ct);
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
        }
    }

    public Task<SystemInfo?> GetSystemInfoAsync(CancellationToken ct = default) =>
        GetAsync<SystemInfo>("System/Info", ct);

    public Task<ItemsResult?> GetUsersAsync(CancellationToken ct = default) =>
        GetAsync<ItemsResult>("Users/Query", ct);

    public Task<ItemsResult?> GetUserViewsAsync(CancellationToken ct = default)
    {
        EnsureUser();
        return GetAsync<ItemsResult>($"Users/{Esc(_userId!)}/Views", ct);
    }

    public Task<ItemsResult?> GetItemsAsync(ItemQuery query, CancellationToken ct = default)
    {
        EnsureUser();
        var q = new Dictionary<string, string?>
        {
            ["StartIndex"] = query.StartIndex.ToString(),
            ["Limit"] = query.Limit.ToString(),
            ["Fields"] = query.Fields
        };
        AddIf(q, "ParentId", query.ParentId);
        AddIf(q, "SearchTerm", query.SearchTerm);
        AddIf(q, "SortBy", query.SortBy);
        AddIf(q, "SortOrder", query.SortOrder);
        AddIf(q, "IncludeItemTypes", query.IncludeItemTypes);
        AddIf(q, "Filters", query.Filters);
        if (query.Recursive) q["Recursive"] = "true";
        return GetAsync<ItemsResult>($"Users/{Esc(_userId!)}/Items?{ToQuery(q)}", ct);
    }

    public Task<ItemsResult?> GetResumeItemsAsync(int limit = 20, CancellationToken ct = default)
    {
        EnsureUser();
        var q = new Dictionary<string, string?>
        {
            ["Limit"] = limit.ToString(),
            ["Recursive"] = "true",
            ["SortBy"] = "DatePlayed",
            ["SortOrder"] = "Descending",
            ["Filters"] = "IsResumable",
            ["Fields"] = "Path,MediaSources,RunTimeTicks,PrimaryImageAspectRatio"
        };
        return GetAsync<ItemsResult>($"Users/{Esc(_userId!)}/Items?{ToQuery(q)}", ct);
    }

    public Task<ItemsResult?> GetRecentItemsAsync(int limit = 20, CancellationToken ct = default) =>
        GetItemsAsync(new ItemQuery
        {
            Recursive = true,
            SortBy = "DateCreated",
            SortOrder = "Descending",
            Limit = limit,
            Filters = "IsNotFolder"
        }, ct);

    public Task<BaseItemDto?> GetItemAsync(string itemId, CancellationToken ct = default)
    {
        EnsureUser();
        return GetAsync<BaseItemDto>($"Users/{Esc(_userId!)}/Items/{Esc(itemId)}", ct);
    }

    public async Task SetPlayedAsync(string itemId, bool played, CancellationToken ct = default)
    {
        EnsureUser();
        var path = $"Users/{Esc(_userId!)}/PlayedItems/{Esc(itemId)}";
        if (played) await PostAsync<object>(path, new { }, ct);
        else await SendNoContentAsync(HttpMethod.Delete, path, ct);
        _logger.Info("Items", $"Marked item {itemId} as {(played ? "played" : "unplayed")}.");
    }

    public async Task SetFavoriteAsync(string itemId, bool favorite, CancellationToken ct = default)
    {
        EnsureUser();
        var path = $"Users/{Esc(_userId!)}/FavoriteItems/{Esc(itemId)}";
        if (favorite) await PostAsync<object>(path, new { }, ct);
        else await SendNoContentAsync(HttpMethod.Delete, path, ct);
    }

    public string GetImageUrl(string itemId, string imageType = "Primary", string? tag = null,
        int? maxWidth = null, int? maxHeight = null)
    {
        var q = new Dictionary<string, string?>
        {
            ["api_key"] = _token
        };
        if (!string.IsNullOrWhiteSpace(tag)) q["Tag"] = tag;
        if (maxWidth.HasValue) q["MaxWidth"] = maxWidth.Value.ToString();
        if (maxHeight.HasValue) q["MaxHeight"] = maxHeight.Value.ToString();
        return BuildUrl($"Items/{Esc(itemId)}/Images/{imageType}?{ToQuery(q)}");
    }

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

    public Task ReportPlaybackStartAsync(PlaybackInfo info, CancellationToken ct = default) =>
        PostAsync<object>("Sessions/Playing", info, ct);

    public Task ReportPlaybackProgressAsync(PlaybackInfo info, CancellationToken ct = default) =>
        PostAsync<object>("Sessions/Playing/Progress", info, ct);

    public Task ReportPlaybackStoppedAsync(PlaybackInfo info, CancellationToken ct = default) =>
        PostAsync<object>("Sessions/Playing/Stopped", info, ct);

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

    private async Task<T?> GetAsync<T>(string path, CancellationToken ct, bool authenticated = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, BuildUrl(path));
        return await SendAsync<T>(request, ct, authenticated);
    }

    private async Task<T?> PostAsync<T>(string path, object body, CancellationToken ct, bool authenticated = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, BuildUrl(path))
        {
            Content = JsonContent.Create(body, options: JsonOptions)
        };
        return await SendAsync<T>(request, ct, authenticated);
    }

    private async Task SendNoContentAsync(HttpMethod method, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, BuildUrl(path));
        await SendAsync<object>(request, ct, true);
    }

    private async Task<T?> SendAsync<T>(HttpRequestMessage request, CancellationToken ct, bool authenticated)
    {
        if (authenticated && _token is not null)
            request.Headers.TryAddWithoutValidation("X-Emby-Token", _token);

        // Never log a URI that contains api_key, and never log bodies.
        _logger.Debug("API", $"{request.Method} {HideQuery(request.RequestUri?.PathAndQuery)}");

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized && authenticated)
        {
            var message = "The server rejected the token (401). Re-authenticate to continue.";
            _logger.Warning("API", message);
            Unauthorized?.Invoke(this, message);
            throw new UnauthorizedException(message);
        }

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBodyAsync(response);
            var message = $"HTTP {(int)response.StatusCode} for {HideQuery(request.RequestUri?.PathAndQuery)}: {body}";
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        if (typeof(T) == typeof(object) || response.Content is null ||
            response.Content.Headers.ContentLength == 0)
            return default;

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(JsonOptions, ct);
        }
        catch (JsonException ex)
        {
            _logger.Warning("API", $"Could not parse response from {HideQuery(request.RequestUri?.PathAndQuery)}: {ex.Message}");
            return default;
        }
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync();
            return AppLogger.Redact(text.Length > 300 ? text[..300] : text);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string HideQuery(string? pathAndQuery)
    {
        if (string.IsNullOrEmpty(pathAndQuery)) return string.Empty;
        var index = pathAndQuery.IndexOf('?');
        return index < 0 ? pathAndQuery : pathAndQuery[..index];
    }

    private static string FriendlyError(Exception ex)
    {
        if (ex is UnauthorizedException) return ex.Message;
        if (ex is TaskCanceledException || ex is TimeoutException) return "The server did not respond before the timeout.";
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode.HasValue) return $"Server returned HTTP {(int)hre.StatusCode.Value}.";
            return "Cannot reach the server. Check the address, port and firewall.";
        }
        return ex.Message;
    }

    public void Dispose() => _http.Dispose();
}
