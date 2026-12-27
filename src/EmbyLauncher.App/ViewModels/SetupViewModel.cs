using System.Collections.ObjectModel;
using System.Net;
using System.Windows;
using System.Windows.Input;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;
using EmbyLauncher.Server;
using EmbyLauncher.Server.Ui;

namespace EmbyLauncher.App.ViewModels;

/// <summary>Steps of the first-launch onboarding and simplified connection wizard.</summary>
public enum SetupStep
{
    Welcome,
    Discovering,
    DiscoveryResult,
    NoServers,
    ChooseMethod,
    ManualAddress,
    SignIn,
    EmbyConnectSignIn,
    EmbyConnectServers,
    Success,
    Restoring,
    ConnectionProblem
}

/// <summary>
/// Backs the first-launch onboarding wizard, the simplified manual/Emby Connect
/// connection flow and the profile editor used from Settings → Users.
/// All network work goes through <see cref="ConnectionManager"/>; secrets are
/// only persisted in the DPAPI bundle by the connection layer.
/// </summary>
public sealed class SetupViewModel : ObservableObject
{
    private enum SetupOrigin { Onboarding, Startup, SettingsAdd, SettingsEdit, SettingsReauth }

    private readonly MainViewModel _main;
    private SetupOrigin _setupOrigin = SetupOrigin.Onboarding;
    private SetupStep _step = SetupStep.Welcome;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private string _resultText = string.Empty;
    private string _resultKind = string.Empty;
    private string _liveStatusText = "Not connected";
    private CancellationTokenSource? _operationCts;
    private string? _editingProfileId;

    // wizard state
    private string _serverUrlInput = string.Empty;
    private string _wizardError = string.Empty;
    private string _wizardServerName = string.Empty;
    private string _wizardServerAddress = string.Empty;
    private string _wizardServerVersion = string.Empty;
    private string _wizardServerId = string.Empty;
    private string _wizardNormalizedUrl = string.Empty;
    private bool _wizardServerOnline = true;
    private string _successMessage = string.Empty;
    private string _restoringServerName = "your server";
    private string _connectionProblemMessage = string.Empty;
    private string _connectionProblemServerName = string.Empty;
    private string _connectionProblemAddress = string.Empty;
    private string _connectionProblemUserName = string.Empty;
    private string _connectionProblemStatusText = string.Empty;
    private string _connectionProblemStatusKind = "error";
    private string _restoringAddress = string.Empty;
    private string _restoringUserName = string.Empty;
    private ServerProfile? _problemProfile;
    private DiscoveredServerItem? _selectedDiscoveredServer;
    private bool _showAdvancedAuth;
    private string _discoveryStatusText = string.Empty;

    // manual editor fields (kept for profile editing and backward compatibility)
    private string _connectionName = "New connection";
    private string _host = string.Empty;
    private string _port = "8096";
    private bool _useHttps;
    private string _basePath = string.Empty;
    private string _username = string.Empty;
    private string _password = string.Empty;
    private string _apiKey = string.Empty;
    private string _accessToken = string.Empty;
    private AuthMethod _authMethod = AuthMethod.UserPassword;
    private bool _allowInsecureHttp;
    private bool _showApiKey;
    private bool _showPassword;
    private bool _showAccessToken;
    private bool _isDeleteConfirmVisible;
    private ProfileCardViewModel? _selectedProfile;

    // Emby Connect fields
    private SignInMode _signInMode = SignInMode.EmbyConnect;
    private string _connectUsername = string.Empty;
    private string _connectPassword = string.Empty;
    private bool _rememberConnect = true;
    private bool _rememberCredentials = true;
    private bool _isConnectSignedIn;
    private string _connectAccountText = string.Empty;
    private string _connectStatusText = string.Empty;
    private string _connectError = string.Empty;
    private EmbyConnectSession? _connectSession;
    private bool _connectRestoreAttempted;

    public SetupViewModel(MainViewModel main)
    {
        _main = main;
        _rememberConnect = main.Settings.Current.RememberCredentials;
        _rememberCredentials = main.Settings.Current.RememberCredentials;

        NewConnectionCommand = new RelayCommand(_ => NewConnection());
        SaveProfileCommand = new RelayCommand(_ => SaveProfile());
        DuplicateProfileCommand = new RelayCommand(_ => DuplicateProfile());
        RenameProfileCommand = new RelayCommand(_ => RenameProfile());
        SetDefaultProfileCommand = new RelayCommand(_ => SetDefaultProfile());
        RequestDeleteCommand = new RelayCommand(_ => IsDeleteConfirmVisible = true);
        CancelDeleteCommand = new RelayCommand(_ => IsDeleteConfirmVisible = false);
        ConfirmDeleteCommand = new RelayCommand(_ => _ = DeleteProfileAsync());
        VerifyCommand = new RelayCommand(async _ => await VerifyAsync());
        ConnectCommand = new RelayCommand(async _ => await ConnectAsync());
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());
        RefreshAccountCommand = new RelayCommand(async _ => await RefreshAccountAsync());
        ToggleApiKeyVisibilityCommand = new RelayCommand(_ => ShowApiKey = !ShowApiKey);
        TogglePasswordVisibilityCommand = new RelayCommand(_ => ShowPassword = !ShowPassword);
        ToggleTokenVisibilityCommand = new RelayCommand(_ => ShowAccessToken = !ShowAccessToken);
        ToggleAdvancedAuthCommand = new RelayCommand(_ => ShowAdvancedAuth = !ShowAdvancedAuth);
        SelectEmbyConnectModeCommand = new RelayCommand(_ => SignInMode = SignInMode.EmbyConnect);
        SelectManualModeCommand = new RelayCommand(_ => SignInMode = SignInMode.ManualServer);
        ConnectSignInCommand = new RelayCommand(async _ => await ConnectSignInAsync());
        ConnectSignOutCommand = new RelayCommand(_ => ConnectSignOut());
        RefreshConnectServersCommand = new RelayCommand(async _ => await RefreshConnectServersAsync());
        ConnectToServerCommand = new RelayCommand(async obj =>
        {
            if (obj is ConnectServerItem item) await ConnectToServerAsync(item);
        });
        DiscoverServersCommand = new RelayCommand(async _ => await DiscoverServersAsync());
        UseDiscoveredServerCommand = new RelayCommand(async obj =>
        {
            if (obj is DiscoveredServerItem item) await UseDiscoveredServerAsync(item);
        });
        CancelCommand = new RelayCommand(_ => CancelCurrentOperation());

        // Onboarding / simplified wizard commands
        GetStartedCommand = new RelayCommand(_ => _ = StartDiscoveryAsync());
        RetryDiscoveryCommand = new RelayCommand(_ => _ = StartDiscoveryAsync());
        ScanAgainCommand = new RelayCommand(_ => _ = StartDiscoveryAsync());
        ReconnectDiscoveredCommand = new RelayCommand(_ => _ = ReconnectSelectedDiscoveredAsync());
        RediscoverFromProblemCommand = new RelayCommand(_ => _ = RediscoverProblemAsync());
        GoToChooseMethodCommand = new RelayCommand(_ => { CancelCurrentOperation(); WizardError = string.Empty; SetStep(SetupStep.ChooseMethod); });
        GoToManualAddressCommand = new RelayCommand(_ => { CancelCurrentOperation(); WizardError = string.Empty; SetStep(SetupStep.ManualAddress); });
        GoToEmbyConnectCommand = new RelayCommand(_ => _ = EnterEmbyConnectAsync());
        ManualContinueCommand = new RelayCommand(_ => _ = ProbeAddressAsync(ServerUrlInput));
        WizardSignInCommand = new RelayCommand(_ => _ = WizardSignInAsync());
        WizardBackCommand = new RelayCommand(_ => WizardBack());
        WizardCancelCommand = new RelayCommand(_ => WizardCancel());
        WizardSignInWithEmbyConnectCommand = new RelayCommand(_ => _ = EnterEmbyConnectAsync());
        SelectDiscoveredServerCommand = new RelayCommand(obj =>
        {
            if (obj is DiscoveredServerItem item) SelectedDiscoveredServer = item;
        });
        ContinueWithDiscoveredServerCommand = new RelayCommand(_ => _ = ContinueWithDiscoveredServerAsync());
        RetryRestoreCommand = new RelayCommand(_ => _ = RetryRestoreAsync());
        ProblemSignInCommand = new RelayCommand(_ => StartSignInForProblem());
        ProblemChangeAddressCommand = new RelayCommand(_ => StartEditForProblem());
        ReturnToAccountsCommand = new RelayCommand(_ => _main.ReturnFromSetup());
        CreateNewServerCommand = new RelayCommand(_ => CreateNewServer());

        _main.Connection.StateChanged += (_, _) => OnPropertyChanged(nameof(IsConnected));
        _main.Connection.StatusChanged += (_, text) => LiveStatusText = text;
        LiveStatusText = _main.Connection.IsConnected ? "Connected" : "Not connected";

