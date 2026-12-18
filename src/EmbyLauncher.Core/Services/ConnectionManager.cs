using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Composes connection, authentication, WebSocket and playback services for
/// the active server profile. The UI talks only to this manager.
/// </summary>
public sealed class ConnectionManager : IDisposable
{
    private readonly SettingsManager _settings;
    private readonly AppLogger _logger;

    public EmbyApiClient? Api { get; private set; }
    public WebSocketManager? WebSocket { get; private set; }
    public PlaybackManager? Playback { get; private set; }
    public ServerProfile? Profile { get; private set; }
    public bool IsConnected => Api?.IsAuthenticated == true;

    /// <summary>
    /// UI synchronization context. Connection work runs on worker threads, but
    /// <see cref="StatusChanged"/> updates bound WPF state, so it must be raised
    /// on the UI thread when a context is available.
    /// </summary>
    public SynchronizationContext? UiContext { get; set; }

    public event EventHandler<string>? StatusChanged;

    private void RaiseStatus(string message)
    {
        var context = UiContext;
        if (context is not null && SynchronizationContext.Current != context)
            context.Post(_ => StatusChanged?.Invoke(this, message), null);
        else
            StatusChanged?.Invoke(this, message);
    }

    public ConnectionManager(SettingsManager settings, AppLogger logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public async Task<ConnectionTestResult> TestAsync(string url, CancellationToken ct = default)
    {
        if (!EmbyApiClient.TryValidateUrl(url, out var normalized, out var error))
            return new ConnectionTestResult { Success = false, Url = url, Error = error };

        using var probe = new EmbyApiClient(normalized, "E2EL-Probe", _logger, _settings.Current.HttpTimeoutSeconds);
        return await probe.TestConnectionAsync(ct).ConfigureAwait(false);
    }

    public async Task<AuthResult> ConnectAsync(ServerProfile profile, string secret, CancellationToken ct = default)
    {
        if (!EmbyApiClient.TryValidateUrl(profile.Url, out var normalized, out var error))
            return new AuthResult { Error = error };

        await DisconnectAsync(revokeToken: false, clearSecrets: false).ConfigureAwait(false);

        profile.Url = normalized;
        Api = new EmbyApiClient(normalized, profile.DeviceId, _logger, _settings.Current.HttpTimeoutSeconds);
        Api.Unauthorized += (_, message) => RaiseStatus(message);

        RaiseStatus("Authenticating...");
        AuthResult result = profile.AuthMethod switch
        {
            AuthMethod.ApiKey => await Api.AuthenticateApiKeyAsync(secret, ct).ConfigureAwait(false),
            AuthMethod.UserPassword => await Api.AuthenticatePasswordAsync(profile.Username ?? string.Empty, secret, ct).ConfigureAwait(false),
            AuthMethod.AccessToken => await Api.AuthenticateTokenAsync(secret, profile.UserId, ct).ConfigureAwait(false),
            _ => new AuthResult { Error = "Unknown authentication method." }
        };

        if (!result.Success)
        {
            _logger.Warning("Connection", $"Connect failed: {result.Error}");
            return result;
        }

        _logger.Info("Connection", "Connect: authentication succeeded; initializing services.");

        profile.UserId = result.UserId ?? result.User?.Id ?? profile.UserId;
        profile.LastConnected = DateTime.Now;
        _settings.AddOrUpdateProfile(profile);

        if (_settings.Current.RememberCredentials)
        {
            var bundle = _settings.LoadCredentials(profile.Id);
            bundle.ApiKey = profile.AuthMethod == AuthMethod.ApiKey ? secret : null;
            bundle.Password = profile.AuthMethod == AuthMethod.UserPassword ? secret : null;
            bundle.AccessToken = profile.AuthMethod == AuthMethod.AccessToken ? secret : null;
            _settings.SaveCredentials(bundle);
        }

        Profile = profile;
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

        RaiseStatus("Connected");
        _logger.Info("Connection", $"Connected to {profile.Name} as {result.User?.Name ?? profile.Username ?? "user"}.");
        return result;
    }

    /// <summary>Restore the active profile from stored credentials on startup.</summary>
    public async Task<AuthResult> RestoreAsync(CancellationToken ct = default)
    {
        var profile = _settings.ActiveProfile;
        if (profile is null) return new AuthResult { Error = "No saved server profile." };
        var bundle = _settings.LoadCredentials(profile.Id);
        var secret = profile.AuthMethod switch
        {
            AuthMethod.ApiKey => bundle.ApiKey,
            AuthMethod.UserPassword => bundle.Password,
            AuthMethod.AccessToken => bundle.AccessToken,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(secret))
            return new AuthResult { Error = "No stored credential for this profile." };
        return await ConnectAsync(profile, secret, ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(bool revokeToken = false, bool clearSecrets = false)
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
            await WebSocket.StopAsync().ConfigureAwait(false);
            WebSocket.Dispose();
            WebSocket = null;
        }
        if (Api is not null)
        {
            if (revokeToken) await Api.LogoutAsync().ConfigureAwait(false);
            Api.Dispose();
            Api = null;
        }
        if (clearSecrets && Profile is not null) _settings.ClearCredentials(Profile.Id);
        Profile = null;
        RaiseStatus("Disconnected");
    }

    public void Dispose()
    {
        Playback?.Dispose();
        WebSocket?.Dispose();
        Api?.Dispose();
    }
}
