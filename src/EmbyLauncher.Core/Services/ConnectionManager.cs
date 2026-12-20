using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Composes connection, authentication, WebSocket and playback services for
/// the active server profile. The UI talks only to this manager.
///
/// Server connectivity, credential acceptance, user identity and the active
/// session are tracked separately (<see cref="State"/>) instead of a single
/// boolean, so an offline server is never reported as a bad credential.
/// </summary>
public sealed class ConnectionManager : IDisposable
{
    private readonly SettingsManager _settings;
    private readonly AppLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private bool _sessionRejected;

    public EmbyApiClient? Api { get; private set; }
    public WebSocketManager? WebSocket { get; private set; }
    public PlaybackManager? Playback { get; private set; }
    public ServerProfile? Profile { get; private set; }
    public string? ServerId { get; private set; }
    public SystemInfo? ServerInfo { get; private set; }
    public UserDto? User { get; private set; }

    /// <summary>Users reported by the server when the credential is server-level.</summary>
    public IReadOnlyList<UserDto> AvailableUsers { get; private set; } = Array.Empty<UserDto>();

    /// <summary>The credential works but no user identity has been chosen yet.</summary>
    public bool RequiresUserSelection => User is null && AvailableUsers.Count > 0;

    /// <summary>True only when the server says the authenticated user is an administrator.</summary>
    public bool IsAdministrator => User?.Policy?.IsAdministrator == true;

    /// <summary>Current lifecycle state of the connection (never a single boolean).</summary>
    public ConnectionStatus State { get; private set; } = ConnectionStatus.Disconnected;

    public bool IsConnected =>
        !_sessionRejected && State == ConnectionStatus.Connected && Api?.IsAuthenticated == true;

    /// <summary>Raised when the server rejects a stored token/key (remote logout).</summary>
    public event EventHandler<string>? SessionExpired;

    /// <summary>
    /// UI synchronization context. Connection work runs on worker threads, but
    /// <see cref="StatusChanged"/> updates bound WPF state, so it must be raised
    /// on the UI thread when a context is available.
    /// </summary>
    public SynchronizationContext? UiContext { get; set; }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler<ConnectionStatus>? StateChanged;

    private void RaiseStatus(string message)
    {
        var context = UiContext;
        if (context is not null && SynchronizationContext.Current != context)
            context.Post(_ => StatusChanged?.Invoke(this, message), null);
        else
            StatusChanged?.Invoke(this, message);
    }

    private void SetState(ConnectionStatus state, string message)
    {
        State = state;
        StateChanged?.Invoke(this, state);
        RaiseStatus(message);
    }

    public ConnectionManager(SettingsManager settings, AppLogger logger)
    {
        _settings = settings;
        _logger = logger;
    }

    // ------------------------------------------------------------ reachability

    /// <summary>
    /// Probes whether an Emby server answers at the given address. This checks
    /// reachability only; it says nothing about credentials.
    /// </summary>
    public async Task<ConnectionTestResult> TestAsync(string url, CancellationToken ct = default)
    {
        if (!EmbyApiClient.TryValidateUrl(url, out var normalized, out var error))
            return new ConnectionTestResult { Success = false, Url = url, Error = error };

        using var probe = new EmbyApiClient(normalized, "E2EL-Probe", _logger, _settings.Current.HttpTimeoutSeconds);
        return await probe.TestConnectionAsync(ct).ConfigureAwait(false);
    }

    // -------------------------------------------------------------- connecting

    public Task<AuthResult> ConnectAsync(ServerProfile profile, string secret, CancellationToken ct = default) =>
        ConnectCoreAsync(profile, secret, profile.AuthMethod, ct);