        RefreshProfiles();
        var active = _main.Settings.ActiveProfile
                     ?? _main.Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                     ?? _main.Settings.Current.Profiles.FirstOrDefault();
        if (active is not null)
            SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == active.Id);

        if (_main.Settings.Current.Profiles.Count > 0)
        {
            _setupOrigin = SetupOrigin.Startup;
            RestoringServerName = active?.ServerName ?? active?.Name ?? "your server";
            RestoringAddress = string.IsNullOrWhiteSpace(active?.Url) ? "No address" : active!.Url;
            RestoringUserName = string.IsNullOrWhiteSpace(active?.UserDisplayName)
                ? (string.IsNullOrWhiteSpace(active?.Username) ? "No account" : active!.Username!)
                : active!.UserDisplayName!;
            SetStep(SetupStep.Restoring);
        }
        else
        {
            _setupOrigin = SetupOrigin.Onboarding;
            _signInMode = SignInMode.ManualServer;
            SetStep(SetupStep.Welcome);
        }
    }

    /// <summary>
    /// Re-reads saved profiles after an external change (startup restore,
    /// disconnect, account refresh) while keeping the editor selection.
    /// </summary>
    public void Reload()
    {
        var selectedId = _selectedProfile?.Profile.Id;
        RefreshProfiles(_main.Settings.Current.ActiveProfileId ?? selectedId);

        var active = _main.Settings.ActiveProfile;
        if (active is not null && _selectedProfile?.Profile.Id != active.Id)
            SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == active.Id);
        OnPropertyChanged(nameof(CanDismissWizard));
    }

    // ------------------------------------------------------------- collections

    public ObservableCollection<ProfileCardViewModel> Profiles { get; } = new();
    public ObservableCollection<VerificationEntryViewModel> Verification { get; } = new();
    public ObservableCollection<ConnectServerItem> ConnectServers { get; } = new();
    public ObservableCollection<DiscoveredServerItem> DiscoveredServers { get; } = new();
    public bool HasProfiles => Profiles.Count > 0;
    public bool IsEmpty => Profiles.Count == 0;

    public ProfileCardViewModel? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;
            IsDeleteConfirmVisible = false;
            if (value is not null) LoadProfile(value.Profile);
        }
    }

    // ------------------------------------------------------------------ steps

    public SetupStep Step => _step;

    private void SetStep(SetupStep step)
    {
        if (!Set(ref _step, step, nameof(Step))) return;
        foreach (var name in new[]
                 {
                     nameof(IsWelcomeStep), nameof(IsDiscoveringStep), nameof(IsDiscoveryResultStep),
                     nameof(IsNoServersStep), nameof(IsChooseMethodStep), nameof(IsManualAddressStep),
                     nameof(IsSignInStep), nameof(IsEmbyConnectSignInStep), nameof(IsEmbyConnectServersStep),
                     nameof(IsSuccessStep), nameof(IsRestoringStep), nameof(IsConnectionProblemStep),
                     nameof(CanDismissWizard), nameof(IsManualOrSignInStep), nameof(ShowWizardTopCancel)
                 })
            OnPropertyChanged(name);
    }

    public bool IsWelcomeStep => _step == SetupStep.Welcome;
    public bool IsDiscoveringStep => _step == SetupStep.Discovering;
    public bool IsDiscoveryResultStep => _step == SetupStep.DiscoveryResult;
    public bool IsNoServersStep => _step == SetupStep.NoServers;
    public bool IsChooseMethodStep => _step == SetupStep.ChooseMethod;
    public bool IsManualAddressStep => _step == SetupStep.ManualAddress;
    public bool IsSignInStep => _step == SetupStep.SignIn;
    public bool IsEmbyConnectSignInStep => _step == SetupStep.EmbyConnectSignIn;
    public bool IsEmbyConnectServersStep => _step == SetupStep.EmbyConnectServers;
    public bool IsSuccessStep => _step == SetupStep.Success;
    public bool IsRestoringStep => _step == SetupStep.Restoring;
    public bool IsConnectionProblemStep => _step == SetupStep.ConnectionProblem;
    public bool IsManualOrSignInStep => _step is SetupStep.ManualAddress or SetupStep.SignIn;

    public bool CanDismissWizard => _setupOrigin != SetupOrigin.Onboarding ||
                                    _main.Settings.Current.Profiles.Count > 0;
    public bool ShowWizardTopCancel => CanDismissWizard && _step is not (SetupStep.Success or SetupStep.Restoring);

    // ------------------------------------------------------------- wizard data

    public string ExampleServerUrl => "http://192.168.0.104:8096";

    public string ServerUrlInput
    {
        get => _serverUrlInput;
        set
        {
            if (!Set(ref _serverUrlInput, value)) return;
            WizardError = string.Empty;
        }
    }

    public string WizardError
    {
        get => _wizardError;
        private set
        {
            if (Set(ref _wizardError, value)) OnPropertyChanged(nameof(HasWizardError));
        }
    }

    public bool HasWizardError => !string.IsNullOrWhiteSpace(_wizardError);

    public string WizardServerName { get => _wizardServerName; private set => Set(ref _wizardServerName, value); }
    public string WizardServerAddress { get => _wizardServerAddress; private set => Set(ref _wizardServerAddress, value); }
    public string WizardServerVersion { get => _wizardServerVersion; private set => Set(ref _wizardServerVersion, value); }

    public bool WizardServerOnline
    {
        get => _wizardServerOnline;
        private set
        {
            if (!Set(ref _wizardServerOnline, value)) return;
            OnPropertyChanged(nameof(WizardServerStatusText));
            OnPropertyChanged(nameof(WizardServerStatusKind));
        }
    }

    public string WizardServerStatusText => WizardServerOnline ? "Online" : "Unavailable";
    public string WizardServerStatusKind => WizardServerOnline ? "ok" : "warn";
    public string SuccessMessage { get => _successMessage; private set => Set(ref _successMessage, value); }
    public string RestoringServerName { get => _restoringServerName; private set => Set(ref _restoringServerName, value); }

    public string ConnectionProblemMessage { get => _connectionProblemMessage; private set => Set(ref _connectionProblemMessage, value); }
    public string ConnectionProblemServerName { get => _connectionProblemServerName; private set => Set(ref _connectionProblemServerName, value); }
    public string ConnectionProblemAddress { get => _connectionProblemAddress; private set => Set(ref _connectionProblemAddress, value); }
    public string ConnectionProblemUserName { get => _connectionProblemUserName; private set => Set(ref _connectionProblemUserName, value); }
    public string ConnectionProblemStatusText { get => _connectionProblemStatusText; private set => Set(ref _connectionProblemStatusText, value); }
    public string ConnectionProblemStatusKind { get => _connectionProblemStatusKind; private set => Set(ref _connectionProblemStatusKind, value); }
    public string RestoringAddress { get => _restoringAddress; private set => Set(ref _restoringAddress, value); }
    public string RestoringUserName { get => _restoringUserName; private set => Set(ref _restoringUserName, value); }

    // -------------------------------------------------------------- discovery

    public DiscoveredServerItem? SelectedDiscoveredServer
    {
        get => _selectedDiscoveredServer;
        set
        {
            if (!Set(ref _selectedDiscoveredServer, value)) return;
            foreach (var item in DiscoveredServers)
                item.IsSelected = ReferenceEquals(item, value);
            OnPropertyChanged(nameof(CanContinueDiscovery));
        }
    }

    public bool CanContinueDiscovery => SelectedDiscoveredServer is not null && !IsBusy;
    public bool CanReconnectDiscovered => SelectedDiscoveredServer is { IsSavedServer: true, HasSavedCredentials: true } && !IsBusy;
    public string DiscoveryStatusText => _discoveryStatusText;
    public bool HasDiscoveredServers => DiscoveredServers.Count > 0;
    public bool IsDiscoveryEmpty => DiscoveredServers.Count == 0 && !IsBusy;

    private void NotifyDiscoveryLists()
    {
        OnPropertyChanged(nameof(HasDiscoveredServers));
        OnPropertyChanged(nameof(IsDiscoveryEmpty));
        OnPropertyChanged(nameof(CanContinueDiscovery));
        OnPropertyChanged(nameof(CanReconnectDiscovered));
    }

    // ------------------------------------------------------------- manual / auth

    public string ConnectionName { get => _connectionName; set => Set(ref _connectionName, value); }

    public string Host
    {
        get => _host;
        set { if (Set(ref _host, value)) OnPropertyChanged(nameof(EffectiveUrl)); }
    }

    public string Port
    {
        get => _port;
        set { if (Set(ref _port, value)) OnPropertyChanged(nameof(EffectiveUrl)); }
    }

    public bool UseHttps
    {
        get => _useHttps;
        set
        {
            if (!Set(ref _useHttps, value)) return;
            if (value && Port == "8096") Port = "8920";
            else if (!value && Port == "8920") Port = "8096";
            OnPropertyChanged(nameof(EffectiveUrl));
        }
    }

    public string BasePath
    {
        get => _basePath;
        set { if (Set(ref _basePath, value)) OnPropertyChanged(nameof(EffectiveUrl)); }
    }

    /// <summary>
    /// Resolved server URL shown in the legacy editor. The host field accepts
    /// a bare hostname/IP, host:port, or a complete URL.
    /// </summary>
    public string EffectiveUrl
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host)) return string.Empty;
            if (ServerAddress.TryBuildUrl(Host, Port, UseHttps, BasePath, out var url, out _))
                return url;

            var host = Host.Trim();
            if (host.Contains("://", StringComparison.Ordinal)) return host;
            var scheme = UseHttps ? "https" : "http";
            var port = Port.Trim();
            if (host.LastIndexOf(':') > 0 && host.Count(c => c == ':') == 1) return $"{scheme}://{host}";
            return port.Length == 0 ? $"{scheme}://{host}" : $"{scheme}://{host}:{port}";
        }
    }

    public string Username { get => _username; set => Set(ref _username, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public string ApiKey { get => _apiKey; set => Set(ref _apiKey, value); }
    public string AccessToken { get => _accessToken; set => Set(ref _accessToken, value); }

    public AuthMethod AuthMethod
    {
        get => _authMethod;
        set
        {
            if (!Set(ref _authMethod, value)) return;
            NotifyAuthChanged();
        }
    }

    public bool AllowInsecureHttp { get => _allowInsecureHttp; set => Set(ref _allowInsecureHttp, value); }

    public bool ShowAdvancedAuth
    {
        get => _showAdvancedAuth;
        set
        {
            if (!Set(ref _showAdvancedAuth, value)) return;
            OnPropertyChanged(nameof(AdvancedAuthToggleText));
        }
    }

    public string AdvancedAuthToggleText => ShowAdvancedAuth
        ? "Hide advanced sign-in options"
        : "Use an API key or access token instead";

    public bool ShowApiKey
    {
        get => _showApiKey;
        set { if (Set(ref _showApiKey, value)) OnPropertyChanged(nameof(ApiKeyVisibilityLabel)); }
    }

    public string ApiKeyVisibilityLabel => ShowApiKey ? "Hide" : "Show";

    public bool ShowPassword
    {
        get => _showPassword;
        set { if (Set(ref _showPassword, value)) OnPropertyChanged(nameof(PasswordVisibilityLabel)); }
    }

    public string PasswordVisibilityLabel => ShowPassword ? "Hide" : "Show";

    public bool ShowAccessToken
    {
        get => _showAccessToken;
        set { if (Set(ref _showAccessToken, value)) OnPropertyChanged(nameof(TokenVisibilityLabel)); }
    }

    public string TokenVisibilityLabel => ShowAccessToken ? "Hide" : "Show";

    public bool IsDeleteConfirmVisible { get => _isDeleteConfirmVisible; set => Set(ref _isDeleteConfirmVisible, value); }

    public Array AuthMethods => Enum.GetValues<AuthMethod>();
    public bool IsPasswordMode => AuthMethod == AuthMethod.UserPassword;
    public bool IsApiKeyMode => AuthMethod == AuthMethod.ApiKey;
    public bool IsTokenMode => AuthMethod == AuthMethod.AccessToken;
    public bool IsNewConnection => SelectedProfile is null;
    public bool IsConnected => _main.Connection.IsConnected;

    // ------------------------------------------------------- sign-in mode / connect

    public SignInMode SignInMode
    {
        get => _signInMode;
        set
        {
            if (!Set(ref _signInMode, value)) return;
            OnPropertyChanged(nameof(IsEmbyConnectMode));
            OnPropertyChanged(nameof(IsManualMode));
        }
    }

    public bool IsEmbyConnectMode => _signInMode == SignInMode.EmbyConnect;
    public bool IsManualMode => _signInMode == SignInMode.ManualServer;

    public string ConnectUsername { get => _connectUsername; set => Set(ref _connectUsername, value); }
    public string ConnectPassword { get => _connectPassword; set => Set(ref _connectPassword, value); }
    public bool RememberConnect { get => _rememberConnect; set => Set(ref _rememberConnect, value); }
    public bool RememberCredentials
    {
        get => _rememberCredentials;
        set
        {
            if (!Set(ref _rememberCredentials, value)) return;
            if (!value && _editingProfileId is not null)
                _main.Settings.ClearCredentials(_editingProfileId);
        }
    }
    public bool IsConnectSignedIn { get => _isConnectSignedIn; private set => Set(ref _isConnectSignedIn, value); }
    public string ConnectAccountText { get => _connectAccountText; private set => Set(ref _connectAccountText, value); }
    public string ConnectStatusText { get => _connectStatusText; private set => Set(ref _connectStatusText, value); }
    public string ConnectError
    {
        get => _connectError;
        private set { if (Set(ref _connectError, value)) OnPropertyChanged(nameof(HasConnectError)); }
    }
    public bool HasConnectError => !string.IsNullOrWhiteSpace(_connectError);
    public bool HasConnectServers => ConnectServers.Count > 0;
    public bool IsConnectServersEmpty => IsConnectSignedIn && ConnectServers.Count == 0 && !IsBusy;

    private void NotifyConnectServerLists()
    {
        OnPropertyChanged(nameof(HasConnectServers));
        OnPropertyChanged(nameof(IsConnectServersEmpty));
        OnPropertyChanged(nameof(HasDiscoveredServers));
        OnPropertyChanged(nameof(IsDiscoveryEmpty));
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsConnectServersEmpty));
            OnPropertyChanged(nameof(IsDiscoveryEmpty));
            OnPropertyChanged(nameof(CanContinueDiscovery));
            OnPropertyChanged(nameof(CanReconnectDiscovered));
        }
    }

    public bool IsIdle => !IsBusy;
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public string ResultKind { get => _resultKind; private set => Set(ref _resultKind, value); }
    public string LiveStatusText { get => _liveStatusText; private set => Set(ref _liveStatusText, value); }

    private void NotifyAuthChanged()
    {
        OnPropertyChanged(nameof(IsPasswordMode));
        OnPropertyChanged(nameof(IsApiKeyMode));
        OnPropertyChanged(nameof(IsTokenMode));
    }

    // --------------------------------------------------------------- commands

    public RelayCommand NewConnectionCommand { get; }
    public RelayCommand SaveProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand RenameProfileCommand { get; }
    public RelayCommand SetDefaultProfileCommand { get; }
    public RelayCommand RequestDeleteCommand { get; }
    public RelayCommand CancelDeleteCommand { get; }
    public RelayCommand ConfirmDeleteCommand { get; }
    public RelayCommand VerifyCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public RelayCommand RefreshAccountCommand { get; }
    public RelayCommand ToggleApiKeyVisibilityCommand { get; }
    public RelayCommand TogglePasswordVisibilityCommand { get; }
    public RelayCommand ToggleTokenVisibilityCommand { get; }
    public RelayCommand ToggleAdvancedAuthCommand { get; }
    public RelayCommand SelectEmbyConnectModeCommand { get; }
    public RelayCommand SelectManualModeCommand { get; }
    public RelayCommand ConnectSignInCommand { get; }
    public RelayCommand ConnectSignOutCommand { get; }
    public RelayCommand RefreshConnectServersCommand { get; }
    public RelayCommand ConnectToServerCommand { get; }
    public RelayCommand DiscoverServersCommand { get; }
    public RelayCommand UseDiscoveredServerCommand { get; }
    public RelayCommand CancelCommand { get; }

    public RelayCommand GetStartedCommand { get; }
    public RelayCommand RetryDiscoveryCommand { get; }
    public RelayCommand ScanAgainCommand { get; }
    public RelayCommand ReconnectDiscoveredCommand { get; }
    public RelayCommand RediscoverFromProblemCommand { get; }
    public RelayCommand GoToChooseMethodCommand { get; }
    public RelayCommand GoToManualAddressCommand { get; }
    public RelayCommand GoToEmbyConnectCommand { get; }
    public RelayCommand ManualContinueCommand { get; }
    public RelayCommand WizardSignInCommand { get; }
    public RelayCommand WizardBackCommand { get; }
    public RelayCommand WizardCancelCommand { get; }
    public RelayCommand WizardSignInWithEmbyConnectCommand { get; }
    public RelayCommand SelectDiscoveredServerCommand { get; }
    public RelayCommand ContinueWithDiscoveredServerCommand { get; }
    public RelayCommand RetryRestoreCommand { get; }
    public RelayCommand ProblemSignInCommand { get; }
    public RelayCommand ProblemChangeAddressCommand { get; }
    public RelayCommand ReturnToAccountsCommand { get; }
    public RelayCommand CreateNewServerCommand { get; }

    // ------------------------------------------------------ wizard navigation

    /// <summary>First-launch entry point: show the welcome screen.</summary>
    public void BeginOnboarding()
    {
        CancelCurrentOperation();
        _setupOrigin = SetupOrigin.Onboarding;
        _editingProfileId = null;
        ResetWizardFields();
        WizardError = string.Empty;
        ConnectError = string.Empty;
        SetStep(SetupStep.Welcome);
    }

    /// <summary>
    /// Opens the standalone server creation/management wizard from the login
    /// screen. Creating a server stores its identity, admin account, folders,
    /// libraries and database under &lt;data&gt;/server and then saves a normal
    /// connection profile so the existing launcher UI/player can browse it.
    /// </summary>
    private void CreateNewServer()
    {
        CancelCurrentOperation();
        var manager = App.Server;
        var existing = manager.Config.Initialized;
        var vm = new ServerCreationViewModel(manager, (ok, url, username, password) =>
            _ = OnStandaloneServerCreatedAsync(ok, url, username, password), existing);
        var window = new ServerCreationWindow(vm)
        {
            Owner = Application.Current?.MainWindow
        };
        window.ShowDialog();
    }

    private async Task OnStandaloneServerCreatedAsync(bool ok, string url, string username, string password)
    {
        if (!ok) return;
        try
        {
            var config = App.Server.Config;
            var profile = new ServerProfile
            {
                Name = string.IsNullOrWhiteSpace(config.ServerName) ? "Local Media Server" : config.ServerName,
                Url = url,
                ServerId = config.ServerId,
                ServerName = config.ServerName,
                ServerVersion = config.Version,
                Username = username,
                AuthMethod = AuthMethod.UserPassword,
                RememberCredentials = true,
                AllowInsecureHttp = true,
                IsDefault = _main.Settings.Current.Profiles.Count == 0
            };
            var save = _main.Settings.AddOrUpdateProfile(profile);
            if (!save.Success)
            {
                WizardError = "Server created, but saving the connection profile failed: " + save.Error;
                return;
            }
            _main.Settings.SetActiveProfile(profile.Id);
            var result = await _main.Connection.ConnectAsync(profile, password);
            if (!result.Success)
            {
                WizardError = "Server created at " + url + ", but sign-in failed: " + FriendlyAuthError(result);
                SetStep(SetupStep.ManualAddress);
                ServerUrlInput = url;
                return;
            }
            await _main.Connection.RefreshServerInformationAsync();
            SuccessMessage = $"Connected to your standalone server '{config.ServerName}' as {username}";
            SetStep(SetupStep.Success);
            await _main.OnConnectedAsync(preferHome: true);
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Server", "Standalone server connection failed: " + ex.Message);
            WizardError = "Server is running at " + url + ", but connecting failed: " + ex.Message;
        }
    }

    /// <summary>Add a new server/account from Settings → Users.</summary>
    public void BeginAddServer()
    {
        CancelCurrentOperation();
        _setupOrigin = SetupOrigin.SettingsAdd;
        _editingProfileId = null;
        ResetWizardFields();
        WizardError = string.Empty;
        ConnectError = string.Empty;
        SetStep(SetupStep.ChooseMethod);
    }

    /// <summary>Edit a saved server's address from Settings → Users.</summary>
    public void BeginEditProfile(ServerProfile profile)
    {
        if (profile is null) return;
        CancelCurrentOperation();
        _setupOrigin = SetupOrigin.SettingsEdit;
        _editingProfileId = profile.Id;
        ApplyProfileToWizard(profile);
        ClearSecretFields();
        Username = profile.Username ?? string.Empty;
        AuthMethod = AuthMethod.UserPassword;
        ShowAdvancedAuth = false;
        ServerUrlInput = profile.Url;
        WizardError = string.Empty;
        SetStep(SetupStep.ManualAddress);
    }

    /// <summary>Sign in again for a saved account whose credential/token needs renewal.</summary>
    public void BeginReauthenticate(ServerProfile profile, string? message = null)
    {
        if (profile is null) return;
        CancelCurrentOperation();
        _setupOrigin = SetupOrigin.SettingsReauth;
        _editingProfileId = profile.Id;
        ApplyProfileToWizard(profile);
        ClearSecretFields();
        Username = profile.Username ?? string.Empty;
        AuthMethod = profile.AuthMethod;
        ShowAdvancedAuth = profile.AuthMethod != AuthMethod.UserPassword;
        WizardError = message ?? string.Empty;
        if (profile.IsEmbyConnect)
        {
            _signInMode = SignInMode.EmbyConnect;
            OnPropertyChanged(nameof(SignInMode));
            OnPropertyChanged(nameof(IsEmbyConnectMode));
            OnPropertyChanged(nameof(IsManualMode));
            _connectRestoreAttempted = false;
            SetStep(SetupStep.EmbyConnectSignIn);
            _ = RestoreConnectAccountIfNeededAsync();
        }
        else
        {
            _signInMode = SignInMode.ManualServer;
            OnPropertyChanged(nameof(SignInMode));
            OnPropertyChanged(nameof(IsEmbyConnectMode));
            OnPropertyChanged(nameof(IsManualMode));
            SetStep(SetupStep.SignIn);
        }
    }

    /// <summary>Startup restore failed: choose a graceful recovery experience.</summary>
    public void BeginRestoreProblem(ServerProfile profile, AuthResult result)
    {
        if (profile is null) return;
        CancelCurrentOperation();
        _setupOrigin = SetupOrigin.Startup;
        _editingProfileId = profile.Id;
        ApplyProfileToWizard(profile);
        ClearSecretFields();
        Username = profile.Username ?? string.Empty;
        AuthMethod = profile.AuthMethod;
        ShowAdvancedAuth = profile.AuthMethod != AuthMethod.UserPassword;
        RestoringServerName = string.IsNullOrWhiteSpace(profile.ServerName) ? profile.Name : profile.ServerName!;
        RestoringAddress = string.IsNullOrWhiteSpace(profile.Url) ? "No address" : profile.Url;
        RestoringUserName = string.IsNullOrWhiteSpace(profile.UserDisplayName)
            ? (string.IsNullOrWhiteSpace(profile.Username) ? "No account" : profile.Username!)
            : profile.UserDisplayName!;

        if (result.Issue is AuthIssue.MissingCredential or AuthIssue.InvalidCredential or
            AuthIssue.RevokedCredential or AuthIssue.ServerNotLinked or AuthIssue.Forbidden)
        {
            if (profile.IsEmbyConnect)
            {
                _signInMode = SignInMode.EmbyConnect;
                OnPropertyChanged(nameof(SignInMode));
                OnPropertyChanged(nameof(IsEmbyConnectMode));
                OnPropertyChanged(nameof(IsManualMode));
                _connectRestoreAttempted = false;
                WizardError = result.Issue == AuthIssue.MissingCredential
                    ? "Sign in again to reconnect to your saved server."
                    : "Your saved session needs to be renewed. Sign in again to continue.";
                SetStep(SetupStep.EmbyConnectSignIn);
                _ = RestoreConnectAccountIfNeededAsync();
            }
            else
            {
                _signInMode = SignInMode.ManualServer;
                OnPropertyChanged(nameof(SignInMode));
                OnPropertyChanged(nameof(IsEmbyConnectMode));
                OnPropertyChanged(nameof(IsManualMode));
                WizardError = result.Issue == AuthIssue.MissingCredential
                    ? "Enter your password to reconnect to your saved server."
                    : "Your saved session needs to be renewed. Sign in again to continue.";
                SetStep(SetupStep.SignIn);
                _ = RefreshSignInAddressAsync(profile);
            }
            return;
        }

        _problemProfile = profile;
        ConnectionProblemServerName = string.IsNullOrWhiteSpace(profile.ServerName)
            ? (string.IsNullOrWhiteSpace(profile.Name) ? "Your server" : profile.Name)
            : profile.ServerName!;
        ConnectionProblemAddress = string.IsNullOrWhiteSpace(profile.Url) ? "No address" : profile.Url;
        ConnectionProblemUserName = string.IsNullOrWhiteSpace(profile.UserDisplayName)
            ? (string.IsNullOrWhiteSpace(profile.Username) ? "No account" : profile.Username!)
            : profile.UserDisplayName!;
        ConnectionProblemStatusText = StatusTextForIssue(result.Issue);
        ConnectionProblemStatusKind = StatusKindForIssue(result.Issue);
        ConnectionProblemMessage = BuildProblemMessage(profile, result);
        SetStep(SetupStep.ConnectionProblem);
    }

    public void ShowRestoring()
    {
        var active = _main.Settings.ActiveProfile
                     ?? _main.Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                     ?? _main.Settings.Current.Profiles.FirstOrDefault();
        RestoringServerName = active?.ServerName ?? active?.Name ?? "your server";
        RestoringAddress = string.IsNullOrWhiteSpace(active?.Url) ? "No address" : active!.Url;
        RestoringUserName = string.IsNullOrWhiteSpace(active?.UserDisplayName)
            ? (string.IsNullOrWhiteSpace(active?.Username) ? "No account" : active!.Username!)
            : active!.UserDisplayName!;
        SetStep(SetupStep.Restoring);
    }

    private void ResetWizardFields()
    {
        _editingProfileId = null;
        _problemProfile = null;
        _wizardNormalizedUrl = string.Empty;
        _wizardServerId = string.Empty;
        _wizardServerName = string.Empty;
        _wizardServerAddress = string.Empty;
        _wizardServerVersion = string.Empty;
        _wizardServerOnline = true;
        _selectedDiscoveredServer = null;
        DiscoveredServers.Clear();
        SelectedDiscoveredServer = null;
        NotifyDiscoveryLists();
        ServerUrlInput = string.Empty;
        ConnectionName = "New connection";
        Username = string.Empty;
        ClearSecretFields();
        AuthMethod = AuthMethod.UserPassword;
        ShowAdvancedAuth = false;
        ShowPassword = false;
        AllowInsecureHttp = false;
        Verification.Clear();
        _discoveryStatusText = string.Empty;
        OnPropertyChanged(nameof(DiscoveryStatusText));
        SuccessMessage = string.Empty;
        ConnectionProblemMessage = string.Empty;
        ConnectionProblemUserName = string.Empty;
        ConnectionProblemStatusText = string.Empty;
        ConnectionProblemStatusKind = "error";
        RestoringAddress = string.Empty;
        RestoringUserName = string.Empty;
        OnPropertyChanged(nameof(WizardServerName));
        OnPropertyChanged(nameof(WizardServerAddress));
        OnPropertyChanged(nameof(WizardServerVersion));
        OnPropertyChanged(nameof(WizardServerOnline));
        OnPropertyChanged(nameof(WizardServerStatusText));
        OnPropertyChanged(nameof(WizardServerStatusKind));
    }

    private void ClearSecretFields()
    {
        Password = string.Empty;
        ApiKey = string.Empty;
        AccessToken = string.Empty;
    }

    private void ApplyProfileToWizard(ServerProfile profile)
    {
        ConnectionName = profile.Name;
        ServerUrlInput = profile.Url;
        ParseUrl(profile.Url);
        _wizardNormalizedUrl = ServerAddress.Normalize(profile.Url);
        WizardServerName = string.IsNullOrWhiteSpace(profile.ServerName) ? profile.Name : profile.ServerName!;
        WizardServerAddress = string.IsNullOrWhiteSpace(profile.Url) ? "No address" : profile.Url;
        WizardServerVersion = profile.ServerVersion ?? string.Empty;
        WizardServerOnline = profile.LastStatus is not (ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError or
            ConnectionStatus.NotEmbyServer or ConnectionStatus.TlsError);
        _wizardServerId = profile.ServerId ?? string.Empty;
        AllowInsecureHttp = profile.AllowInsecureHttp;
        Username = profile.Username ?? string.Empty;
        AuthMethod = profile.AuthMethod;
        ShowAdvancedAuth = profile.AuthMethod != AuthMethod.UserPassword;
    }

    private void WizardBack()
    {
        switch (_step)
        {
            case SetupStep.Welcome:
            case SetupStep.Restoring:
            case SetupStep.Success:
                return;
            case SetupStep.Discovering:
                CancelCurrentOperation();
                SetStep(SetupStep.Welcome);
                return;
            case SetupStep.DiscoveryResult:
            case SetupStep.NoServers:
                SetStep(SetupStep.Welcome);
                return;
            case SetupStep.ChooseMethod:
                if (_setupOrigin is SetupOrigin.SettingsAdd or SetupOrigin.SettingsEdit or SetupOrigin.SettingsReauth)
                    _main.ReturnFromSetup();
                else
                    SetStep(SetupStep.Welcome);
                return;
            case SetupStep.ManualAddress:
                if (_setupOrigin is SetupOrigin.SettingsEdit)
                    _main.ReturnFromSetup();
                else
                    SetStep(SetupStep.ChooseMethod);
                return;
            case SetupStep.SignIn:
                SetStep(SetupStep.ManualAddress);
                return;
            case SetupStep.EmbyConnectSignIn:
                if (_setupOrigin is SetupOrigin.Onboarding or SetupOrigin.SettingsAdd)
                    SetStep(SetupStep.ChooseMethod);
                else
                    _main.ReturnFromSetup();
                return;
            case SetupStep.EmbyConnectServers:
                SetStep(SetupStep.EmbyConnectSignIn);
                return;
            case SetupStep.ConnectionProblem:
                _main.ReturnFromSetup();
                return;
        }
    }

    private void WizardCancel()
    {
        CancelCurrentOperation();
        if (CanDismissWizard)
            _main.ReturnFromSetup();
    }

    private void CancelCurrentOperation()
    {
        try { _operationCts?.Cancel(); } catch { /* already disposed */ }
    }

    // -------------------------------------------------------- discovery flow

    public void StartRestoring() => ShowRestoring();

    private async Task StartDiscoveryAsync()
    {
        CancelCurrentOperation();
        WizardError = string.Empty;
        _discoveryStatusText = "Looking for Emby servers on your local network…";
        OnPropertyChanged(nameof(DiscoveryStatusText));
        DiscoveredServers.Clear();
        SelectedDiscoveredServer = null;
        NotifyDiscoveryLists();
        SetStep(SetupStep.Discovering);

        if (!TryBeginOperation("Looking for your Emby server…", out var cts)) return;
        var ct = cts.Token;
        try
        {
            var discovered = await _main.Connection.DiscoverServersAsync(TimeSpan.FromSeconds(4), ct);
            ct.ThrowIfCancellationRequested();
            foreach (var server in discovered)
                DiscoveredServers.Add(new DiscoveredServerItem(server));
            NotifyDiscoveryLists();

            if (DiscoveredServers.Count == 0)
            {
                _discoveryStatusText = "No Emby servers answered on the local network.";
                OnPropertyChanged(nameof(DiscoveryStatusText));
                if (Step == SetupStep.Discovering) SetStep(SetupStep.NoServers);
                return;
            }

            await Task.WhenAll(DiscoveredServers.Select(item => ProbeDiscoveredAsync(item, ct)));
            ct.ThrowIfCancellationRequested();
            if (Step != SetupStep.Discovering) return;
            MatchDiscoveredServers();

            // Prefer a verified saved server (or the first online server).
            SelectedDiscoveredServer = DiscoveredServers.FirstOrDefault(i => i.IsSavedServer && i.IsAvailable)
                                       ?? DiscoveredServers.FirstOrDefault();
            SetStep(SetupStep.DiscoveryResult);

            // If a discovered server matches an existing saved profile and
            // remember-credentials was enabled, restore it automatically.
            if (SelectedDiscoveredServer is { IsSavedServer: true, HasSavedCredentials: true, IsAvailable: true })
                await TryAutoReconnectDiscoveredAsync(SelectedDiscoveredServer, ct);
        }
        catch (OperationCanceledException)
        {
            // The user navigated to manual/Emby Connect or went back.
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Discovery", "Server discovery failed: " + ex.Message);
            _discoveryStatusText = "Network discovery could not be completed.";
            OnPropertyChanged(nameof(DiscoveryStatusText));
            if (Step == SetupStep.Discovering) SetStep(SetupStep.NoServers);
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task ProbeDiscoveredAsync(DiscoveredServerItem item, CancellationToken ct)
    {
        item.IsChecking = true;
        try
        {
            var probe = await _main.Connection.TestAsync(item.Server.Url, ct, 3);
            if (!probe.Success && !string.IsNullOrWhiteSpace(item.Server.Address))
                probe = await _main.Connection.TestAsync(item.Server.Address, ct, 3);
            if (probe.Success) item.Server.Url = probe.Url;
            item.IsAvailable = probe.Success;
            item.ServerVersion = probe.Info?.Version ?? string.Empty;
            if (probe.Success)
            {
                item.VerifiedServerId = probe.Info?.Id ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(probe.Info?.ServerName))
                    item.Name = probe.Info!.ServerName!;
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation is handled by the caller.
        }
        catch
        {
            item.IsAvailable = false;
        }
        finally
        {
            item.IsChecking = false;
        }
    }

    /// <summary>
    /// Match discovered servers to saved profiles using the stable verified
    /// Emby server ID first, and server name only as a secondary signal.
    /// Never creates a new profile for a server we already know.
    /// </summary>
    private void MatchDiscoveredServers()
    {
        var profiles = _main.Settings.Current.Profiles.ToList();
        foreach (var item in DiscoveredServers)
        {
            var verifiedId = !string.IsNullOrWhiteSpace(item.VerifiedServerId)
                ? item.VerifiedServerId
                : item.Server.Id;
            ServerProfile? match = null;
            var matchReason = string.Empty;

            if (!string.IsNullOrWhiteSpace(verifiedId))
                match = profiles.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.ServerId) &&
                    string.Equals(p.ServerId!.Trim(), verifiedId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                matchReason = "Saved server · verified ID";
            else
            {
                // Secondary signal: name equality, only when no saved profile
                // claimed the verified ID.
                var claimedIds = new HashSet<string>(
                    DiscoveredServers.Where(i => i.MatchedProfile is not null && !string.IsNullOrWhiteSpace(i.VerifiedServerId))
                        .Select(i => i.MatchedProfile!.Id), StringComparer.OrdinalIgnoreCase);
                match = profiles.FirstOrDefault(p =>
                    !claimedIds.Contains(p.Id) &&
                    string.Equals((p.ServerName ?? p.Name ?? string.Empty).Trim(), item.Name.Trim(),
                        StringComparison.OrdinalIgnoreCase));
                if (match is not null) matchReason = "Saved server · name match";
            }

            item.MatchedProfile = match;
            item.MatchText = match is null
                ? (item.IsAvailable ? "New server" : "Not saved")
                : (matchReason + (match.Url.Equals(item.Address, StringComparison.OrdinalIgnoreCase)
                    ? " · current address"
                    : " · address updated"));
            item.HasSavedCredentials = match is not null && _main.Connection.HasStoredCredentials(match);
        }
        NotifyDiscoveryLists();
    }

    /// <summary>
    /// Even when credentials were not saved, refresh a known server's address
    /// by verified server identity before asking for manual sign-in.
    /// </summary>
    private async Task RefreshSignInAddressAsync(ServerProfile profile)
    {
        try
        {
            var updated = await _main.Connection.RediscoverAddressAsync(profile);
            if (!updated || Step != SetupStep.SignIn || _editingProfileId != profile.Id) return;
            _wizardNormalizedUrl = ServerAddress.Normalize(profile.Url);
            WizardServerAddress = profile.Url;
            WizardServerName = string.IsNullOrWhiteSpace(profile.ServerName) ? profile.Name : profile.ServerName!;
            WizardError = string.Empty;
            _main.Logger.Info("Setup", $"Updated address for manual sign-in: {profile.Url}");
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Address refresh during manual sign-in failed: " + ex.Message);
        }
    }

    private async Task TryAutoReconnectDiscoveredAsync(DiscoveredServerItem item, CancellationToken ct)
    {
        var profile = item.MatchedProfile;
        if (profile is null || !item.HasSavedCredentials) return;

        _main.Logger.Info("Setup",
            $"Auto-reconnect discovered server='{item.Name}' profile='{profile.Name}' oldEndpoint={profile.Url} newEndpoint={item.Address}");
        BusyText = $"Reconnecting to {item.Name}…";
        var result = await _main.Connection.RediscoverAndReconnectAsync(profile, ct);
        if (result.Success)
        {
            await _main.Connection.RefreshServerInformationAsync(ct);
            RefreshProfiles(profile.Id);
            SuccessMessage = $"Connected to {_main.Connection.ServerInfo?.ServerName ?? item.Name} as " +
                             $"{result.User?.Name ?? profile.Username ?? "your account"}";
            _main.Logger.Info("Setup", $"Auto-reconnect succeeded for profile '{profile.Name}' at {profile.Url}.");
            SetStep(SetupStep.Success);
            await Task.Delay(500, ct);
            await _main.OnConnectedAsync(preferHome: true);
            return;
        }

        _main.Logger.Warning("Setup", $"Auto-reconnect failed for profile '{profile.Name}': {result.Error}");
        WizardError = FriendlyAuthError(result);
        if (Step == SetupStep.Success) SetStep(SetupStep.DiscoveryResult);
    }

    private async Task ReconnectSelectedDiscoveredAsync()
    {
        var item = SelectedDiscoveredServer;
        if (item is null || IsBusy) return;
        if (item.MatchedProfile is { } profile && item.HasSavedCredentials)
        {
            if (!TryBeginOperation($"Reconnecting to {item.Name}…", out var cts)) return;
            try
            {
                await TryAutoReconnectDiscoveredAsync(item, cts.Token);
            }
            catch (OperationCanceledException) { /* user cancelled */ }
            finally { EndOperation(cts); }
            return;
        }
        await ContinueWithDiscoveredServerAsync();
    }

    private async Task RediscoverProblemAsync()
    {
        var profile = _problemProfile ?? _main.Settings.ActiveProfile;
        if (profile is null || IsBusy) return;
        if (!TryBeginOperation("Scanning for your Emby server…", out var cts)) return;
        try
        {
            var result = await _main.Connection.RediscoverAndReconnectAsync(profile, cts.Token);
            if (result.Success)
            {
                await _main.Connection.RefreshServerInformationAsync(cts.Token);
                RefreshProfiles(profile.Id);
                await _main.OnConnectedAsync(preferHome: true);
                return;
            }
            ConnectionProblemAddress = string.IsNullOrWhiteSpace(profile.Url) ? "No address" : profile.Url;
            ConnectionProblemStatusText = StatusTextForIssue(result.Issue);
            ConnectionProblemStatusKind = StatusKindForIssue(result.Issue);
            ConnectionProblemMessage = BuildProblemMessage(profile, result);
        }
        catch (OperationCanceledException) { /* user cancelled */ }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Rediscovery failed: " + ex.Message);
            ConnectionProblemMessage = "The network scan could not be completed. Try again in a moment.";
        }
        finally { EndOperation(cts); }
    }

    private async Task ContinueWithDiscoveredServerAsync()
    {
        var selected = SelectedDiscoveredServer;
        if (selected is null) return;

        if (selected.MatchedProfile is { } profile && selected.HasSavedCredentials)
        {
            if (!TryBeginOperation($"Reconnecting to {selected.Name}…", out var cts)) return;
            try { await TryAutoReconnectDiscoveredAsync(selected, cts.Token); }
            catch (OperationCanceledException) { /* user cancelled */ }
            finally { EndOperation(cts); }
            return;
        }

        // Reuse the matched profile ID so a changed address never creates a
        // duplicate saved account.
        _editingProfileId = selected.MatchedProfile?.Id;
        if (selected.MatchedProfile is not null)
        {
            RememberCredentials = selected.MatchedProfile.RememberCredentials;
            OnPropertyChanged(nameof(RememberCredentials));
        }
        ServerUrlInput = selected.Address;
        await ProbeAddressAsync(selected.Address, selected.Name, selected.ServerVersion,
            string.IsNullOrWhiteSpace(selected.VerifiedServerId) ? selected.Server.Id : selected.VerifiedServerId);
    }

    private async Task EnterEmbyConnectAsync()
    {
        CancelCurrentOperation();
        WizardError = string.Empty;
        ConnectError = string.Empty;
        ConnectStatusText = string.Empty;
        _signInMode = SignInMode.EmbyConnect;
        OnPropertyChanged(nameof(SignInMode));
        OnPropertyChanged(nameof(IsEmbyConnectMode));
        OnPropertyChanged(nameof(IsManualMode));
        SetStep(SetupStep.EmbyConnectSignIn);
        _connectRestoreAttempted = false;
        await RestoreConnectAccountIfNeededAsync();
    }

    // ----------------------------------------------------------- manual flow

    private async Task ProbeAddressAsync(string address, string? fallbackName = null,
        string? fallbackVersion = null, string? fallbackId = null)
    {
        WizardError = string.Empty;
        if (string.IsNullOrWhiteSpace(address))
        {
            WizardError = "Enter your server address.";
            return;
        }
        if (!ServerAddress.TryValidate(address, out var normalized, out _))
        {
            WizardError = "Enter a valid server address, for example http://192.168.0.104:8096.";
            return;
        }

        CancelCurrentOperation();
        if (!TryBeginOperation("Looking for your server…", out var cts)) return;
        try
        {
            var probe = await _main.Connection.TestAsync(normalized, cts.Token);
            if (!probe.Success)
            {
                WizardError = FriendlyProbeError(probe);
                return;
            }

            _wizardNormalizedUrl = normalized;
            _wizardServerId = probe.Info?.Id ?? fallbackId ?? string.Empty;
            WizardServerName = !string.IsNullOrWhiteSpace(probe.Info?.ServerName)
                ? probe.Info!.ServerName!
                : (!string.IsNullOrWhiteSpace(fallbackName) ? fallbackName! : DeriveName(normalized));
            WizardServerAddress = normalized;
            WizardServerVersion = probe.Info?.Version ?? fallbackVersion ?? string.Empty;
            WizardServerOnline = true;
            ParseUrl(normalized);
            AllowInsecureHttp = normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            ConnectionName = WizardServerName;

            if (_editingProfileId is null)
            {
                Username = string.Empty;
                ClearSecretFields();
                AuthMethod = AuthMethod.UserPassword;
                ShowAdvancedAuth = false;
                ShowPassword = false;
            }
            SetStep(SetupStep.SignIn);
        }
        catch (OperationCanceledException)
        {
            WizardError = "Server check cancelled.";
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Server address check failed: " + ex.Message);
            WizardError = "We couldn't check that server address. Please try again.";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task WizardSignInAsync()
    {
        if (IsBusy) return;
        WizardError = string.Empty;

        var address = !string.IsNullOrWhiteSpace(_wizardNormalizedUrl) ? _wizardNormalizedUrl : ServerUrlInput;
        if (!ServerAddress.TryValidate(address, out var normalized, out _))
        {
            WizardError = "Enter a valid server address first.";
            return;
        }

        var method = AuthMethod;
        var secret = method switch
        {
            AuthMethod.ApiKey => ApiKey,
            AuthMethod.AccessToken => AccessToken,
            _ => Password
        };
        if (method == AuthMethod.UserPassword && string.IsNullOrWhiteSpace(Username))
        {
            WizardError = "Enter your username.";
            return;
        }
        if (method == AuthMethod.ApiKey && string.IsNullOrWhiteSpace(secret))
        {
            WizardError = "Enter your API key.";
            return;
        }
        if (method == AuthMethod.AccessToken && string.IsNullOrWhiteSpace(secret))
        {
            WizardError = "Enter your access token.";
            return;
        }

        if (!TryBeginOperation(method == AuthMethod.UserPassword ? "Signing in…" : "Connecting…", out var cts)) return;
        var success = false;
        var wasNewProfile = _editingProfileId is null || _main.Settings.FindProfile(_editingProfileId) is null;
        ServerProfile? profile = null;
        try
        {
            profile = BuildPendingProfile(normalized);
            profile.AuthMethod = method;
            var result = await _main.Connection.ConnectAsync(profile, secret, cts.Token);
            if (!result.Success)
            {
                // A failed first-time sign-in must not leave a stray saved
                // profile behind; existing profiles keep their last status.
                if (wasNewProfile)
                {
                    try { _main.Settings.RemoveProfile(profile.Id); } catch { /* best effort */ }
                }
                WizardError = FriendlyAuthError(result);
                return;
            }

            await _main.Connection.RefreshServerInformationAsync(cts.Token);
            if (method == AuthMethod.UserPassword) Password = string.Empty;

            var serverName = _main.Connection.ServerInfo?.ServerName ?? profile?.ServerName ?? ConnectionName;
            var who = result.User?.Name ?? profile?.Username ?? Username;
            SuccessMessage = string.IsNullOrWhiteSpace(who)
                ? $"Connected to {serverName}"
                : $"Connected to {serverName} as {who}";
            _main.Logger.Info("Setup", $"Connected profile '{profile?.Name ?? ConnectionName}'.");
            SetStep(SetupStep.Success);
            success = true;
        }
        catch (OperationCanceledException)
        {
            WizardError = "Sign-in cancelled.";
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Sign-in failed: " + ex.Message);
            WizardError = "We couldn't sign in to that server. Please try again.";
        }
        finally
        {
            EndOperation(cts);
        }

        if (success)
        {
            await Task.Delay(650);
            await _main.OnConnectedAsync(preferHome: true);
        }
    }

    private ServerProfile BuildPendingProfile(string normalized)
    {
        var existing = _editingProfileId is null ? null : _main.Settings.FindProfile(_editingProfileId);
        // Edit a copy while authenticating. The saved profile is only replaced
        // after a successful sign-in, so failed verification never commits
        // half-edited fields over the existing saved account.
        var profile = existing is null ? new ServerProfile() : CloneProfile(existing);
        profile.IsPending = true;
        if (existing is null || string.IsNullOrWhiteSpace(profile.Name) ||
            profile.Name == "New server" || profile.Name == "New connection")
            profile.Name = string.IsNullOrWhiteSpace(WizardServerName) ? DeriveName(normalized) : WizardServerName;
        profile.Url = normalized;
        profile.Username = Username.Trim();
        profile.AllowInsecureHttp = AllowInsecureHttp ||
            normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(WizardServerName)) profile.ServerName = WizardServerName;
        if (!string.IsNullOrWhiteSpace(WizardServerVersion)) profile.ServerVersion = WizardServerVersion;
        if (!string.IsNullOrWhiteSpace(_wizardServerId)) profile.ServerId = _wizardServerId;
        profile.RememberCredentials = RememberCredentials;
        return profile;
    }

    private static ServerProfile CloneProfile(ServerProfile source)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(source);
        var clone = System.Text.Json.JsonSerializer.Deserialize<ServerProfile>(json) ?? new ServerProfile();
        clone.IsPending = true;
        return clone;
    }

    private static string FriendlyProbeError(ConnectionTestResult probe) => probe.Issue switch
    {
        AuthIssue.ServerUnreachable or AuthIssue.Timeout or AuthIssue.NetworkError =>
            "We couldn't reach that server. Check the address and that your Emby server is running.",
        AuthIssue.NotEmbyServer or AuthIssue.InvalidResponse =>
            "That address responded, but it doesn't look like an Emby server.",
        AuthIssue.TlsError =>
            "The secure HTTPS connection failed. Check the server's certificate or use the correct address.",
        AuthIssue.WrongAddress =>
            "The server address doesn't look right. Check the address and port.",
        AuthIssue.Forbidden =>
            "The server refused the connection. Check the address and any reverse-proxy settings.",
        AuthIssue.HttpError =>
            "The server isn't responding correctly right now. Try again in a moment.",
        AuthIssue.ServerIdentityMismatch =>
            "The server at this address identifies as a different Emby server than the saved connection.",
        _ => "We couldn't connect to that server. Check the address and try again."
    };

    private static string FriendlyAuthError(AuthResult result) => result.Issue switch
    {
        AuthIssue.InvalidCredential or AuthIssue.RevokedCredential =>
            "Incorrect username or password. Please try again.",
        AuthIssue.Forbidden =>
            "This account isn't allowed to sign in to this server.",
        AuthIssue.ServerUnreachable or AuthIssue.Timeout or AuthIssue.NetworkError =>
            "We couldn't reach the server. Check that it's online and try again.",
        AuthIssue.TlsError =>
            "The secure connection to the server failed. Check the server's HTTPS certificate.",
        AuthIssue.NotEmbyServer =>
            "That address doesn't look like an Emby server.",
        AuthIssue.ServerNotLinked =>
            "This Emby Connect account isn't linked to that server.",
        AuthIssue.WrongAddress =>
            "The server address doesn't look right. Check the address and port.",
        AuthIssue.ServerIdentityMismatch =>
            "The server at this address identifies as a different Emby server than the saved connection.",
        _ => "We couldn't sign in. Please check your details and try again."
    };

    private static string StatusTextForIssue(AuthIssue issue) => issue switch
    {
        AuthIssue.Timeout => "Connection timed out",
        AuthIssue.ServerUnreachable or AuthIssue.NetworkError => "Server is not responding",
        AuthIssue.WrongAddress => "Server address unavailable",
        AuthIssue.TlsError => "Secure connection failed",
        AuthIssue.NotEmbyServer or AuthIssue.HttpError or AuthIssue.InvalidResponse =>
            "Unexpected server response",
        AuthIssue.ServerIdentityMismatch => "Server identity does not match",
        AuthIssue.InvalidCredential or AuthIssue.RevokedCredential => "Authentication required",
        AuthIssue.MissingCredential => "Saved account information is incomplete",
        AuthIssue.Forbidden => "Access denied",
        AuthIssue.ServerNotLinked => "Server is not linked",
        _ => "Connection problem"
    };

    private static string StatusKindForIssue(AuthIssue issue) => issue switch
    {
        AuthIssue.InvalidCredential or AuthIssue.RevokedCredential or AuthIssue.MissingCredential or
            AuthIssue.Forbidden or AuthIssue.ServerNotLinked => "warn",
        _ => "error"
    };

    private static string BuildProblemMessage(ServerProfile profile, AuthResult result)
    {
        var name = string.IsNullOrWhiteSpace(profile.ServerName) ? profile.Name : profile.ServerName;
        return result.Issue switch
        {
            AuthIssue.Timeout =>
                $"The connection to {name} timed out. Check that your Emby server is running and reachable. Your saved connection and credentials are safe.",
            AuthIssue.ServerUnreachable =>
                $"We couldn't reach {name}. Check that your Emby server is running and connected to the network. Your saved connection and credentials are safe.",
            AuthIssue.NetworkError or AuthIssue.WrongAddress =>
                $"A network error prevented reaching {name}. Check the saved address and your network connection. Your saved connection and credentials are safe.",
            AuthIssue.TlsError =>
                $"The secure connection to {name} failed. Check the server's HTTPS certificate or address. Your saved connection and credentials are safe.",
            AuthIssue.NotEmbyServer =>
                $"The address for {name} responded, but it isn't an Emby server. The server may be offline or its address may have changed. Your saved connection was not changed.",
            AuthIssue.HttpError or AuthIssue.InvalidResponse =>
                $"{name} returned an unexpected response. Try again in a moment. Your saved connection and credentials are safe.",
            AuthIssue.ServerIdentityMismatch =>
                $"The server at the saved address identifies as a different Emby server than {name}. Your saved connection was not changed.",
            AuthIssue.InvalidCredential or AuthIssue.RevokedCredential =>
                "The saved session was rejected by the server. Sign in again to renew it.",
            AuthIssue.MissingCredential =>
                "The saved account is missing a credential. Sign in again to reconnect.",
            AuthIssue.Forbidden =>
                "The server refused access for the saved account. Sign in again or check your account permissions.",
            AuthIssue.ServerNotLinked =>
                "This Emby Connect account is no longer linked to the saved server. Sign in with Emby Connect again.",
            _ =>
                $"{name} isn't responding correctly right now. Try again in a moment. Your saved connection and credentials are safe."
        };
    }

    private async Task RetryRestoreAsync()
    {
        if (IsBusy) return;
        var profile = _problemProfile ?? _main.Settings.ActiveProfile;
        if (profile is null) return;
        if (!TryBeginOperation("Reconnecting…", out var cts)) return;
        var ct = cts.Token;
        var connected = false;
        var recovered = false;
        AuthResult? result = null;
        _main.Logger.Info("Setup", $"Retry: reconnecting profile='{profile.Name}' serverId='{profile.ServerId ?? "(none)"}'");
        try
        {
            // Try LAN rediscovery first so a changed server IP is recovered
            // by verified server identity without restarting the app.
            BusyText = "Scanning for your server and reconnecting…";
            result = await _main.Connection.RediscoverAndReconnectAsync(profile, ct);
            if (result.Success)
            {
                await _main.Connection.RefreshServerInformationAsync(ct);
                connected = true;
            }
        }
        catch (OperationCanceledException)
        {
            ConnectionProblemMessage = "Reconnect cancelled.";
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Reconnect failed: " + ex.Message);
            ConnectionProblemMessage = "The reconnect attempt failed. Please try again. Your saved connection and credentials are safe.";
        }
        finally
        {
            EndOperation(cts);
        }

        if (connected)
        {
            await _main.OnConnectedAsync(preferHome: true);
            return;
        }
        if (result is not null && result.Issue is AuthIssue.MissingCredential or AuthIssue.InvalidCredential or
            AuthIssue.RevokedCredential or AuthIssue.ServerNotLinked or AuthIssue.Forbidden)
        {
            BeginReauthenticate(profile, BuildProblemMessage(profile, result));
            recovered = true;
        }
        if (!recovered && result is not null)
        {
            ConnectionProblemAddress = string.IsNullOrWhiteSpace(profile.Url) ? "No address" : profile.Url;
            ConnectionProblemStatusText = StatusTextForIssue(result.Issue);
            ConnectionProblemStatusKind = StatusKindForIssue(result.Issue);
            ConnectionProblemMessage = BuildProblemMessage(profile, result);
        }
    }

    private void StartSignInForProblem()
    {
        var profile = _problemProfile ?? _main.Settings.ActiveProfile;
        if (profile is null) return;
        _setupOrigin = SetupOrigin.Startup;
        _editingProfileId = profile.Id;
        ApplyProfileToWizard(profile);
        ClearSecretFields();
        Username = profile.Username ?? string.Empty;
        AuthMethod = AuthMethod.UserPassword;
        ShowAdvancedAuth = false;
        WizardError = "Sign in to reconnect to your saved server.";
        SetStep(SetupStep.SignIn);
        _ = RefreshSignInAddressAsync(profile);
    }

    private void StartEditForProblem()
    {
        var profile = _problemProfile ?? _main.Settings.ActiveProfile;
        if (profile is null) return;
        BeginEditProfile(profile);
    }

    // ---------------------------------------------------------------- helpers

    private void Report(string message, string kind)
    {
        ResultText = message;
        ResultKind = kind;
    }

    private void AddVerification(string label, string status, string message) =>
        Verification.Add(new VerificationEntryViewModel(label, status, message));

    private bool TryBeginOperation(string busyText, out CancellationTokenSource cts)
    {
        if (IsBusy)
        {
            cts = null!;
            return false;
        }
        IsBusy = true;
        BusyText = busyText;
        cts = new CancellationTokenSource();
        _operationCts = cts;
        return true;
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_operationCts, cts)) _operationCts = null;
        try { cts.Dispose(); } catch { /* already disposed */ }
        IsBusy = false;
        BusyText = string.Empty;
    }

    private void RefreshProfiles(string? selectId = null)
    {
        var currentId = selectId ?? _selectedProfile?.Profile.Id;
        Profiles.Clear();
        foreach (var profile in _main.Settings.Current.Profiles
                     .OrderByDescending(p => p.IsDefault)
                     .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            Profiles.Add(new ProfileCardViewModel(profile));

        OnPropertyChanged(nameof(HasProfiles));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanDismissWizard));

        var match = currentId is null ? null : Profiles.FirstOrDefault(c => c.Profile.Id == currentId);
        _selectedProfile = match;
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(IsNewConnection));
    }

    private void LoadProfile(ServerProfile profile)
    {
        _signInMode = SignInMode.ManualServer;
        OnPropertyChanged(nameof(SignInMode));
        OnPropertyChanged(nameof(IsEmbyConnectMode));
        OnPropertyChanged(nameof(IsManualMode));

        ConnectionName = profile.Name;
        ParseUrl(profile.Url);
        Username = profile.Username ?? string.Empty;
        AuthMethod = profile.AuthMethod;
        AllowInsecureHttp = profile.AllowInsecureHttp;
        _rememberCredentials = profile.RememberCredentials;
        OnPropertyChanged(nameof(RememberCredentials));

        var credentials = _main.Settings.LoadCredentials(profile.Id);
        ApiKey = credentials.ApiKey ?? string.Empty;
        AccessToken = credentials.AccessToken ?? string.Empty;
        Password = credentials.Password ?? string.Empty;

        ResultText = profile.LastStatusMessage ?? string.Empty;
        ResultKind = profile.LastStatus switch
        {
            ConnectionStatus.Connected => "ok",
            ConnectionStatus.InvalidCredentials or ConnectionStatus.ServerUnreachable or
                ConnectionStatus.ConnectionError or ConnectionStatus.NotEmbyServer or
                ConnectionStatus.TlsError or ConnectionStatus.NotAuthorized => "error",
            ConnectionStatus.AuthenticationRequired => "warn",
            _ => string.Empty
        };

        Verification.Clear();
        if (!string.IsNullOrWhiteSpace(profile.ServerName))
            AddVerification("Server identity", "ok",
                $"{profile.ServerName} · {(string.IsNullOrWhiteSpace(profile.ServerVersion) ? "Emby" : "Emby " + profile.ServerVersion)}");
        if (!string.IsNullOrWhiteSpace(profile.ServerId))
            AddVerification("Server ID", "ok", profile.ServerId!);
        if (profile.IsEmbyConnect)
            AddVerification("Sign-in", "ok", "Emby Connect" +
                (string.IsNullOrWhiteSpace(profile.ConnectUserName) ? string.Empty : " · " + profile.ConnectUserName));
        if (!string.IsNullOrWhiteSpace(profile.UserDisplayName) || !string.IsNullOrWhiteSpace(profile.Username))
            AddVerification("Account", "ok", profile.UserDisplayName ?? profile.Username!);
    }

    private void ParseUrl(string url)
    {
        var normalized = ServerAddress.Normalize(url);
        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            _host = uri.Host;
            _port = uri.Port.ToString();
            _useHttps = uri.Scheme == Uri.UriSchemeHttps;
            _basePath = uri.AbsolutePath.Trim('/');
        }
        else
        {
            _host = url;
            _port = ServerAddress.DefaultHttpPort.ToString();
            _useHttps = false;
            _basePath = string.Empty;
        }
        OnPropertyChanged(nameof(Host));
        OnPropertyChanged(nameof(Port));
        OnPropertyChanged(nameof(UseHttps));
        OnPropertyChanged(nameof(BasePath));
        OnPropertyChanged(nameof(EffectiveUrl));
    }

    private void NewConnection()
    {
        _selectedProfile = null;
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(IsNewConnection));

        ConnectionName = "New connection";
        ParseUrl(string.Empty);
        Username = string.Empty;
        Password = string.Empty;
        ApiKey = string.Empty;
        AccessToken = string.Empty;
        AuthMethod = AuthMethod.UserPassword;
        AllowInsecureHttp = false;
        _rememberCredentials = _main.Settings.Current.RememberCredentials;
        OnPropertyChanged(nameof(RememberCredentials));
        ShowApiKey = false;
        ShowPassword = false;
        ShowAccessToken = false;
        IsDeleteConfirmVisible = false;
        Verification.Clear();
        Report("Enter a server address, then verify or connect.", "muted");
    }

    private ServerProfile ApplyEditor(ServerProfile profile)
    {
        profile.Name = string.IsNullOrWhiteSpace(ConnectionName) ? DeriveName(EffectiveUrl) : ConnectionName.Trim();
        profile.Url = EffectiveUrl;
        profile.Username = Username;
        profile.AuthMethod = AuthMethod;
        profile.AllowInsecureHttp = AllowInsecureHttp;
        if (profile.LastStatus == ConnectionStatus.Unknown)
            profile.LastStatus = ConnectionStatus.Disconnected;
        return profile;
    }

    private string CurrentSecret() => AuthMethod switch
    {
        AuthMethod.ApiKey => ApiKey,
        AuthMethod.UserPassword => Password,
        _ => AccessToken
    };

    private bool ValidateUrl(out string normalized)
    {
        if (!ServerAddress.TryBuildUrl(Host, Port, UseHttps, BasePath, out normalized, out var error))
        {
            Report(error, "error");
            AddVerification("Server address", "error", error);
            return false;
        }
        return true;
    }

    private bool CheckInsecurePolicy(string normalized)
    {
        var uri = new Uri(normalized);
        if (uri.Scheme == Uri.UriSchemeHttp && !AllowInsecureHttp && !IsLocalOrPrivate(uri.Host))
        {
            Report("Insecure HTTP to a server outside your local network requires explicit approval. Tick the checkbox to continue.", "error");
            AddVerification("Transport", "warn", "Remote HTTP requires explicit approval.");
            return false;
        }
        return true;
    }

    // ------------------------------------------------------------ legacy actions

    private void SaveProfile()
    {
        if (!ValidateUrl(out _)) return;
        var selected = SelectedProfile?.Profile;
        var profile = ApplyEditor(selected is null ? new ServerProfile() : CloneProfile(selected));
        profile.IsPending = false;
        var save = _main.Settings.AddOrUpdateProfile(profile);
        if (!save.Success)
        {
            _main.Settings.Load();
            Report("Connection could not be saved: " + (save.Error ?? "storage error"), "error");
            return;
        }
        RefreshProfiles(profile.Id);
        Report("Connection saved.", "ok");
    }

    private void RenameProfile()
    {
        if (SelectedProfile is null) { SaveProfile(); return; }
        if (string.IsNullOrWhiteSpace(ConnectionName)) return;
        var save = _main.Settings.RenameProfile(SelectedProfile.Profile.Id, ConnectionName);
        if (!save.Success)
        {
            Report("Connection could not be renamed: " + (save.Error ?? "storage error"), "error");
            return;
        }
        RefreshProfiles(SelectedProfile.Profile.Id);
        Report("Connection renamed.", "ok");
    }

    private void DuplicateProfile()
    {
        var id = SelectedProfile?.Profile.Id ?? _main.Settings.Current.ActiveProfileId;
        if (id is null) return;
        var copy = _main.Settings.DuplicateProfile(id);
        if (copy is null) return;
        RefreshProfiles(copy.Id);
        SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == copy.Id);
        Report($"Duplicated connection as '{copy.Name}'.", "ok");
    }

    private void SetDefaultProfile()
    {
        var id = SelectedProfile?.Profile.Id ?? _main.Settings.Current.ActiveProfileId;
        if (id is null) return;
        var save = _main.Settings.SetDefaultProfile(id);
        if (!save.Success)
        {
            Report("Default connection could not be saved: " + (save.Error ?? "storage error"), "error");
            return;
        }
        RefreshProfiles(id);
        Report("Default connection updated.", "ok");
    }

    private async Task DeleteProfileAsync()
    {
        var profile = SelectedProfile?.Profile;
        if (profile is null) return;

        try
        {
            if (_main.Connection.Profile?.Id == profile.Id)
                await _main.Connection.DisconnectAsync(revokeToken: false, clearSecrets: true);
            var removed = _main.Settings.RemoveProfile(profile.Id);
            if (!removed.Success)
            {
                Report("Connection could not be deleted: " + (removed.Error ?? "storage error"), "error");
                return;
            }
            IsDeleteConfirmVisible = false;
            RefreshProfiles();
            if (Profiles.Count > 0) SelectedProfile = Profiles[0];
            else NewConnection();
            Report($"Connection '{profile.Name}' deleted.", "ok");
        }
        catch (Exception ex)
        {
            _main.Logger.Warning("Setup", "Could not delete saved connection: " + ex.Message);
            Report("Connection could not be deleted.", "error");
        }
    }

    private async Task VerifyAsync()
    {
        if (!TryBeginOperation("Verifying connection…", out var cts)) return;
        var ct = cts.Token;
        Verification.Clear();
        try
        {
            if (!ValidateUrl(out var normalized)) return;

            // Verify against a pending copy. Do not persist or activate a
            // profile until server identity, address and authentication succeed.
            var profile = ApplyEditor(SelectedProfile?.Profile is { } selected
                ? CloneProfile(selected)
                : new ServerProfile());
            profile.IsPending = true;

            var probe = await _main.Connection.TestAsync(normalized, ct);
            if (probe.Success)
                AddVerification("Server reachable", "ok",
                    $"{probe.Info?.ServerName} · Emby {probe.Info?.Version} · {probe.DurationMs} ms");
            else
            {
                AddVerification("Server reachable", "error", probe.Error ?? "The server did not answer.");
                AddVerification("Server identified", "error", probe.IsEmby
                    ? "The endpoint did not identify as an Emby Server."
                    : "No compatible Emby Server API was found at this address.");
                Report(probe.Error ?? "Server unreachable.", "error");
                return;
            }

            var secret = CurrentSecret();
            if (string.IsNullOrWhiteSpace(secret))
            {
                AddVerification("Authentication", "warn", "Enter a credential to verify authentication.");
                Report("Server reachable, but no credential was entered.", "warn");
                return;
            }

            if (!CheckInsecurePolicy(normalized)) return;

            var result = await _main.Connection.VerifyAsync(profile, secret, AuthMethod, ct, updateProfile: false);
            AddVerification("Authentication", result.Success ? "ok" : "error", result.Message);
            if (result.ServerInfo is not null)
                AddVerification("Server identity", "ok",
                    $"{result.ServerInfo.ServerName} · Emby {result.ServerInfo.Version} · ID {result.ServerInfo.Id}");
            if (result.Success)
            {
                profile.IsPending = false;
                profile.ServerId = result.ServerId ?? profile.ServerId;
                profile.ServerName = result.ServerInfo?.ServerName ?? profile.ServerName;
                profile.ServerVersion = result.ServerInfo?.Version ?? profile.ServerVersion;
                profile.UserId = result.UserId ?? profile.UserId;
                profile.UserDisplayName = result.User?.Name ?? profile.UserDisplayName;
                var save = _main.Settings.AddOrUpdateProfile(profile);
                if (!save.Success)
                {
                    Report("Verified, but the connection could not be saved: " + (save.Error ?? "storage error"), "error");
                    return;
                }
                RefreshProfiles(profile.Id);
                if (!string.IsNullOrWhiteSpace(result.UserId))
                    AddVerification("User identity", "ok", result.User?.Name ?? result.UserId!);
                else
                    AddVerification("User identity", "warn",
                        "Server-level credential (API key): no user account is attached.");
            }

            Report(result.Message, result.Success ? "ok" : "error");
        }
        catch (OperationCanceledException)
        {
            Report("Verification cancelled.", "warn");
        }
        finally
        {
            EndOperation(cts);
            RefreshProfiles(SelectedProfile?.Profile.Id);
        }
    }

    private async Task ConnectAsync()
    {
        if (!TryBeginOperation("Connecting…", out var cts)) return;
        var ct = cts.Token;
        try
        {
            if (!ValidateUrl(out var normalized)) return;
            if (!CheckInsecurePolicy(normalized)) return;

            var secret = CurrentSecret();
            if (string.IsNullOrWhiteSpace(secret))
            {
                Report(AuthMethod switch
                {
                    AuthMethod.ApiKey => "Enter an API key.",
                    AuthMethod.UserPassword => "Enter a password.",
                    _ => "Enter an access token."
                }, "error");
                return;
            }

            var profile = ApplyEditor(SelectedProfile?.Profile is { } selected
                ? CloneProfile(selected)
                : new ServerProfile());
            profile.IsPending = true;
            profile.RememberCredentials = RememberCredentials;

            var result = await _main.Connection.ConnectAsync(profile, secret, ct);
            if (!result.Success)
            {
                Report(result.Error ?? "Authentication failed.", "error");
                return;
            }

            await _main.Connection.RefreshServerInformationAsync(ct);
            RefreshProfiles(profile.Id);

            var who = result.User?.Name ?? profile.Username;
            Report(string.IsNullOrWhiteSpace(who)
                    ? "Connected (server-level credential)."
                    : $"Authenticated as {who}.",
                "ok");
            _main.Logger.Info("Setup", $"Connected profile '{profile.Name}'.");
            await _main.OnConnectedAsync(preferHome: true);
        }
        catch (OperationCanceledException)
        {
            Report("Connection cancelled.", "warn");
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task DisconnectAsync()
    {
        if (!TryBeginOperation("Disconnecting…", out var cts)) return;
        try
        {
            await _main.Connection.DisconnectAsync(revokeToken: false, clearSecrets: false);
            RefreshProfiles(SelectedProfile?.Profile.Id);
            Report("Disconnected. The saved connection is kept.", "ok");
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task RefreshAccountAsync()
    {
        if (!TryBeginOperation("Refreshing account information…", out var cts)) return;
        try
        {
            var info = await _main.Connection.RefreshServerInformationAsync(cts.Token);
            if (info is null)
            {
                Report("Connect to a server first.", "warn");
                return;
            }
            RefreshProfiles(SelectedProfile?.Profile.Id);
            Verification.Clear();
            AddVerification("Server identity", "ok", $"{info.ServerName} · Emby {info.Version} · ID {info.Id}");
            var user = _main.Connection.User;
            AddVerification("Account", user is null ? "warn" : "ok", user?.Name ?? "Server-level credential");
            var libraries = _main.Connection.Profile?.LibraryCount;
            AddVerification("Libraries", libraries is null ? "muted" : "ok",
                libraries is null ? "Not reported" : $"{libraries} accessible libraries");
            Report("Server and account information refreshed.", "ok");
        }
        finally
        {
            EndOperation(cts);
        }
    }

    // ------------------------------------------------------------ Emby Connect

    private async Task RestoreConnectAccountIfNeededAsync()
    {
        if (_connectRestoreAttempted || IsConnectSignedIn || IsBusy) return;
        _connectRestoreAttempted = true;
        if (_main.Settings.LoadConnectSession() is null) return;

        if (!TryBeginOperation("Checking your Emby Connect account…", out var cts)) return;
        try
        {
            var result = await _main.Connection.LoadSavedConnectAccountAsync(cts.Token);
            if (result.Success && result.Session is not null)
            {
                _connectSession = result.Session;
                IsConnectSignedIn = true;
                if (string.IsNullOrWhiteSpace(ConnectUsername))
                    ConnectUsername = result.Session.UserName;
                ConnectAccountText = "Signed in as " + (result.Session.DisplayName ?? result.Session.UserName);
                ConnectError = result.ServersError ?? string.Empty;
                ConnectStatusText = "Saved Emby Connect session restored. Checking your servers…";
                SetConnectServers(result.Servers);
                await ProbeAndRefreshServersAsync(result.Servers, cts.Token);
                if (_step == SetupStep.EmbyConnectSignIn)
                    SetStep(SetupStep.EmbyConnectServers);
                if (string.IsNullOrWhiteSpace(ConnectError))
                    ConnectStatusText = ConnectServers.Count == 0
                        ? "No Emby servers are linked to this Emby Connect account yet."
                        : "Choose a server to connect to.";
            }
            else if (result.Issue != AuthIssue.MissingCredential)
            {
                ConnectStatusText = result.Error ?? "The saved Emby Connect session could not be restored.";
            }
        }
        catch (OperationCanceledException)
        {
            ConnectStatusText = "Emby Connect check cancelled.";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task ConnectSignInAsync()
    {
        ConnectError = string.Empty;
        ConnectStatusText = string.Empty;
        if (string.IsNullOrWhiteSpace(ConnectUsername))
        {
            ConnectError = "Enter your Emby Connect username or email.";
            return;
        }
        if (string.IsNullOrEmpty(ConnectPassword))
        {
            ConnectError = "Enter your Emby Connect password.";
            return;
        }

        if (!TryBeginOperation("Signing in to Emby Connect…", out var cts)) return;
        var ct = cts.Token;
        try
        {
            var result = await _main.Connection.SignInToEmbyConnectAsync(
                ConnectUsername.Trim(), ConnectPassword, RememberConnect, ct);
            if (!result.Success || result.Session is null)
            {
                ConnectError = result.Error ?? "Emby Connect sign-in failed.";
                Report(ConnectError, "error");
                return;
            }

            _connectSession = result.Session;
            IsConnectSignedIn = true;
            ConnectPassword = string.Empty;
            ConnectAccountText = "Signed in as " + (result.Session.DisplayName ?? result.Session.UserName);
            ConnectError = result.ServersError ?? string.Empty;
            ConnectStatusText = "Signed in. Checking your servers…";
            SetConnectServers(result.Servers);
            Report("Emby Connect sign-in succeeded.", "ok");

            await ProbeAndRefreshServersAsync(result.Servers, ct);
            if (string.IsNullOrWhiteSpace(ConnectError))
            {
                ConnectStatusText = ConnectServers.Count == 0
                    ? "No Emby servers are linked to this Emby Connect account yet."
                    : "Choose a server to connect to.";
            }
            if (_step == SetupStep.EmbyConnectSignIn)
                SetStep(SetupStep.EmbyConnectServers);
        }
        catch (OperationCanceledException)
        {
            Report("Emby Connect sign-in cancelled.", "warn");
            ConnectStatusText = "Sign-in cancelled.";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private void ConnectSignOut()
    {
        _main.Connection.SignOutOfEmbyConnect();
        _connectSession = null;
        IsConnectSignedIn = false;
        ConnectServers.Clear();
        NotifyConnectServerLists();
        ConnectAccountText = string.Empty;
        ConnectError = string.Empty;
        ConnectStatusText = "Signed out of Emby Connect.";
        _connectRestoreAttempted = false;
        if (_step == SetupStep.EmbyConnectServers) SetStep(SetupStep.EmbyConnectSignIn);
        Report("Signed out of Emby Connect.", "muted");
    }

    private async Task RefreshConnectServersAsync()
    {
        if (!TryBeginOperation("Refreshing your Emby Connect servers…", out var cts)) return;
        var ct = cts.Token;
        try
        {
            if (_connectSession is null)
            {
                var restored = await _main.Connection.LoadSavedConnectAccountAsync(ct);
                if (!restored.Success || restored.Session is null)
                {
                    ConnectError = restored.Error ?? "Sign in to Emby Connect first.";
                    return;
                }
                _connectSession = restored.Session;
                IsConnectSignedIn = true;
                ConnectAccountText = "Signed in as " + (restored.Session.DisplayName ?? restored.Session.UserName);
                await ProbeAndRefreshServersAsync(restored.Servers, ct);
                return;
            }

            var servers = await _main.Connection.ConnectService.GetServersAsync(_connectSession, ct);
            if (!servers.Success)
            {
                ConnectError = servers.Error ?? "Could not refresh the server list.";
                Report(ConnectError, "error");
                return;
            }
            ConnectError = string.Empty;
            SetConnectServers(servers.Servers);
            await ProbeAndRefreshServersAsync(servers.Servers, ct);
            ConnectStatusText = ConnectServers.Count == 0
                ? "No Emby servers are linked to this Emby Connect account yet."
                : "Choose a server to connect to.";
        }
        catch (OperationCanceledException)
        {
            ConnectStatusText = "Refresh cancelled.";
        }
        finally
        {
            EndOperation(cts);
        }
    }

    private async Task ProbeAndRefreshServersAsync(IReadOnlyList<EmbyConnectServer> servers, CancellationToken ct)
    {
        if (servers.Count == 0)
        {
            NotifyConnectServerLists();
            return;
        }
        BusyText = "Checking which servers are reachable…";
        try
        {
            await _main.Connection.ProbeConnectServersAsync(_connectSession!, servers, ct);
        }
        catch (OperationCanceledException)
        {
            // Keep the server list with whatever state was reached.
        }
        SetConnectServers(servers);
    }

    private void SetConnectServers(IReadOnlyList<EmbyConnectServer> servers)
    {
        ConnectServers.Clear();
        foreach (var server in servers)
            ConnectServers.Add(new ConnectServerItem(server));
        NotifyConnectServerLists();
    }

    private async Task ConnectToServerAsync(ConnectServerItem item)
    {
        if (_connectSession is null)
        {
            ConnectError = "Sign in to Emby Connect first.";
            return;
        }
        if (!TryBeginOperation($"Connecting to {item.Name}…", out var cts)) return;
        var ct = cts.Token;
        var success = false;
        try
        {
            ConnectError = string.Empty;
            ConnectStatusText = $"Connecting to {item.Name}…";
            var result = await _main.Connection.ConnectViaEmbyConnectAsync(
                _connectSession, item.Server, RememberConnect, ct);
            if (!result.Success)
            {
                ConnectError = result.Error ?? "The Emby server could not be reached.";
                Report(ConnectError, "error");
                return;
            }

            BusyText = "Loading user information and libraries…";
            await _main.Connection.RefreshServerInformationAsync(ct);
            RefreshProfiles();
            var profileId = _main.Connection.Profile?.Id;
            if (profileId is not null) RefreshProfiles(profileId);

            var serverName = _main.Connection.ServerInfo?.ServerName ?? item.Name;
            var who = result.User?.Name ?? _main.Connection.Profile?.Username;
            SuccessMessage = string.IsNullOrWhiteSpace(who)
                ? $"Connected to {serverName}"
                : $"Connected to {serverName} as {who}";
            ConnectStatusText = "Connected to " + serverName + ".";
            Report(SuccessMessage, "ok");
            _main.Logger.Info("Setup", $"Connected Emby Connect server '{item.Name}'.");
            SetStep(SetupStep.Success);
            success = true;
        }
        catch (OperationCanceledException)
        {
            Report("Connection cancelled.", "warn");
            ConnectStatusText = "Connection cancelled.";
        }
        finally
        {
            EndOperation(cts);
        }

        if (success)
        {
            await Task.Delay(650);
            await _main.OnConnectedAsync(preferHome: true);
        }
    }

    // ----------------------------------------------------------- LAN discovery

    private async Task DiscoverServersAsync()
    {
        if (!TryBeginOperation("Searching for Emby servers on your network…", out var cts)) return;
        var ct = cts.Token;
        try
        {
            DiscoveredServers.Clear();
            NotifyConnectServerLists();
            var discovered = await _main.Connection.DiscoverServersAsync(TimeSpan.FromSeconds(3), ct);
            foreach (var server in discovered)
                DiscoveredServers.Add(new DiscoveredServerItem(server));
            NotifyConnectServerLists();
            _discoveryStatusText = discovered.Count == 0
                ? "No Emby servers answered on the local network. You can still enter the address manually."
                : $"Found {discovered.Count} server(s). Select one to continue.";
            OnPropertyChanged(nameof(DiscoveryStatusText));
            Report(_discoveryStatusText, discovered.Count > 0 ? "ok" : "warn");
        }
        catch (OperationCanceledException)
        {
            _discoveryStatusText = "Network discovery cancelled.";
            OnPropertyChanged(nameof(DiscoveryStatusText));
            Report(_discoveryStatusText, "warn");
        }
        catch (Exception ex)
        {
            _discoveryStatusText = "Network discovery failed: " + ex.Message;
            OnPropertyChanged(nameof(DiscoveryStatusText));
            Report(_discoveryStatusText, "error");
        }
        finally
        {
            EndOperation(cts);
            NotifyConnectServerLists();
        }
    }

    private async Task UseDiscoveredServerAsync(DiscoveredServerItem item)
    {
        ParseUrl(item.Server.Url);
        ConnectionName = item.Name;
        ServerUrlInput = item.Address;
        _signInMode = SignInMode.ManualServer;
        OnPropertyChanged(nameof(SignInMode));
        OnPropertyChanged(nameof(IsEmbyConnectMode));
        OnPropertyChanged(nameof(IsManualMode));
        SetStep(SetupStep.ManualAddress);
        await ProbeAddressAsync(item.Address, item.Name, item.ServerVersion, item.Server.Id);
    }

    private static bool IsLocalOrPrivate(string host)
    {
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("127.0.0.1", StringComparison.Ordinal) ||
            host.Equals("::1", StringComparison.Ordinal) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!IPAddress.TryParse(host, out var address)) return false;
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 10) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
        }
        return address.IsIPv6LinkLocal;
    }

    private static string DeriveName(string url)
    {
        if (Uri.TryCreate(ServerAddress.Normalize(url), UriKind.Absolute, out var uri))
            return uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port);
        return "Emby server";
    }
}
