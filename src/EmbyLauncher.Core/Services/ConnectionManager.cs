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
    private readonly EmbyConnectService _connectService;
    private readonly ServerDiscoveryService _discovery;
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
    /// bound WPF state is updated from <see cref="StatusChanged"/> and
    /// <see cref="StateChanged"/>, so both are raised on the UI thread when a
    /// context is available.
    /// </summary>
    public SynchronizationContext? UiContext { get; set; }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler<ConnectionStatus>? StateChanged;

    /// <summary>Emby Connect cloud client (injectable for tests).</summary>
    public EmbyConnectService ConnectService => _connectService;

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
        var context = UiContext;
        if (context is not null && SynchronizationContext.Current != context)
            context.Post(_ => StateChanged?.Invoke(this, state), null);
        else
            StateChanged?.Invoke(this, state);
        RaiseStatus(message);
    }

    /// <summary>Probe timeout kept short so trying several addresses stays responsive.</summary>
    private int ProbeTimeoutSeconds => Math.Clamp(_settings.Current.HttpTimeoutSeconds, 3, 8);

    public ConnectionManager(SettingsManager settings, AppLogger logger,
        EmbyConnectService? connectService = null, ServerDiscoveryService? discoveryService = null)
    {
        _settings = settings;
        _logger = logger;
        _connectService = connectService ?? new EmbyConnectService(logger);
        _discovery = discoveryService ?? new ServerDiscoveryService(logger);
    }

    // ------------------------------------------------------------ reachability

    /// <summary>
    /// Probes whether an Emby server answers at the given address and confirms
    /// it identifies as an Emby Server (System/Info/Public). This checks
    /// reachability/identity only; it says nothing about credentials.
    /// </summary>
    public async Task<ConnectionTestResult> TestAsync(string url, CancellationToken ct = default,
        int? timeoutSeconds = null)
    {
        if (!ServerAddress.TryValidate(url, out var normalized, out var error))
            return new ConnectionTestResult
            {
                Success = false, Url = url, Error = error, Issue = AuthIssue.WrongAddress
            };

        using var probe = new EmbyApiClient(normalized, "E2EL-Probe", _logger,
            timeoutSeconds ?? _settings.Current.HttpTimeoutSeconds);
        return await probe.TestConnectionAsync(ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------ Emby Connect

    /// <summary>
    /// Sign in to the Emby Connect cloud service and retrieve the servers
    /// linked to the account. When <paramref name="remember"/> is true the
    /// Connect session is stored in the DPAPI secret store (never plaintext).
    /// </summary>
    public async Task<ConnectSignInResult> SignInToEmbyConnectAsync(string username, string password,
        bool remember = true, CancellationToken ct = default)
    {
        var signIn = await _connectService.SignInAsync(username, password, ct).ConfigureAwait(false);
        if (!signIn.Success || signIn.Session is null) return signIn;

        if (remember && _settings.Current.RememberCredentials)
            _settings.SaveConnectSession(signIn.Session);

        try
        {
            var servers = await _connectService.GetServersAsync(signIn.Session, ct).ConfigureAwait(false);
            signIn.Servers = servers.Servers;
            if (!servers.Success)
            {
                signIn.ServersError = servers.Error;
                signIn.ServersIssue = servers.Issue;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        return signIn;
    }

    /// <summary>
    /// Load the remembered Emby Connect account (validating its token with the
    /// cloud service) and refresh its linked server list. A rejected token is
    /// cleared; a network failure keeps the stored session intact.
    /// </summary>
    public async Task<ConnectSignInResult> LoadSavedConnectAccountAsync(CancellationToken ct = default)
    {
        var stored = _settings.LoadConnectSession();
        if (stored is null)
            return new ConnectSignInResult
            {
                Issue = AuthIssue.MissingCredential,
                Error = "Sign in with your Emby Connect account to find your servers."
            };

        var user = await _connectService.GetUserAsync(stored, ct).ConfigureAwait(false);
        if (!user.Success)
        {
            if (user.Issue is AuthIssue.InvalidCredential or AuthIssue.Forbidden)
                _settings.ClearConnectSession();
            return new ConnectSignInResult
            {
                Issue = user.Issue,
                Error = user.Error ?? "The saved Emby Connect session is no longer valid. Sign in again."
            };
        }

        var session = user.Session ?? stored;
        try
        {
            var servers = await _connectService.GetServersAsync(session, ct).ConfigureAwait(false);
            return new ConnectSignInResult
            {
                Success = true,
                Session = session,
                Servers = servers.Servers,
                ServersError = servers.Success ? null : servers.Error,
                ServersIssue = servers.Success ? AuthIssue.None : servers.Issue
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
    }

    /// <summary>Sign out of Emby Connect locally (clears the stored Connect token).</summary>
    public void SignOutOfEmbyConnect()
    {
        _settings.ClearConnectSession();
        _logger.Info("EmbyConnect", "Cleared the stored Emby Connect session.");
    }

    /// <summary>
    /// LAN discovery through the documented UDP 7359 broadcast probe. Returns
    /// an empty list when no server answers; never throws for socket errors.
    /// </summary>
    public Task<IReadOnlyList<DiscoveredServer>> DiscoverServersAsync(TimeSpan timeout,
        CancellationToken ct = default) => _discovery.DiscoverAsync(timeout, ct);

    /// <summary>
    /// Probe every candidate address of each linked server. The reply is used
    /// only after its Emby server id matches the linked server's SystemId, so a
    /// changed address can never silently connect to a different server.
    /// </summary>
    public async Task ProbeConnectServersAsync(EmbyConnectSession session,
        IEnumerable<EmbyConnectServer> servers, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var tasks = servers.Select(server => ProbeConnectServerAsync(server, ct)).ToList();
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private async Task ProbeConnectServerAsync(EmbyConnectServer server, CancellationToken ct)
    {
        server.IsProbing = true;
        server.IsReachable = false;
        server.ProbeError = null;
        server.ConnectedAddress = null;
        server.DetectedName = null;
        server.ServerVersion = null;

        try
        {
            var candidates = server.CandidateAddresses().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (candidates.Count == 0)
            {
                server.ProbeError = "The Emby Connect account returned no address for this server.";
                return;
            }

            var errors = new List<string>();
            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                var probe = await TestAsync(candidate, ct, ProbeTimeoutSeconds).ConfigureAwait(false);
                if (!probe.Success)
                {
                    errors.Add(probe.Error ?? "Unreachable");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(server.SystemId) &&
                    !string.IsNullOrWhiteSpace(probe.Info?.Id) &&
                    !string.Equals(server.SystemId, probe.Info!.Id, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("The address responded with a different Emby server identity.");
                    continue;
                }

                server.IsReachable = true;
                server.ConnectedAddress = probe.Url;
                server.DetectedName = probe.Info?.ServerName;
                server.ServerVersion = probe.Info?.Version;
                server.ProbeError = null;
                return;
            }

            server.ProbeError = errors.Count > 0 ? string.Join(" ", errors.Distinct()) : "The server could not be reached.";
        }
        catch (OperationCanceledException)
        {
            server.ProbeError = "Probe cancelled.";
        }
        finally
        {
            server.IsProbing = false;
        }
    }

    /// <summary>
    /// Connect directly to a linked Emby Server using an Emby Connect session.
    ///
    /// Flow (verified against the Emby web client): try the server's reported
    /// addresses, identify the server with System/Info/Public and confirm its
    /// server id matches the linked SystemId, then exchange the server
    /// ExchangeToken for a local access token via GET /Connect/Exchange. All
    /// media/library/metadata requests then go directly to that Emby Server
    /// with the local token; Emby Connect is not used as a proxy.
    /// </summary>
    public async Task<AuthResult> ConnectViaEmbyConnectAsync(EmbyConnectSession session,
        EmbyConnectServer server, bool remember = true, CancellationToken ct = default)
    {
        if (session is null || !session.IsValid)
            return new AuthResult { Issue = AuthIssue.MissingCredential, Error = "Sign in to Emby Connect first." };
        if (server is null || string.IsNullOrWhiteSpace(server.ExchangeToken))
            return new AuthResult { Issue = AuthIssue.MissingCredential, Error = "This server has no Emby Connect exchange key. Refresh your server list and try again." };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await TearDownAsync(revokeToken: false).ConfigureAwait(false);
            Profile = null;
            ServerId = null;
            ServerInfo = null;
            User = null;
            AvailableUsers = Array.Empty<UserDto>();
            _sessionRejected = false;

            var existing = FindProfileForConnectServer(server);
            var deviceId = existing?.DeviceId is { Length: > 0 } existingDevice
                ? existingDevice
                : "E2EL-" + Environment.MachineName;

            var candidates = server.CandidateAddresses()
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (candidates.Count == 0)
            {
                const string noAddress = "The Emby Connect account returned no address for this server.";
                SetState(ConnectionStatus.ConnectionError, noAddress);
                return new AuthResult { Issue = AuthIssue.WrongAddress, Error = noAddress };
            }

            SetState(ConnectionStatus.Connecting, $"Connecting to {server.Name}...");
            AuthResult last = new() { Issue = AuthIssue.ServerUnreachable, Error = "No address for this server could be reached." };

            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!ServerAddress.TryValidate(candidate, out var normalized, out var urlError))
                {
                    last = new AuthResult { Issue = AuthIssue.WrongAddress, Error = urlError };
                    continue;
                }

                var api = new EmbyApiClient(normalized, deviceId, _logger, _settings.Current.HttpTimeoutSeconds);
                try
                {
                    SetState(ConnectionStatus.Connecting, $"Identifying Emby Server at {normalized}...");
                    var probe = await api.TestConnectionAsync(ct).ConfigureAwait(false);
                    if (!probe.Success)
                    {
                        last = new AuthResult
                        {
                            Issue = probe.Issue == AuthIssue.None ? AuthIssue.NotEmbyServer : probe.Issue,
                            Error = probe.Error
                        };
                        api.Dispose();
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(server.SystemId) &&
                        !string.IsNullOrWhiteSpace(probe.Info?.Id) &&
                        !string.Equals(server.SystemId, probe.Info!.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        last = new AuthResult
                        {
                            Issue = AuthIssue.WrongAddress,
                            Error = "The address responded with a different Emby server identity."
                        };
                        api.Dispose();
                        continue;
                    }

                    SetState(ConnectionStatus.Connecting,
                        $"Server identified: {probe.Info?.ServerName} {probe.Info?.Version}. Authenticating with Emby Connect...");
                    var auth = await api.AuthenticateConnectExchangeAsync(session.ConnectUserId, server.ExchangeToken,
                        null, ct).ConfigureAwait(false);
                    if (!auth.Success)
                    {
                        last = auth;
                        api.Dispose();
                        // An authentication/link rejection is not fixed by
                        // another address: stop trying.
                        if (auth.Issue is AuthIssue.ServerNotLinked or AuthIssue.Forbidden or
                            AuthIssue.MissingCredential or AuthIssue.InvalidCredential)
                            break;
                        continue;
                    }

                    api.Unauthorized += OnApiUnauthorized;
                    Api = api;

                    var profile = existing ?? new ServerProfile();
                    if (existing is null || string.IsNullOrWhiteSpace(existing.Name) || existing.Name == "New server")
                        profile.Name = string.IsNullOrWhiteSpace(probe.Info?.ServerName)
                            ? server.Name
                            : probe.Info!.ServerName;
                    profile.Url = normalized;
                    profile.AuthMethod = AuthMethod.AccessToken;
                    profile.IsEmbyConnect = true;
                    profile.ConnectServerId = server.ConnectServerId;
                    profile.ConnectUserId = session.ConnectUserId;
                    profile.ConnectUserName = session.UserName;
                    profile.LocalAddress = server.LocalAddress;
                    profile.RemoteAddress = server.RemoteAddress;
                    profile.RememberCredentials = remember;
                    if (string.IsNullOrWhiteSpace(profile.Username))
                        profile.Username = auth.User?.Name ?? session.UserName;

                    if (_settings.Current.RememberCredentials && remember)
                    {
                        var bundle = _settings.LoadCredentials(profile.Id);
                        bundle.ProfileId = profile.Id;
                        bundle.AccessToken = auth.Token;
                        bundle.ConnectAccessToken = session.ConnectAccessToken;
                        bundle.ConnectUserId = session.ConnectUserId;
                        bundle.ConnectExchangeToken = server.ExchangeToken;
                        bundle.ConnectServerId = server.ConnectServerId;
                        bundle.ConnectUserName = session.UserName;
                        _settings.SaveCredentials(bundle);
                        _settings.SaveConnectSession(session);
                    }

                    _logger.Info("EmbyConnect", $"Emby Connect authentication succeeded for server '{profile.Name}'.");
                    return await FinishConnectAsync(profile, auth, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    api.Dispose();
                    throw;
                }
                catch (Exception ex)
                {
                    api.Dispose();
                    last = new AuthResult
                    {
                        Issue = EmbyApiClient.Classify(ex),
                        Error = ex.Message
                    };
                }
            }

            // Every candidate failed.
            if (existing is not null)
            {
                existing.LastAttempt = DateTime.Now;
                existing.LastStatus = MapStatus(last.Issue);
                existing.LastStatusMessage = last.Error;
                _settings.UpdateProfile(existing);
            }
            SetState(MapStatus(last.Issue), last.Error ?? "The Emby server could not be reached.");
            _logger.Warning("EmbyConnect", $"Connect to Emby server '{server.Name}' failed: {last.Error}");
            return last;
        }
        finally
        {
            _gate.Release();
        }
    }

    private ServerProfile? FindProfileForConnectServer(EmbyConnectServer server)
    {
        if (!string.IsNullOrWhiteSpace(server.SystemId))
        {
            var bySystem = _settings.Current.Profiles.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.ServerId) &&
                string.Equals(p.ServerId, server.SystemId, StringComparison.OrdinalIgnoreCase));
            if (bySystem is not null) return bySystem;
        }
        if (!string.IsNullOrWhiteSpace(server.ConnectServerId))
        {
            var byConnect = _settings.Current.Profiles.FirstOrDefault(p =>
                !string.IsNullOrWhiteSpace(p.ConnectServerId) &&
                string.Equals(p.ConnectServerId, server.ConnectServerId, StringComparison.OrdinalIgnoreCase));
            if (byConnect is not null) return byConnect;
        }
        return null;
    }

    /// <summary>Re-exchange a stored Emby Connect exchange key for a fresh local token.</summary>
    private Task<AuthResult> ReconnectViaStoredConnectAsync(ServerProfile profile, CredentialBundle bundle,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(bundle.ConnectExchangeToken) ||
            string.IsNullOrWhiteSpace(bundle.ConnectUserId) ||
            string.IsNullOrWhiteSpace(bundle.ConnectAccessToken))
            return Task.FromResult(new AuthResult
            {
                Issue = AuthIssue.InvalidCredential,
                Error = "The Emby Connect sign-in for this server has expired. Sign in to Emby Connect again."
            });

        var session = new EmbyConnectSession
        {
            ConnectUserId = bundle.ConnectUserId!,
            ConnectAccessToken = bundle.ConnectAccessToken!,
            UserName = bundle.ConnectUserName ?? profile.ConnectUserName ?? profile.Username ?? string.Empty,
            DisplayName = bundle.ConnectUserName ?? profile.ConnectUserName,
            DateLastAccessed = DateTime.UtcNow
        };
        var server = new EmbyConnectServer
        {
            ConnectServerId = bundle.ConnectServerId ?? profile.ConnectServerId ?? string.Empty,
            SystemId = profile.ServerId ?? string.Empty,
            Name = profile.ServerName ?? profile.Name,
            ExchangeToken = bundle.ConnectExchangeToken!,
            LocalAddress = profile.LocalAddress,
            RemoteAddress = profile.RemoteAddress,
            ManualAddress = profile.Url
        };
        return ConnectViaEmbyConnectAsync(session, server, profile.RememberCredentials, ct);
    }

    // -------------------------------------------------------------- connecting

    public Task<AuthResult> ConnectAsync(ServerProfile profile, string secret, CancellationToken ct = default) =>
        ConnectCoreAsync(profile, secret, profile.AuthMethod, ct);

    private async Task<AuthResult> ConnectCoreAsync(ServerProfile profile, string secret,
        AuthMethod method, CancellationToken ct)
    {
        if (!ServerAddress.TryValidate(profile.Url, out var normalized, out var error))
            return new AuthResult { Error = error, Issue = AuthIssue.WrongAddress };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Duplicate-connection shortcut: only reuse an existing session when
            // the supplied credential also validates; never return success for
            // an arbitrary secret on an already-connected profile.
            if (IsConnected && Profile is not null &&
                Profile.Id == profile.Id &&
                string.Equals(ServerAddress.Normalize(Profile.Url), normalized, StringComparison.OrdinalIgnoreCase))
            {
                var check = await VerifyAsync(profile, secret, method, ct, updateProfile: false).ConfigureAwait(false);
                if (!check.Success)
                    return new AuthResult { Success = false, Issue = check.Issue, Error = check.Message };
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
            var api = new EmbyApiClient(normalized, profile.DeviceId, _logger, _settings.Current.HttpTimeoutSeconds);
            Api = api;
            api.Unauthorized += OnApiUnauthorized;

            SetState(ConnectionStatus.Connecting, $"Connecting to {normalized}...");

            // Preflight: identify the Emby server before any credential is
            // sent. This request is anonymous.
            var probe = await api.TestConnectionAsync(ct).ConfigureAwait(false);
            if (!probe.Success)
            {
                var issue = probe.Issue == AuthIssue.None ? AuthIssue.NotEmbyServer : probe.Issue;
                var message = probe.Error ?? "The server could not be identified as an Emby Server.";
                api.Unauthorized -= OnApiUnauthorized;
                api.Dispose();
                Api = null;
                profile.LastAttempt = DateTime.Now;
                profile.LastStatus = MapStatus(issue);
                profile.LastStatusMessage = message;
                _settings.UpdateProfile(profile);
                SetState(profile.LastStatus, message);
                _logger.Warning("Connection", $"Connect failed before authentication: {message}");
                return new AuthResult { Success = false, Issue = issue, Error = message };
            }

            SetState(ConnectionStatus.Connecting,
                $"Server identified: {probe.Info?.ServerName} {probe.Info?.Version}. Authenticating...");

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

            return await FinishConnectAsync(profile, result, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled by the user: leave profile/secrets intact, clear a
            // half-created client and report a neutral disconnected state.
            if (Api is not null)
            {
                Api.Unauthorized -= OnApiUnauthorized;
                Api.Dispose();
                Api = null;
            }
            if (Profile is null)
                SetState(ConnectionStatus.Disconnected, "Connection cancelled.");
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Common post-authentication path: persist identity, start services, publish state.</summary>
    private async Task<AuthResult> FinishConnectAsync(ServerProfile profile, AuthResult result,
        CancellationToken ct)
    {
        SetState(ConnectionStatus.Connecting, "Loading user information...");
        Profile = profile;
        ServerId = result.ServerId ?? result.SystemInfo?.Id ?? result.User?.ServerId;
        ServerInfo = result.SystemInfo;
        User = result.User;
        AvailableUsers = result.AvailableUsers;

        profile.UserId = result.UserId ?? result.User?.Id ?? profile.UserId;
        profile.UserDisplayName = result.User?.Name ?? profile.UserDisplayName;
        if (string.IsNullOrWhiteSpace(profile.Username) && !string.IsNullOrWhiteSpace(result.User?.Name))
            profile.Username = result.User!.Name;
        profile.ServerId = ServerId;
        profile.ServerName = result.SystemInfo?.ServerName ?? profile.ServerName;
        profile.ServerVersion = result.SystemInfo?.Version ?? profile.ServerVersion;
        profile.LastConnected = DateTime.Now;
        profile.LastAttempt = profile.LastConnected;
        profile.LastStatus = ConnectionStatus.Connected;
        profile.LastStatusMessage = "Connected";

        _settings.AddOrUpdateProfile(profile);
        _logger.Info("Connection", "Connect: authentication succeeded; initializing services.");

        InitializeServices(profile);

        SetState(ConnectionStatus.Connected, "Connected");
        _logger.Info("Connection", $"Connected to {profile.Name} as {result.User?.Name ?? profile.Username ?? "user"}.");
        await Task.CompletedTask.ConfigureAwait(false);
        return result;
    }

    private void InitializeServices(ServerProfile profile)
    {
        if (Api is null) return;

        WebSocket = new WebSocketManager(Api, _logger, profile.DeviceId)
        {
            ReconnectIntervalSeconds = _settings.Current.ReconnectIntervalSeconds
        };
        WebSocket.StatusChanged += (_, status) => RaiseStatus("WebSocket: " + status);
        WebSocket.AccessDenied += OnWebSocketAccessDenied;
        WebSocket.Start();
        _logger.Info("Connection", "Connect: WebSocket started.");

        Playback = new PlaybackManager(Api, WebSocket, _logger, _settings);
        Playback.StateChanged += (_, e) => RaiseStatus($"Playback: {e.State}");
        _logger.Info("Connection", "Connect: playback manager ready.");
    }

    private void OnWebSocketAccessDenied(object? sender, string message) => OnApiUnauthorized(sender, message);

    private void OnApiUnauthorized(object? sender, string message)
    {
        // A 401 during an authentication attempt is a failed login, handled by
        // the auth result. Only an established session can expire; ignore
        // unauthorized events while connecting or disconnected.
        if (State != ConnectionStatus.Connected || Profile is null) return;

        _sessionRejected = true;
        SetState(ConnectionStatus.AuthenticationRequired, message);
        Profile.LastStatus = ConnectionStatus.AuthenticationRequired;
        Profile.LastStatusMessage = message;
        _settings.UpdateProfile(Profile);
        SessionExpired?.Invoke(this, message);
    }

    // --------------------------------------------------------------- restoring

    /// <summary>
    /// Restore the active profile on startup. Prefers the stored access token,
    /// then the credential of the saved method. When a stored local token is
    /// rejected and an Emby Connect exchange key is available, a fresh local
    /// token is obtained via the server's Connect/Exchange endpoint. A rejected
    /// credential marks the profile as needing re-authentication; it is never
    /// deleted. An offline server keeps the profile and its secrets untouched.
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
            if (HasConnectLink(bundle))
                return await ReconnectViaStoredConnectAsync(profile, bundle, ct).ConfigureAwait(false);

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
                AuthIssue.Forbidden or AuthIssue.InvalidResponse or AuthIssue.NotEmbyServer or
                AuthIssue.TlsError)
                break;
        }

        if (!last.Success && HasConnectLink(bundle) &&
            last.Issue is (AuthIssue.InvalidCredential or AuthIssue.RevokedCredential or AuthIssue.MissingCredential))
        {
            var refreshed = _settings.LoadCredentials(profile.Id);
            var viaConnect = await ReconnectViaStoredConnectAsync(profile, refreshed, ct).ConfigureAwait(false);
            if (viaConnect.Success) return viaConnect;
            last = viaConnect;
        }
        return last;
    }

    private static bool HasConnectLink(CredentialBundle bundle) =>
        !string.IsNullOrWhiteSpace(bundle.ConnectUserId) &&
        !string.IsNullOrWhiteSpace(bundle.ConnectAccessToken) &&
        !string.IsNullOrWhiteSpace(bundle.ConnectExchangeToken);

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
        AuthMethod? method = null, CancellationToken ct = default, bool updateProfile = true)
    {
        if (!ServerAddress.TryValidate(profile.Url, out var normalized, out var error))
            return TokenValidationResult.Fail(AuthIssue.WrongAddress, error);

        var authMethod = method ?? profile.AuthMethod;
        if (string.IsNullOrWhiteSpace(secret))
        {
            var bundle = _settings.LoadCredentials(profile.Id);
            if (authMethod == AuthMethod.ApiKey)
            {
                secret = bundle.ApiKey;
            }
            else if (authMethod == AuthMethod.UserPassword)
            {
                if (!string.IsNullOrWhiteSpace(bundle.Password))
                {
                    secret = bundle.Password;
                }
                else if (!string.IsNullOrWhiteSpace(bundle.AccessToken))
                {
                    secret = bundle.AccessToken;
                    authMethod = AuthMethod.AccessToken;
                }
            }
            else
            {
                secret = bundle.AccessToken;
            }
        }

        if (string.IsNullOrWhiteSpace(secret))
            return TokenValidationResult.Fail(AuthIssue.MissingCredential,
                "No stored credential for this connection. Sign in again.");

        TokenValidationResult result;
        try
        {
            if (IsConnected && Profile?.Id == profile.Id && authMethod != AuthMethod.UserPassword &&
                string.Equals(secret, Api?.Token, StringComparison.Ordinal))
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
                else if (authMethod == AuthMethod.UserPassword)
                {
                    var auth = await probe.AuthenticatePasswordAsync(
                        profile.Username ?? string.Empty, secret, ct: ct).ConfigureAwait(false);
                    if (auth.Success)
                    {
                        result = TokenValidationResult.Ok(auth.SystemInfo, auth.ServerId);
                        result.User = auth.User;
                        result.UserId = auth.UserId;
                        result.Token = auth.Token;
                        result.Message = $"Account verified. Signed in as {auth.User?.Name ?? profile.Username}.";
                    }
                    else
                    {
                        result = TokenValidationResult.Fail(auth.Issue, auth.Error ?? "Authentication failed.");
                    }
                }
                else
                {
                    result = await probe.VerifyAccessTokenAsync(secret, profile.UserId, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = TokenValidationResult.Fail(EmbyApiClient.Classify(ex), ex.Message);
        }

        if (updateProfile)
        {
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
        }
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
            WebSocket.AccessDenied -= OnWebSocketAccessDenied;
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
        AuthIssue.InvalidCredential or AuthIssue.RevokedCredential or AuthIssue.ServerNotLinked
            => ConnectionStatus.InvalidCredentials,
        AuthIssue.ServerUnreachable or AuthIssue.Timeout => ConnectionStatus.ServerUnreachable,
        AuthIssue.NotEmbyServer => ConnectionStatus.NotEmbyServer,
        AuthIssue.TlsError => ConnectionStatus.TlsError,
        AuthIssue.Forbidden => ConnectionStatus.NotAuthorized,
        _ => ConnectionStatus.ConnectionError
    };

    public void Dispose()
    {
        Playback?.Dispose();
        WebSocket?.Dispose();
        Api?.Dispose();
        _connectService.Dispose();
        _gate.Dispose();
    }
}