    private async Task<AuthResult> ConnectCoreAsync(ServerProfile profile, string secret,
        AuthMethod method, CancellationToken ct)
    {
        if (!EmbyApiClient.TryValidateUrl(profile.Url, out var normalized, out var error))
            return new AuthResult { Error = error, Issue = AuthIssue.WrongAddress };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Duplicate-connection prevention: the same profile/address that is
            // already connected is reused instead of creating another client.
            if (IsConnected && Profile is not null &&
                Profile.Id == profile.Id &&
                string.Equals(Profile.Url, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return new AuthResult
                {
                    Success = true,
                    User = User,
                    UserId = Api?.UserId,
                    ServerId = ServerId,
                    SystemInfo = ServerInfo,
                    Token = Api?.Token
                };
            }

            await TearDownAsync(revokeToken: false).ConfigureAwait(false);

            // No stale identity from a previous session may survive a failed
            // reconnect attempt.
            Profile = null;
            ServerId = null;
            ServerInfo = null;
            User = null;
            AvailableUsers = Array.Empty<UserDto>();

            profile.Url = normalized;
            _sessionRejected = false;
            Api = new EmbyApiClient(normalized, profile.DeviceId, _logger, _settings.Current.HttpTimeoutSeconds);
            Api.Unauthorized += OnApiUnauthorized;

            SetState(ConnectionStatus.Connecting, "Authenticating...");
            AuthResult result = method switch
            {
                AuthMethod.ApiKey => await Api.AuthenticateApiKeyAsync(secret, profile.UserId, ct).ConfigureAwait(false),
                AuthMethod.UserPassword => await Api.AuthenticatePasswordAsync(profile.Username ?? string.Empty, secret, profile.UserId, ct).ConfigureAwait(false),
                AuthMethod.AccessToken => await Api.AuthenticateTokenAsync(secret, profile.UserId, ct).ConfigureAwait(false),
                _ => new AuthResult { Error = "Unknown authentication method.", Issue = AuthIssue.MissingCredential }
            };

            profile.LastAttempt = DateTime.Now;

            if (!result.Success)
            {
                profile.LastStatus = MapStatus(result.Issue);
                profile.LastStatusMessage = result.Error;
                _settings.UpdateProfile(profile);

                Api.Unauthorized -= OnApiUnauthorized;
                Api.Dispose();
                Api = null;
                SetState(profile.LastStatus, result.Error ?? "Authentication failed.");
                _logger.Warning("Connection", $"Connect failed: {result.Error}");
                return result;
            }

            Profile = profile;
            ServerId = result.ServerId ?? result.SystemInfo?.Id ?? result.User?.ServerId;
            ServerInfo = result.SystemInfo;
            User = result.User;
            AvailableUsers = result.AvailableUsers;

            profile.UserId = result.UserId ?? result.User?.Id ?? profile.UserId;
            profile.UserDisplayName = result.User?.Name;
            profile.ServerId = ServerId;
            profile.ServerName = result.SystemInfo?.ServerName;
            profile.ServerVersion = result.SystemInfo?.Version;
            profile.LastConnected = DateTime.Now;
            profile.LastAttempt = profile.LastConnected;
            profile.LastStatus = ConnectionStatus.Connected;
            profile.LastStatusMessage = "Connected";

            // Keep the whole credential bundle: switching authentication method
            // must not wipe credentials stored for the other methods.
            if (_settings.Current.RememberCredentials && profile.RememberCredentials)
            {
                var bundle = _settings.LoadCredentials(profile.Id);
                bundle.ProfileId = profile.Id;
                switch (method)
                {
                    case AuthMethod.ApiKey:
                        bundle.ApiKey = secret;
                        break;
                    case AuthMethod.UserPassword:
                        bundle.Password = secret;
                        if (!string.IsNullOrWhiteSpace(result.Token)) bundle.AccessToken = result.Token;
                        break;
                    case AuthMethod.AccessToken:
                        bundle.AccessToken = secret;
                        break;
                }
                _settings.SaveCredentials(bundle);
            }

            _settings.AddOrUpdateProfile(profile);
            _logger.Info("Connection", "Connect: authentication succeeded; initializing services.");

            WebSocket = new WebSocketManager(Api, _logger, profile.DeviceId)
            {
                ReconnectIntervalSeconds = _settings.Current.ReconnectIntervalSeconds
            };
            WebSocket.StatusChanged += (_, status) => RaiseStatus("WebSocket: " + status);
            WebSocket.Start();
            _logger.Info("Connection", "Connect: WebSocket started.");

            Playback = new PlaybackManager(Api, WebSocket, _logger, _settings);
            Playback.StateChanged += (_, e) => RaiseStatus($"Playback: {e.State}");
            _logger.Info("Connection", "Connect: playback manager ready.");

            SetState(ConnectionStatus.Connected, "Connected");
            _logger.Info("Connection", $"Connected to {profile.Name} as {result.User?.Name ?? profile.Username ?? "user"}.");
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnApiUnauthorized(object? sender, string message)
    {
        _sessionRejected = true;
        SetState(ConnectionStatus.AuthenticationRequired, message);
        if (Profile is not null)
        {
            Profile.LastStatus = ConnectionStatus.AuthenticationRequired;
            Profile.LastStatusMessage = message;
            _settings.UpdateProfile(Profile);
        }
        SessionExpired?.Invoke(this, message);
    }

    // --------------------------------------------------------------- restoring

    /// <summary>
    /// Restore the active profile on startup. Prefers the stored access token,
    /// then the credential of the saved method. A rejected credential marks the
    /// profile as needing re-authentication; it is never deleted. An offline
    /// server keeps the profile and its secrets untouched.
    /// </summary>
    public async Task<AuthResult> RestoreAsync(CancellationToken ct = default)
    {
        var profile = _settings.ActiveProfile
                      ?? _settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                      ?? _settings.Current.Profiles.FirstOrDefault();
        if (profile is null)
            return new AuthResult { Error = "No saved server profile.", Issue = AuthIssue.MissingCredential };

        var bundle = _settings.LoadCredentials(profile.Id);
        var attempts = BuildRestoreAttempts(profile, bundle);
        if (attempts.Count == 0)
        {
            profile.LastAttempt = DateTime.Now;
            profile.LastStatus = ConnectionStatus.AuthenticationRequired;
            profile.LastStatusMessage = "No stored credential. Sign in again.";
            _settings.UpdateProfile(profile);
            SetState(ConnectionStatus.AuthenticationRequired, profile.LastStatusMessage);
            return new AuthResult { Error = profile.LastStatusMessage, Issue = AuthIssue.MissingCredential };
        }

        AuthResult last = new() { Error = "Could not restore the session.", Issue = AuthIssue.MissingCredential };
        foreach (var (method, secret) in attempts)
        {
            last = await ConnectCoreAsync(profile, secret, method, ct).ConfigureAwait(false);
            if (last.Success) return last;

            // A network/address problem is not fixed by another credential:
            // stop and keep the profile intact for a later retry.
            if (last.Issue is AuthIssue.ServerUnreachable or AuthIssue.Timeout or
                AuthIssue.NetworkError or AuthIssue.HttpError or AuthIssue.WrongAddress or
                AuthIssue.Forbidden or AuthIssue.InvalidResponse)
                break;
        }
        return last;
    }

    private static List<(AuthMethod Method, string Secret)> BuildRestoreAttempts(
        ServerProfile profile, CredentialBundle bundle)
    {
        var attempts = new List<(AuthMethod, string)>();
        void Add(AuthMethod method, string? secret)
        {
            if (!string.IsNullOrWhiteSpace(secret) && attempts.All(a => a.Item2 != secret))
                attempts.Add((method, secret!));
        }

        // A user access token is the most reliable stored credential.
        if (profile.AuthMethod != AuthMethod.ApiKey) Add(AuthMethod.AccessToken, bundle.AccessToken);
        switch (profile.AuthMethod)
        {
            case AuthMethod.ApiKey: Add(AuthMethod.ApiKey, bundle.ApiKey); break;
            case AuthMethod.UserPassword: Add(AuthMethod.UserPassword, bundle.Password); break;
            case AuthMethod.AccessToken: Add(AuthMethod.AccessToken, bundle.AccessToken); break;
        }
        return attempts;
    }

    // ------------------------------------------------------------- verification

    /// <summary>
    /// Verifies a profile's credential against the server without disturbing an
    /// existing session. Uses the active client when this profile is connected,
    /// otherwise a short-lived probe client. Never throws for server errors.
    /// </summary>
    public async Task<TokenValidationResult> VerifyAsync(ServerProfile profile, string? secret = null,
        AuthMethod? method = null, CancellationToken ct = default)
    {
        if (!EmbyApiClient.TryValidateUrl(profile.Url, out var normalized, out var error))
            return TokenValidationResult.Fail(AuthIssue.WrongAddress, error);

        var authMethod = method ?? profile.AuthMethod;
        if (string.IsNullOrWhiteSpace(secret))
        {
            var bundle = _settings.LoadCredentials(profile.Id);
            secret = authMethod switch
            {
                AuthMethod.ApiKey => bundle.ApiKey,
                AuthMethod.UserPassword => bundle.AccessToken ?? bundle.Password,
                _ => bundle.AccessToken
            };
        }

        if (string.IsNullOrWhiteSpace(secret))
            return TokenValidationResult.Fail(AuthIssue.MissingCredential,
                "No stored credential for this connection. Sign in again.");

        TokenValidationResult result;
        try
        {
            if (IsConnected && Profile?.Id == profile.Id && authMethod != AuthMethod.UserPassword)
            {
                result = await Api!.ValidateCurrentCredentialAsync(ct: ct).ConfigureAwait(false);
            }
            else
            {
                using var probe = new EmbyApiClient(normalized, profile.DeviceId, _logger,
                    _settings.Current.HttpTimeoutSeconds);
                if (authMethod == AuthMethod.ApiKey)
                {
                    result = await probe.VerifyApiKeyAsync(secret, ct).ConfigureAwait(false);
                }
                else if (authMethod == AuthMethod.UserPassword && string.IsNullOrWhiteSpace(profile.UserId))
                {
                    // No token yet: verify the account itself on the probe.
                    var auth = await probe.AuthenticatePasswordAsync(
                        profile.Username ?? string.Empty, secret, ct: ct).ConfigureAwait(false);
                    result = auth.Success
                        ? TokenValidationResult.Ok(auth.SystemInfo, auth.ServerId)
                        : TokenValidationResult.Fail(auth.Issue, auth.Error ?? "Authentication failed.");
                    if (auth.Success)
                    {
                        result.User = auth.User;
                        result.UserId = auth.UserId;
                        result.Token = auth.Token;
                        result.Message = $"Account verified. Signed in as {auth.User?.Name ?? profile.Username}.";
                    }
                }
                else
                {
                    result = await probe.VerifyAccessTokenAsync(secret, profile.UserId, ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = TokenValidationResult.Fail(EmbyApiClient.Classify(ex), ex.Message);
        }

        profile.LastAttempt = DateTime.Now;
        profile.LastStatus = result.Success ? ConnectionStatus.Connected : MapStatus(result.Issue);
        profile.LastStatusMessage = result.Message;
        if (result.Success)
        {
            profile.ServerId = result.ServerId ?? profile.ServerId;
            profile.ServerName = result.ServerInfo?.ServerName ?? profile.ServerName;
            profile.ServerVersion = result.ServerInfo?.Version ?? profile.ServerVersion;
            profile.UserId = result.UserId ?? profile.UserId;
            profile.UserDisplayName = result.User?.Name ?? profile.UserDisplayName;
        }
        _settings.UpdateProfile(profile);
        return result;
    }

    // ------------------------------------------------------- server information

    /// <summary>
    /// Re-reads server, account and library information from the live API and
    /// caches it on the active profile.
    /// </summary>
    public async Task<SystemInfo?> RefreshServerInformationAsync(CancellationToken ct = default)
    {
        var api = Api;
        if (api is null || !api.IsAuthenticated) return null;

        var info = await api.GetSystemInfoAsync(ct).ConfigureAwait(false);
        if (info is not null)
        {
            ServerInfo = info;
            ServerId = info.Id;
        }

        if (!string.IsNullOrWhiteSpace(api.UserId))
        {
            try { User = await api.GetUserAsync(api.UserId!, ct).ConfigureAwait(false) ?? User; }
            catch (Exception ex) { _logger.Debug("Connection", $"User information unavailable: {ex.Message}"); }
        }

        int? libraryCount = null;
        try
        {
            var views = await api.GetUserViewsAsync(ct).ConfigureAwait(false);
            libraryCount = views?.Items?.Count;
        }
        catch (Exception ex)
        {
            _logger.Debug("Connection", $"Library discovery unavailable: {ex.Message}");
        }

        if (Profile is not null)
        {
            Profile.ServerId = ServerId ?? Profile.ServerId;
            Profile.ServerName = info?.ServerName ?? Profile.ServerName;
            Profile.ServerVersion = info?.Version ?? Profile.ServerVersion;
            Profile.UserId = api.UserId ?? Profile.UserId;
            Profile.UserDisplayName = User?.Name ?? Profile.UserDisplayName;
            if (libraryCount.HasValue) Profile.LibraryCount = libraryCount;
            _settings.UpdateProfile(Profile);
        }
        return info;
    }

    // ------------------------------------------------------------- lifecycle

    /// <summary>
    /// Attach an explicit user identity to a server-level credential. This is
    /// the supported workflow for API keys: the key never implies a user.
    /// </summary>
    public async Task<AuthResult> SelectUserAsync(string userId, CancellationToken ct = default)
    {
        var api = Api;
        if (api is null || !api.IsAuthenticated)
            return new AuthResult { Error = "Connect to the server first.", Issue = AuthIssue.MissingCredential };

        var user = AvailableUsers.FirstOrDefault(u => u.Id == userId)
                   ?? await api.GetUserAsync(userId, ct).ConfigureAwait(false);
        if (user is null)
            return new AuthResult { Error = "The selected user could not be loaded.", Issue = AuthIssue.InvalidResponse };

        api.SelectUser(user);
        User = user;
        if (Profile is not null)
        {
            Profile.UserId = user.Id;
            Profile.UserDisplayName = user.Name;
            _settings.UpdateProfile(Profile);
        }
        SetState(ConnectionStatus.Connected, $"User context: {user.Name}");
        return new AuthResult
        {
            Success = true,
            User = user,
            UserId = user.Id,
            ServerId = ServerId,
            SystemInfo = ServerInfo,
            AvailableUsers = AvailableUsers
        };
    }

    public async Task DisconnectAsync(bool revokeToken = false, bool clearSecrets = false)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var profile = Profile;
            await TearDownAsync(revokeToken).ConfigureAwait(false);

            if (profile is not null)
            {
                profile.LastStatus = ConnectionStatus.Disconnected;
                profile.LastStatusMessage = "Disconnected";
                if (clearSecrets) _settings.ClearCredentials(profile.Id);
                _settings.UpdateProfile(profile);
            }
            Profile = null;
            ServerId = null;
            ServerInfo = null;
            User = null;
            _sessionRejected = false;
            SetState(ConnectionStatus.Disconnected, "Disconnected");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reconnect the active (or a specific) profile using stored credentials.</summary>
    public async Task<AuthResult> ReconnectAsync(ServerProfile? profile = null, CancellationToken ct = default)
    {
        if (profile is not null) _settings.SetActiveProfile(profile.Id);
        return await RestoreAsync(ct).ConfigureAwait(false);
    }

    private async Task TearDownAsync(bool revokeToken)
    {
        if (Playback is not null)
        {
            try { await Playback.StopAsync().ConfigureAwait(false); }
            catch { /* ignore */ }
            Playback.Dispose();
            Playback = null;
        }
        if (WebSocket is not null)
        {
            try { await WebSocket.StopAsync().ConfigureAwait(false); }
            catch { /* ignore */ }
            WebSocket.Dispose();
            WebSocket = null;
        }
        if (Api is not null)
        {
            Api.Unauthorized -= OnApiUnauthorized;
            if (revokeToken)
            {
                try { await Api.LogoutAsync().ConfigureAwait(false); }
                catch (Exception ex) { _logger.Warning("Connection", $"Logout failed: {ex.Message}"); }
            }
            Api.Dispose();
            Api = null;
        }
    }

    private static ConnectionStatus MapStatus(AuthIssue issue) => issue switch
    {
        AuthIssue.None => ConnectionStatus.Connected,
        AuthIssue.MissingCredential => ConnectionStatus.AuthenticationRequired,
        AuthIssue.InvalidCredential or AuthIssue.RevokedCredential => ConnectionStatus.InvalidCredentials,
        AuthIssue.ServerUnreachable or AuthIssue.Timeout => ConnectionStatus.ServerUnreachable,
        _ => ConnectionStatus.ConnectionError
    };

    public void Dispose()
    {
        Playback?.Dispose();
        WebSocket?.Dispose();
        Api?.Dispose();
        _gate.Dispose();
    }
}
