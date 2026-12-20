using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

/// <summary>
/// Validates Emby username/password credentials for the Android remote against
/// the Emby Server already configured in the launcher. This is an explicit
/// remote-service authentication step: success issues the launcher's own
/// opaque remote session token; an Emby server login is not assumed to
/// authorize remote-control requests by itself.
/// </summary>
public sealed class RemoteAuthService
{
    private readonly ConnectionManager _connection;
    private readonly SettingsManager _settings;
    private readonly AppLogger _logger;

    public RemoteAuthService(ConnectionManager connection, SettingsManager settings, AppLogger logger)
    {
        _connection = connection;
        _settings = settings;
        _logger = logger;
    }

    public async Task<RemoteAuthResult> AuthenticateAsync(string username, string password,
        CancellationToken ct = default, string? serverUrl = null)
    {
        username = username?.Trim() ?? string.Empty;
        password ??= string.Empty;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return new RemoteAuthResult(false, "AUTH_FAILED", "Enter your Emby username and password.");

        var profile = _connection.Profile ?? _settings.ActiveProfile;
        var selectedServer = string.IsNullOrWhiteSpace(serverUrl) ? null : serverUrl.Trim();
        var url = selectedServer ?? profile?.Url;
        if (string.IsNullOrWhiteSpace(url) || !ServerAddress.TryValidate(url, out var normalized, out _))
        {
            return new RemoteAuthResult(false,
                selectedServer is null ? "EMBY_NOT_CONFIGURED" : "INVALID_SERVER",
                selectedServer is null
                    ? "No Emby server is configured in the launcher yet."
                    : "Enter a valid Emby server address (for example http://192.168.0.104:8096).");
        }

        // Only enforce the launcher's active profile user/server when the
        // Android client authenticates against that same server. The wizard
        // lets the user pick another discovered/entered Emby server, whose
        // account id and server id naturally differ from the desktop profile.
        var sameAsActiveProfile = string.IsNullOrWhiteSpace(selectedServer) ||
            (profile is not null && ServerAddress.TryValidate(profile.Url, out var profileUrl, out _) &&
             string.Equals(ServerAddress.Normalize(normalized), ServerAddress.Normalize(profileUrl),
                 StringComparison.OrdinalIgnoreCase));
        var expectedUserId = sameAsActiveProfile ? (_connection.Api?.UserId ?? profile?.UserId) : null;
        var expectedServerId = sameAsActiveProfile ? (_connection.ServerId ?? profile?.ServerId) : null;

        using var api = new EmbyApiClient(normalized, "E2EL-Remote-Auth", _logger,
            Math.Clamp(_settings.Current.HttpTimeoutSeconds, 5, 15));
        try
        {
            var result = await api.AuthenticatePasswordAsync(username, password, expectedUserId, ct)
                .ConfigureAwait(false);
            if (!result.Success)
            {
                var (code, message) = MapFailure(result.Issue, result.Error);
                _logger.Info("Remote", $"Emby account authentication failed for remote client: {code} ({result.Issue}).");
                return new RemoteAuthResult(false, code, message);
            }

            var userId = result.UserId ?? result.User?.Id ?? api.UserId ?? string.Empty;
            var userName = result.User?.Name ?? profile?.Username ?? username;
            var serverId = result.ServerId ?? result.SystemInfo?.Id ?? expectedServerId ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(expectedUserId) &&
                !string.Equals(expectedUserId, userId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.Warning("Remote", "Remote authentication rejected: Emby account does not match the launcher's active user.");
                return new RemoteAuthResult(false, "FORBIDDEN_USER",
                    "This Emby account is not authorized to control this PC.");
            }
            if (!string.IsNullOrWhiteSpace(expectedServerId) &&
                !string.IsNullOrWhiteSpace(serverId) &&
                !string.Equals(expectedServerId, serverId, StringComparison.OrdinalIgnoreCase))
            {
                _logger.Warning("Remote", "Remote authentication rejected: Emby server mismatch.");
                return new RemoteAuthResult(false, "FORBIDDEN_USER",
                    "This Emby account belongs to a different server.");
            }

            _logger.Info("Remote", $"Emby account '{userName}' authenticated for remote control.");
            // The issued Emby access token is handed to the Android client once
            // (over the authenticated LAN session) so it can persist it securely
            // and browse the library directly. It is never logged.
            return new RemoteAuthResult(true, null, "Authenticated", userId, userName, serverId,
                api.BaseUrl, result.Token ?? api.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warning("Remote", $"Remote Emby authentication error: {ex.Message}");
            return new RemoteAuthResult(false, "EMBY_UNAVAILABLE",
                "The launcher cannot reach its Emby server right now.");
        }
    }

    /// <summary>
    /// Maps detailed Emby auth issues onto distinct remote error codes/messages
    /// so callers never present timeouts, TLS failures or server errors as an
    /// invalid username/password.
    /// </summary>
    public static (string Code, string Message) MapFailure(AuthIssue issue, string? error = null) =>
        issue switch
        {
            AuthIssue.InvalidCredential => ("AUTH_FAILED", "Invalid Emby username or password."),
            AuthIssue.Timeout => ("EMBY_TIMEOUT",
                "The Emby server did not respond in time. Check the server address and network, then try again."),
            AuthIssue.ServerUnreachable or AuthIssue.NetworkError => ("EMBY_UNAVAILABLE",
                "The launcher cannot reach the Emby server. Check the address, port and network."),
            AuthIssue.TlsError => ("EMBY_TLS_ERROR",
                "The secure connection to the Emby server failed. Check the HTTPS certificate or use the correct address."),
            AuthIssue.NotEmbyServer or AuthIssue.WrongAddress => ("NOT_EMBY",
                error ?? "That address did not identify as an Emby server."),
            AuthIssue.HttpError => ("EMBY_SERVER_ERROR",
                error ?? "The Emby server reported an error while signing in."),
            AuthIssue.InvalidResponse => ("EMBY_SERVER_ERROR",
                error ?? "The Emby server returned an unexpected sign-in response."),
            AuthIssue.Forbidden => ("FORBIDDEN_USER",
                error ?? "This Emby account is not allowed to sign in on this server."),
            AuthIssue.MissingCredential => ("AUTH_FAILED", "Enter your Emby username and password."),
            _ => ("AUTH_FAILED", error ?? "Invalid Emby username or password.")
        };
}
