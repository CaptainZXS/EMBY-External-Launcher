using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
    private readonly SemaphoreSlim _restoreGate = new(1, 1);

    private bool _sessionRejected;
    private string? _activeAccountKey;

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

    /// <summary>
    /// True only for the development Demo Mode session (local loopback demo
    /// server). Never saved to settings or credentials.
    /// </summary>
    public bool IsDemoMode { get; private set; }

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
        {
            var saved = _settings.SaveConnectSession(signIn.Session);
            if (!saved.Success) _logger.Warning("EmbyConnect", "Connect session could not be saved: " + saved.Error);
        }
        else
        {
            // Explicitly unchecking "remember" must remove any older saved
            // Connect session instead of leaving it on disk.
            _settings.ClearConnectSession();
        }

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
                : "E2EL-" + Guid.NewGuid().ToString("N");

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

                    var shouldRemember = _settings.Current.RememberCredentials && remember;
                    profile.RememberCredentials = remember;
                    if (shouldRemember)
                    {
                        var bundle = _settings.LoadCredentials(profile.Id);
                        bundle.ProfileId = profile.Id;
                        bundle.AccessToken = auth.Token;
                        bundle.ConnectAccessToken = session.ConnectAccessToken;
                        bundle.ConnectUserId = session.ConnectUserId;
                        bundle.ConnectExchangeToken = server.ExchangeToken;
                        bundle.ConnectServerId = server.ConnectServerId;
                        bundle.ConnectUserName = session.UserName;
                        var saved = _settings.SaveCredentials(bundle);
                        if (!saved.Success) _logger.Warning("EmbyConnect", "Credentials could not be saved: " + saved.Error);
                        var connectSaved = _settings.SaveConnectSession(session);
                        if (!connectSaved.Success) _logger.Warning("EmbyConnect", "Connect session could not be saved: " + connectSaved.Error);
                    }
                    else
                    {
                        _settings.ClearCredentials(profile.Id);
                        _settings.ClearConnectSession();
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

            _sessionRejected = false;
            var api = new EmbyApiClient(normalized, profile.DeviceId, _logger, _settings.Current.HttpTimeoutSeconds);
            Api = api;
            api.Unauthorized += OnApiUnauthorized;

            SetState(ConnectionStatus.Connecting, $"Connecting to {normalized}...");
            _logger.Info("Connection",
                $"Connect: starting profile='{profile.Name}' method={method} endpoint={SanitizeEndpoint(normalized)} expectedServerId='{profile.ServerId ?? "(none)"}'");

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
                _logger.Warning("Connection",
                    $"Connect failed before authentication: issue={issue} endpoint={SanitizeEndpoint(normalized)} error={message}");
                return new AuthResult { Success = false, Issue = issue, Error = message };
            }

            // A saved connection is bound to its stable Emby server id. Never
            // send its credentials to an endpoint that identifies as a
            // different Emby server.
            if (!ServerIdentityMatches(profile.ServerId, probe.Info?.Id))
            {
                const string mismatch = "The server at this address identifies as a different Emby server than the saved connection. The saved connection was not changed.";
                api.Unauthorized -= OnApiUnauthorized;
                api.Dispose();
                Api = null;
                profile.LastAttempt = DateTime.Now;
                profile.LastStatus = ConnectionStatus.ServerIdentityMismatch;
                profile.LastStatusMessage = mismatch;
                _settings.UpdateProfile(profile);
                SetState(ConnectionStatus.ServerIdentityMismatch, mismatch);
                _logger.Warning("Connection",
                    $"Connect rejected: server identity mismatch profile='{profile.Name}' expectedServerId='{profile.ServerId ?? "(none)"}' receivedServerId='{probe.Info?.Id ?? "(none)"}' endpoint={SanitizeEndpoint(normalized)}");
                return new AuthResult { Success = false, Issue = AuthIssue.ServerIdentityMismatch, Error = mismatch };
            }

            // Only update the saved URL after the endpoint has been verified
            // as an Emby server (and, when known, the expected server identity).
            profile.Url = normalized;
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
                // Never persist a wizard edit or new profile merely because its
                // authentication failed; existing saved profiles may record
                // their last attempt status.
                if (!profile.IsPending && _settings.FindProfile(profile.Id) is not null)
                    _settings.UpdateProfile(profile);

                Api.Unauthorized -= OnApiUnauthorized;
                Api.Dispose();
                Api = null;
                SetState(profile.LastStatus, result.Error ?? "Authentication failed.");
                _logger.Warning("Connection",
                    $"Connect failed: issue={result.Issue} endpoint={SanitizeEndpoint(normalized)} error={result.Error}");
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
                var saved = _settings.SaveCredentials(bundle);
                if (!saved.Success) _logger.Warning("Connection", "Credentials could not be saved: " + saved.Error);
            }
            else
            {
                // The user opted out of remembering credentials (or the global
                // policy is off). Remove any older stored credential for this
                // profile instead of leaving it silently on disk.
                var cleared = _settings.ClearCredentials(profile.Id);
                if (!cleared.Success) _logger.Warning("Connection", "Stored credentials could not be cleared: " + cleared.Error);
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
        profile.IsPending = false;

        var save = _settings.AddOrUpdateProfile(profile);
        if (!save.Success)
            _logger.Error("Connection", "Authenticated but could not persist the saved profile: " + save.Error);
        if (!(_settings.Current.RememberCredentials && profile.RememberCredentials))
        {
            var cleared = _settings.ClearCredentials(profile.Id);
            if (!cleared.Success) _logger.Warning("Connection", "Credentials could not be cleared for remember-off profile: " + cleared.Error);
        }

        var accountKey = (ServerId ?? profile.ServerId ?? profile.Url) + "|" + (profile.UserId ?? profile.Username ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(_activeAccountKey) &&
            !string.Equals(_activeAccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
        {
            // Prevent artwork from the previous account/server remaining in the
            // active view after switching accounts.
            ImageCacheMaintenance.Clear(_settings.CacheDirectory, _logger);
        }
        _activeAccountKey = accountKey;
        _settings.ActivatePreferenceScope(profile, ServerId, profile.UserId);
        _settings.RecordEmbySync();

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
    /// <summary>
    /// Development-only Demo Mode: connects to an in-process loopback demo
    /// server that serves generated sample content. It never requests user
    /// credentials, never contacts a remote server and never writes to the
    /// user's saved profiles, credentials or library data.
    /// </summary>
    public async Task<AuthResult> ConnectDemoAsync(string baseUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || !uri.IsLoopback)
            return new AuthResult { Success = false, Error = "Demo Mode only allows a loopback demo server." };
        if (!ServerAddress.TryValidate(baseUrl, out var normalized, out var error))
            return new AuthResult { Success = false, Error = error, Issue = AuthIssue.WrongAddress };

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await TearDownAsync(revokeToken: false).ConfigureAwait(false);
            IsDemoMode = false;
            Profile = null;
            ServerId = null;
            ServerInfo = null;
            User = null;
            AvailableUsers = Array.Empty<UserDto>();
            _sessionRejected = false;

            var deviceId = "EMBY-DEMO-" + Guid.NewGuid().ToString("N")[..8];
            var profile = new ServerProfile
            {
                Id = "demo-local",
                Name = "Aurora Cinema (Demo)",
                Url = normalized,
                DeviceId = deviceId,
                RememberCredentials = false,
                IsPending = true
            };
            var api = new EmbyApiClient(normalized, deviceId, _logger, _settings.Current.HttpTimeoutSeconds);
            Api = api;
            api.Unauthorized += OnApiUnauthorized;
            api.AttachDemoSession("demo-local-token", "demo-user");

            var info = await api.GetSystemInfoAsync(ct).ConfigureAwait(false);
            var user = await api.GetUserAsync("demo-user", ct).ConfigureAwait(false);
            if (info is null || user is null)
            {
                api.Unauthorized -= OnApiUnauthorized;
                api.Dispose();
                Api = null;
                SetState(ConnectionStatus.ConnectionError, "Demo server did not return system information.");
                return new AuthResult { Success = false, Issue = AuthIssue.InvalidResponse, Error = "Demo server unavailable." };
            }

            profile.Username = user.Name;
            profile.UserDisplayName = user.Name;
            profile.UserId = user.Id;
            profile.ServerId = info.Id;
            profile.ServerName = info.ServerName;
            profile.ServerVersion = info.Version;
            profile.LastConnected = DateTime.Now;
            profile.LastAttempt = DateTime.Now;
            profile.LastStatus = ConnectionStatus.Connected;
            profile.LastStatusMessage = "Demo Mode";
            profile.IsPending = false;

            Profile = profile;
            ServerId = info.Id;
            ServerInfo = info;
            User = user;
            AvailableUsers = new[] { user };
            IsDemoMode = true;

            // Playback manager requires the WebSocket dependency but the demo
            // server is HTTP-only; the socket is intentionally not started.
            WebSocket = new WebSocketManager(api, _logger, deviceId);
            Playback = new PlaybackManager(api, WebSocket, _logger, _settings);
            Playback.StateChanged += (_, e) => RaiseStatus($"Playback: {e.State}");

            _logger.Info("Demo", "Demo Mode session established against the local loopback demo server.");
            SetState(ConnectionStatus.Connected, "Connected (Demo Mode)");
            return new AuthResult
            {
                Success = true,
                User = user,
                UserId = user.Id,
                ServerId = info.Id,
                SystemInfo = info,
                Token = "demo-local-token",
                AvailableUsers = AvailableUsers
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warning("Demo", $"Demo Mode connection failed: {ex.Message}");
            await TearDownAsync(revokeToken: false).ConfigureAwait(false);
            SetState(ConnectionStatus.ConnectionError, "Demo Mode could not start.");
            return new AuthResult { Success = false, Error = "Demo Mode could not start: " + ex.Message };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AuthResult> RestoreAsync(CancellationToken ct = default)
    {
        await _restoreGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RestoreCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    private async Task<AuthResult> RestoreCoreAsync(CancellationToken ct, ServerProfile? explicitProfile = null)
    {
        var profile = explicitProfile
                      ?? _settings.ActiveProfile
                      ?? _settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                      ?? _settings.Current.Profiles.FirstOrDefault();
        if (profile is null)
            return new AuthResult { Error = "No saved server profile.", Issue = AuthIssue.MissingCredential };

        _logger.Info("Connection",
            $"Restore: start profile='{profile.Name}' serverId='{profile.ServerId ?? "(none)"}' endpoint={SanitizeEndpoint(profile.Url)} authMethod={profile.AuthMethod} remember={_settings.Current.RememberCredentials}");

        if (_settings.SecretsLoadFailed)
        {
            const string message = "Stored credentials could not be decrypted. Sign in again to reconnect.";
            SetState(ConnectionStatus.AuthenticationRequired, message);
            return new AuthResult { Error = message, Issue = AuthIssue.MissingCredential };
        }
        if (!_settings.Current.RememberCredentials || !profile.RememberCredentials)
        {
            // Do not retain secrets that contradict the current retention choice.
            _settings.ClearCredentials(profile.Id);
            profile.LastAttempt = DateTime.Now;
            profile.LastStatus = ConnectionStatus.AuthenticationRequired;
            profile.LastStatusMessage = "Credential retention is disabled for this account. Sign in again.";
            _settings.UpdateProfile(profile);
            SetState(ConnectionStatus.AuthenticationRequired, profile.LastStatusMessage);
            return new AuthResult { Error = profile.LastStatusMessage, Issue = AuthIssue.MissingCredential };
        }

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
            _logger.Warning("Connection", "Restore: no stored credential for the saved profile.");
            return new AuthResult { Error = profile.LastStatusMessage, Issue = AuthIssue.MissingCredential };
        }

        AuthResult last = new() { Error = "Could not restore the session.", Issue = AuthIssue.MissingCredential };

        // Primary attempt: check the saved endpoint directly. A short
        // reachability probe avoids waiting for the full request timeout when
        // the saved IP is stale, and lets endpoint recovery start promptly.
        ConnectionTestResult? savedProbe = null;
        if (ServerAddress.TryValidate(profile.Url, out var savedNormalized, out _))
        {
            try
            {
                _logger.Info("Connection",
                    $"Restore: probing saved endpoint={SanitizeEndpoint(savedNormalized)} timeoutSeconds={ProbeTimeoutSeconds}");
                savedProbe = await TestAsync(savedNormalized, ct, ProbeTimeoutSeconds).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning("Connection",
                    $"Restore: saved endpoint probe error ({ex.GetType().Name}): {ex.Message}");
            }
        }

        if (savedProbe is not null && !savedProbe.Success)
        {
            var issue = savedProbe.Issue == AuthIssue.None ? AuthIssue.NotEmbyServer : savedProbe.Issue;
            var message = savedProbe.Error ?? "The saved server endpoint could not be reached.";
            last = new AuthResult { Success = false, Issue = issue, Error = message };
            profile.LastAttempt = DateTime.Now;
            profile.LastStatus = MapStatus(issue);
            profile.LastStatusMessage = message;
            _settings.UpdateProfile(profile);
            _logger.Warning("Connection",
                $"Restore: saved endpoint unavailable issue={issue} endpoint={SanitizeEndpoint(profile.Url)} error={message}");
        }
        else
        {
            foreach (var (method, secret) in attempts)
            {
                _logger.Info("Connection",
                    $"Restore: direct authentication attempt method={method} endpoint={SanitizeEndpoint(profile.Url)}");
                last = await ConnectCoreAsync(profile, secret, method, ct).ConfigureAwait(false);
                if (last.Success)
                {
                    _logger.Info("Connection",
                        $"Restore: succeeded directly profile='{profile.Name}' serverId='{profile.ServerId ?? "(none)"}' endpoint={SanitizeEndpoint(profile.Url)}");
                    return last;
                }

                // A network/address/problem is not fixed by another credential:
                // stop and keep the profile intact for a later retry/recovery.
                if (last.Issue is AuthIssue.ServerUnreachable or AuthIssue.Timeout or
                    AuthIssue.NetworkError or AuthIssue.HttpError or AuthIssue.WrongAddress or
                    AuthIssue.Forbidden or AuthIssue.InvalidResponse or AuthIssue.NotEmbyServer or
                    AuthIssue.TlsError or AuthIssue.ServerIdentityMismatch)
                    break;
            }
        }

        // The saved endpoint failed. Recover it through LAN discovery (matching
        // the stable Emby server id) and/or a local loopback probe, then retry
        // the saved credential without asking the user for credentials again.
        if (!last.Success && IsEndpointRecoverable(last.Issue))
        {
            _logger.Info("Connection",
                $"Restore: direct connection failed issue={last.Issue} endpoint={SanitizeEndpoint(profile.Url)} error={last.Error}; attempting endpoint recovery");
            var recovered = await TryRecoverEndpointAndConnectAsync(profile, attempts, ct).ConfigureAwait(false);
            if (recovered is not null)
            {
                last = recovered;
                if (last.Success)
                {
                    _logger.Info("Connection",
                        $"Restore: succeeded after endpoint recovery profile='{profile.Name}' serverId='{profile.ServerId ?? "(none)"}' endpoint={SanitizeEndpoint(profile.Url)}");
                    return last;
                }
            }
        }

        if (!last.Success && HasConnectLink(bundle) &&
            last.Issue is (AuthIssue.InvalidCredential or AuthIssue.RevokedCredential or AuthIssue.MissingCredential))
        {
            var refreshed = _settings.LoadCredentials(profile.Id);
            var viaConnect = await ReconnectViaStoredConnectAsync(profile, refreshed, ct).ConfigureAwait(false);
            if (viaConnect.Success) return viaConnect;
            last = viaConnect;
        }

        _logger.Info("Connection",
            $"Restore: finished success={last.Success} issue={last.Issue} serverId='{profile.ServerId ?? "(none)"}' endpoint={SanitizeEndpoint(profile.Url)} error={last.Error}");
        return last;
    }

    private static bool IsEndpointRecoverable(AuthIssue issue) => issue is
        AuthIssue.ServerUnreachable or AuthIssue.Timeout or AuthIssue.NetworkError or
        AuthIssue.WrongAddress or AuthIssue.HttpError or AuthIssue.NotEmbyServer or
        AuthIssue.TlsError or AuthIssue.InvalidResponse or AuthIssue.ServerIdentityMismatch;

    private static bool ServerIdentityMatches(string? expectedServerId, string? actualServerId)
    {
        if (string.IsNullOrWhiteSpace(expectedServerId) || string.IsNullOrWhiteSpace(actualServerId))
            return true;
        return string.Equals(expectedServerId.Trim(), actualServerId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeEndpoint(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "(none)";
        if (!Uri.TryCreate(ServerAddress.Normalize(url), UriKind.Absolute, out var uri))
            return "(invalid)";
        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port;
        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme}://{uri.Host}{port}{path}";
    }

    private static string HostOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        return Uri.TryCreate(ServerAddress.Normalize(url), UriKind.Absolute, out var uri)
            ? uri.Host
            : string.Empty;
    }

    private static bool IsLoopbackFallbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("127.0.0.1", StringComparison.Ordinal) ||
            host.Equals("::1", StringComparison.Ordinal) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return true;
        if (IPAddress.TryParse(host, out var address))
        {
            if (IPAddress.IsLoopback(address)) return true;
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = address.GetAddressBytes();
                if (bytes[0] == 10) return true;
                if (bytes[0] == 192 && bytes[1] == 168) return true;
                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
                if (bytes[0] == 169 && bytes[1] == 254) return true;
            }
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal;
        }
        // Bare local hostname without a DNS suffix.
        return !host.Contains('.');
    }

    private static bool IsLocalMachineAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (!IPAddress.TryParse(address.Trim('[', ']'), out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.Equals(ip)) return true;
                }
            }
        }
        catch
        {
            // Network interface enumeration is best-effort.
        }
        return false;
    }

    private async Task<AuthResult?> TryRecoverEndpointAndConnectAsync(ServerProfile profile,
        IReadOnlyList<(AuthMethod Method, string Secret)> attempts, CancellationToken ct)
    {
        var hasStableId = !string.IsNullOrWhiteSpace(profile.ServerId);
        var expectedName = (profile.ServerName ?? profile.Name ?? string.Empty).Trim();
        if (!hasStableId && string.IsNullOrWhiteSpace(expectedName))
        {
            _logger.Info("Connection", "Restore: endpoint recovery skipped (profile has neither server id nor name)");
            return null;
        }

        var savedNorm = ServerAddress.TryValidate(profile.Url, out var normalizedSaved, out _)
            ? normalizedSaved
            : profile.Url;
        var candidates = new List<string>();
        void AddCandidate(string? url, string source)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            if (!ServerAddress.TryValidate(url, out var normalized, out _)) return;
            if (string.Equals(normalized, savedNorm, StringComparison.OrdinalIgnoreCase)) return;
            if (candidates.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return;
            candidates.Add(normalized);
            _logger.Info("Connection",
                $"Restore: candidate endpoint={SanitizeEndpoint(normalized)} source={source}");
        }
        void AddLoopback(string sourceUrl, string source)
        {
            if (!Uri.TryCreate(ServerAddress.Normalize(sourceUrl), UriKind.Absolute, out var uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
            var builder = new UriBuilder(uri) { Host = "127.0.0.1" };
            AddCandidate(builder.Uri.GetLeftPart(UriPartial.Path), source);
        }

        try
        {
            _logger.Info("Connection", $"Restore: running LAN discovery for saved server id '{profile.ServerId}'");
            var discovered = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            _logger.Info("Connection", $"Restore: discovery returned {discovered.Count} server(s)");
            foreach (var server in discovered)
            {
                var idMatch = hasStableId &&
                    string.Equals(server.Id?.Trim(), profile.ServerId!.Trim(), StringComparison.OrdinalIgnoreCase);
                var nameMatch = !idMatch && !string.IsNullOrWhiteSpace(expectedName) &&
                    string.Equals((server.Name ?? string.Empty).Trim(), expectedName, StringComparison.OrdinalIgnoreCase);
                if (!idMatch && !nameMatch) continue;
                _logger.Info("Connection",
                    $"Restore: discovery matched saved profile by {(idMatch ? "server id" : "name")} '{server.Name}' ({server.Id}) endpoint={SanitizeEndpoint(server.Url)}");
                AddCandidate(server.Url, idMatch ? "discovery-id" : "discovery-name");
                AddCandidate(server.Address, idMatch ? "discovery-reported-address" : "discovery-name-reported-address");
                if (IsLocalMachineAddress(server.EndpointAddress) ||
                    IsLocalMachineAddress(HostOf(server.Url)))
                    AddLoopback(server.Url, "discovered-local-loopback");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warning("Connection", $"Restore: discovery failed ({ex.GetType().Name}): {ex.Message}");
        }

        // The server may be running on this Windows machine behind a stale LAN
        // address. Probing loopback is safe because the server id is verified
        // before the saved credential is used.
        if (ServerAddress.TryValidate(profile.Url, out var currentNorm, out _) &&
            IsLoopbackFallbackHost(HostOf(currentNorm)))
            AddLoopback(currentNorm, "saved-private-loopback");

        if (candidates.Count == 0)
        {
            _logger.Info("Connection", "Restore: no alternative endpoint candidates found");
            return null;
        }

        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            _logger.Info("Connection",
                $"Restore: probing candidate endpoint={SanitizeEndpoint(candidate)} for saved server id '{profile.ServerId}'");
            ConnectionTestResult probe;
            try
            {
                using var probeClient = new EmbyApiClient(candidate, profile.DeviceId, _logger, ProbeTimeoutSeconds);
                probe = await probeClient.TestConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning("Connection",
                    $"Restore: candidate probe error endpoint={SanitizeEndpoint(candidate)}: {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            if (!probe.Success)
            {
                _logger.Info("Connection",
                    $"Restore: candidate rejected endpoint={SanitizeEndpoint(candidate)} issue={probe.Issue} error={probe.Error}");
                continue;
            }
            if (!ServerIdentityMatches(profile.ServerId, probe.Info?.Id))
            {
                _logger.Warning("Connection",
                    $"Restore: candidate rejected (server identity mismatch) endpoint={SanitizeEndpoint(candidate)} expected='{profile.ServerId}' received='{probe.Info?.Id ?? "(none)"}'");
                continue;
            }

            // Name-only matches are a secondary signal: commit the new address
            // and server identity only after the saved credential authenticates.
            var previousUrl = profile.Url;
            var previousId = profile.ServerId;
            profile.Url = candidate;
            if (hasStableId)
            {
                profile.ServerId = probe.Info?.Id ?? profile.ServerId;
                profile.ServerName = probe.Info?.ServerName ?? profile.ServerName;
                profile.ServerVersion = probe.Info?.Version ?? profile.ServerVersion;
                _logger.Info("Connection",
                    $"Restore: endpoint verified serverId='{profile.ServerId}' name='{profile.ServerName}' oldEndpoint={SanitizeEndpoint(previousUrl)} newEndpoint={SanitizeEndpoint(candidate)}; saving and retrying saved credential");
                _settings.UpdateProfile(profile);
            }

            AuthResult? retryLast = null;
            foreach (var (method, secret) in attempts)
            {
                _logger.Info("Connection",
                    $"Restore: retrying saved credential method={method} endpoint={SanitizeEndpoint(profile.Url)}");
                var retry = await ConnectCoreAsync(profile, secret, method, ct).ConfigureAwait(false);
                retryLast = retry;
                if (retry.Success)
                {
                    if (!hasStableId)
                    {
                        profile.ServerId = probe.Info?.Id ?? profile.ServerId;
                        profile.ServerName = probe.Info?.ServerName ?? profile.ServerName;
                        profile.ServerVersion = probe.Info?.Version ?? profile.ServerVersion;
                        _settings.UpdateProfile(profile);
                        _logger.Info("Connection",
                            $"Restore: name-matched endpoint authenticated serverId='{profile.ServerId}' oldEndpoint={SanitizeEndpoint(previousUrl)} newEndpoint={SanitizeEndpoint(profile.Url)}");
                    }
                    return retry;
                }
                if (!IsEndpointRecoverable(retry.Issue)) break;
            }
            if (!hasStableId)
            {
                profile.Url = previousUrl;
                profile.ServerId = previousId;
            }
            if (retryLast is not null) return retryLast;
        }

        _logger.Info("Connection", "Restore: no verified alternative endpoint could be reached");
        return null;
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
        _settings.RecordEmbySync();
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
            _settings.ActivatePreferenceScope(Profile, ServerId, user.Id);
        }
        _settings.RecordEmbySync();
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
            _settings.CaptureActivePreferenceScope();
            await TearDownAsync(revokeToken).ConfigureAwait(false);

            if (profile is not null)
            {
                profile.LastStatus = ConnectionStatus.Disconnected;
                profile.LastStatusMessage = "Disconnected";
                if (clearSecrets)
                {
                    var cleared = _settings.ClearCredentials(profile.Id);
                    if (!cleared.Success) _logger.Warning("Connection", "Could not clear credentials on disconnect: " + cleared.Error);
                }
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

    /// <summary>
    /// Rediscover and verify the current address of a known server by stable
    /// Emby server ID (name as secondary signal), without needing credentials.
    /// Updates the saved URL only after the server identity is confirmed.
    /// </summary>
    public async Task<bool> RediscoverAddressAsync(ServerProfile profile, CancellationToken ct = default)
    {
        if (profile is null) return false;
        var discovered = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        var candidates = new List<DiscoveredServer>();
        if (!string.IsNullOrWhiteSpace(profile.ServerId))
            candidates.AddRange(discovered.Where(s =>
                string.Equals(s.Id?.Trim(), profile.ServerId!.Trim(), StringComparison.OrdinalIgnoreCase)));
        if (candidates.Count == 0)
        {
            var name = (profile.ServerName ?? profile.Name ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(name))
                candidates.AddRange(discovered.Where(s =>
                    string.Equals((s.Name ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase)));
        }

        var urls = candidates
            .SelectMany(s => new[] { s.Url, s.Address })
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var candidateUrl in urls)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await TestAsync(candidateUrl!, ct, ProbeTimeoutSeconds).ConfigureAwait(false);
            if (!probe.Success || !ServerIdentityMatches(profile.ServerId, probe.Info?.Id)) continue;
            var previous = profile.Url;
            profile.Url = probe.Url;
            profile.ServerId = probe.Info?.Id ?? profile.ServerId;
            profile.ServerName = probe.Info?.ServerName ?? profile.ServerName;
            profile.ServerVersion = probe.Info?.Version ?? profile.ServerVersion;
            _settings.UpdateProfile(profile);
            _logger.Info("Connection",
                $"RediscoverAddress: verified serverId='{profile.ServerId}' oldEndpoint={SanitizeEndpoint(previous)} newEndpoint={SanitizeEndpoint(profile.Url)}");
            return true;
        }
        return false;
    }

    /// <summary>True when a profile has credentials saved that can be used for automatic sign-in.</summary>
    public bool HasStoredCredentials(ServerProfile profile)
    {
        if (profile is null || !_settings.Current.RememberCredentials || !profile.RememberCredentials) return false;
        var bundle = _settings.LoadCredentials(profile.Id);
        return HasConnectLink(bundle) || BuildRestoreAttempts(profile, bundle).Count > 0;
    }

    /// <summary>
    /// Rediscover known Emby servers on the LAN and reconnect a saved profile
    /// whose IP may have changed. Servers are matched primarily by stable Emby
    /// server ID and verified identity, with server name only as a secondary
    /// signal. The saved URL is updated only after verification, and the same
    /// profile ID / account / encrypted credential bundle is retained.
    /// </summary>
    public async Task<AuthResult> RediscoverAndReconnectAsync(ServerProfile profile, CancellationToken ct = default)
    {
        if (profile is null)
            return new AuthResult { Issue = AuthIssue.MissingCredential, Error = "No saved server profile." };

        _settings.SetActiveProfile(profile.Id);
        await _restoreGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _logger.Info("Connection",
                $"Rediscover: start profile='{profile.Name}' serverId='{profile.ServerId ?? "(none)"}' endpoint={SanitizeEndpoint(profile.Url)}");
            var discovered = await _discovery.DiscoverAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            _logger.Info("Connection", $"Rediscover: discovery returned {discovered.Count} server(s)");

            var candidates = new List<DiscoveredServer>();
            if (!string.IsNullOrWhiteSpace(profile.ServerId))
                candidates.AddRange(discovered.Where(s =>
                    string.Equals(s.Id?.Trim(), profile.ServerId!.Trim(), StringComparison.OrdinalIgnoreCase)));

            if (candidates.Count == 0)
            {
                var expectedName = (profile.ServerName ?? profile.Name ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(expectedName))
                    candidates.AddRange(discovered.Where(s =>
                        string.Equals((s.Name ?? string.Empty).Trim(), expectedName, StringComparison.OrdinalIgnoreCase)));
            }

            var urls = candidates
                .SelectMany(s => new[] { s.Url, s.Address ?? string.Empty })
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var candidateUrl in urls)
            {
                ct.ThrowIfCancellationRequested();
                var probe = await TestAsync(candidateUrl, ct, ProbeTimeoutSeconds).ConfigureAwait(false);
                if (!probe.Success) continue;
                if (!ServerIdentityMatches(profile.ServerId, probe.Info?.Id)) continue;

                var previous = profile.Url;
                profile.Url = probe.Url;
                profile.ServerId = probe.Info?.Id ?? profile.ServerId;
                profile.ServerName = probe.Info?.ServerName ?? profile.ServerName;
                profile.ServerVersion = probe.Info?.Version ?? profile.ServerVersion;
                _settings.UpdateProfile(profile);
                _logger.Info("Connection",
                    $"Rediscover: verified serverId='{profile.ServerId}' name='{profile.ServerName}' oldEndpoint={SanitizeEndpoint(previous)} newEndpoint={SanitizeEndpoint(profile.Url)}");
                break;
            }

            return await RestoreCoreAsync(ct, profile).ConfigureAwait(false);
        }
        finally
        {
            _restoreGate.Release();
        }
    }

    private async Task TearDownAsync(bool revokeToken)
    {
        if (Playback is not null)
        {
            try { await Playback.StopAsync().ConfigureAwait(false); }
            catch { /* ignore */ }
            try { await Playback.FlushPendingReportsAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* pending reports remain durable for next connection */ }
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
        AuthIssue.ServerIdentityMismatch => ConnectionStatus.ServerIdentityMismatch,
        _ => ConnectionStatus.ConnectionError
    };

    public void Dispose()
    {
        Playback?.Dispose();
        WebSocket?.Dispose();
        Api?.Dispose();
        _connectService.Dispose();
        _gate.Dispose();
        _restoreGate.Dispose();
    }
}
