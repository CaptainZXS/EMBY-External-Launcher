using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Emby.ApiClient.Model;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Func<object?, bool>? _canExecute;
    private readonly Action<object?> _execute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public enum AppPage
{
    Setup, Dashboard, Libraries, Details, Search, Server, Players, Diagnostics, Settings,
    VideoPlayer, AudioPlayer, Remote
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppLogger _logger;
    private readonly SettingsManager _settings;
    private readonly ConnectionManager _connection;
    private object? _currentView;
    private string _pageTitle = "Setup";
    private string _statusText = "Not connected";
    private bool _isConnected;
    private AppPage _currentPage = AppPage.Setup;
    private string _toastText = string.Empty;
    private bool _isToastVisible;
    private readonly System.Windows.Threading.DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public AppLogger Logger => _logger;
    public SettingsManager Settings => _settings;
    public ConnectionManager Connection => _connection;

    public SetupViewModel Setup { get; }
    public DashboardViewModel Dashboard { get; }
    public LibraryViewModel Library { get; }
    public DetailsViewModel Details { get; }
    public SearchViewModel Search { get; }
    public ServerViewModel Server { get; }
    public PlayersViewModel Players { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public SettingsViewModel SettingsVm { get; }
    public RemoteViewModel Remote { get; }

    /// <summary>Currently displayed application page (used by remote navigation).</summary>
    public AppPage CurrentPage => _currentPage;

    // Dedicated in-app players (attached during startup; see App.xaml.cs).
    public VideoPlayerViewModel? VideoPlayerVm { get; private set; }
    public AudioPlayerViewModel? AudioPlayerVm { get; private set; }
    public object? VideoPlayerView { get; private set; }
    public object? AudioPlayerView { get; private set; }
    public object? MiniPlayer { get; private set; }

    private bool _isMiniPlayerVisible;
    public bool IsMiniPlayerVisible
    {
        get => _isMiniPlayerVisible;
        private set
        {
            if (Set(ref _isMiniPlayerVisible, value)) OnPropertyChanged(nameof(ShowMiniPlayer));
        }
    }

    public bool ShowMiniPlayer => IsMiniPlayerVisible && IsChromeVisible;

    private bool _isPlayerImmersive;

    /// <summary>When true the sidebar and page header are hidden for an edge-to-edge player.</summary>
    public bool IsChromeVisible => !_isPlayerImmersive;

    public void SetPlayerImmersive(bool immersive)
    {
        if (_isPlayerImmersive == immersive) return;
        _isPlayerImmersive = immersive;
        OnPropertyChanged(nameof(IsChromeVisible));
        OnPropertyChanged(nameof(ShowMiniPlayer));
    }

    public string SidebarToggleLabel => IsSidebarCollapsed ? "Expand" : "Collapse";

    /// <summary>Persisted expand/collapse state of the minimal sidebar.</summary>
    public bool IsSidebarCollapsed
    {
        get => _settings.Current.General.SidebarCollapsed;
        set
        {
            if (_settings.Current.General.SidebarCollapsed == value) return;
            _settings.Current.General.SidebarCollapsed = value;
            _settings.Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SidebarToggleLabel));
        }
    }

    public void AttachPlayers(VideoPlayerViewModel videoVm, AudioPlayerViewModel audioVm,
        object videoView, object audioView, object miniView)
    {
        VideoPlayerVm = videoVm;
        AudioPlayerVm = audioVm;
        VideoPlayerView = videoView;
        AudioPlayerView = audioView;
        MiniPlayer = miniView;
        audioVm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AudioPlayerViewModel.IsMiniPlayerVisible))
                IsMiniPlayerVisible = audioVm.IsMiniPlayerVisible;
        };
    }

    /// <summary>Play a video in the internal player, or with the configured external player.</summary>
    public async Task PlayVideoAsync(BaseItemDto item, bool transcode = false,
        IReadOnlyList<BaseItemDto>? queue = null)
    {
        if (_settings.Current.Playback.UseInternalVideoPlayer)
        {
            if (VideoPlayerVm is null)
            {
                var info = Services.PlaybackErrorClassifier.EngineInitialization(App.PlaybackInitializationError);
                ShowToast(info.Message);
                return;
            }
            // Show the player surface first so LibVLCSharp can attach its native
            // video output before the stream opens, then start playback.
            Navigate(AppPage.VideoPlayer);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            await VideoPlayerVm.OpenAsync(item, transcode, queue);
        }
        else if (_connection.Playback is not null)
        {
            // External players manage their own window; close a floating PiP
            // window and hide PiP availability for the built-in player.
            Services.PictureInPictureService.Close();
            VideoPlayerVm?.NotifyExternalPlaybackChanged();
            var ok = await _connection.Playback.StartWithOptionsAsync(
                item, null, null, null, null, transcode, queue: queue);
            VideoPlayerVm?.NotifyExternalPlaybackChanged();
            if (!ok) ShowToast("The external player could not be started.");
        }
        else ShowToast("Connect to a server before playing media.");
    }

    /// <summary>Route an item to the correct internal player based on its media type.</summary>
    public Task PlayItemAsync(BaseItemDto item, bool transcode = false,
        IReadOnlyList<BaseItemDto>? queue = null) =>
        string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase)
            ? PlayAudioQueueAsync(new[] { item })
            : PlayVideoAsync(item, transcode, queue);

    /// <summary>Start a music queue in the dedicated audio player.</summary>
    public async Task PlayAudioQueueAsync(IReadOnlyList<BaseItemDto> tracks, int startIndex = 0)
    {
        if (AudioPlayerVm is null) return;
        await AudioPlayerVm.OpenQueueAsync(tracks, startIndex);
        if (_settings.Current.Playback.UseInternalAudioPlayer)
        {
            Navigate(AppPage.AudioPlayer);
        }
    }

    public object? CurrentView
    {
        get => _currentView;
        private set => Set(ref _currentView, value);
    }

    public string PageTitle
    {
        get => _pageTitle;
        private set => Set(ref _pageTitle, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (Set(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(CanBrowse));
                NavigateDashboardCommand.RaiseCanExecuteChanged();
                NavigateLibrariesCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanBrowse => IsConnected;

    public bool IsHomeActive => _currentPage == AppPage.Dashboard;
    public bool IsRemoteActive => _currentPage == AppPage.Remote;
    public bool IsLibrariesActive => _currentPage is AppPage.Libraries or AppPage.Details;
    public bool IsSearchActive => _currentPage == AppPage.Search;
    public bool IsSettingsActive => _currentPage == AppPage.Settings;
    public bool IsConnectionActive => _currentPage == AppPage.Setup;
    public bool IsPlayersActive => _currentPage == AppPage.Players;
    public bool IsDiagnosticsActive => _currentPage == AppPage.Diagnostics;
    public bool IsServerActive => _currentPage == AppPage.Server;

    public string ToastText { get => _toastText; private set => Set(ref _toastText, value); }
    public bool IsToastVisible { get => _isToastVisible; private set => Set(ref _isToastVisible, value); }

    /// <summary>Shows a short in-app notification; gated by the notification preferences at the call site.</summary>
    public void ShowToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        RunOnUi(() =>
        {
            ToastText = message;
            IsToastVisible = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        });
    }

    /// <summary>
    /// Connection events can be raised from worker threads; bound WPF state
    /// must only change on the dispatcher thread.
    /// </summary>
    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public ICommand NavigateSetupCommand { get; }
    public RelayCommand NavigateDashboardCommand { get; }
    public RelayCommand NavigateLibrariesCommand { get; }
    public ICommand NavigateServerCommand { get; }
    public ICommand NavigatePlayersCommand { get; }
    public ICommand NavigateDiagnosticsCommand { get; }
    public ICommand NavigateSettingsCommand { get; }
    public RelayCommand NavigateSearchCommand { get; }
    public ICommand NavigateRemoteCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand ToggleSidebarCommand { get; }
    public ICommand MinimizeCommand { get; }
    public ICommand ExitCommand { get; }

    public MainViewModel(AppLogger logger, SettingsManager settings, ConnectionManager connection,
        Views.SetupView setupView, Views.DashboardView dashboardView, Views.LibraryView libraryView,
        Views.DetailsView detailsView, Views.ServerView serverView, Views.PlayersView playersView,
        Views.DiagnosticsView diagnosticsView, Views.SettingsView settingsView, Views.SearchView searchView,
        Views.RemoteView remoteView)
    {
        _logger = logger;
        _settings = settings;
        _connection = connection;

        Setup = new SetupViewModel(this);
        Dashboard = new DashboardViewModel(this);
        Library = new LibraryViewModel(this);
        Details = new DetailsViewModel(this);
        Search = new SearchViewModel(this);
        Server = new ServerViewModel(this);
        Players = new PlayersViewModel(this);
        Diagnostics = new DiagnosticsViewModel(this);
        SettingsVm = new SettingsViewModel(this);
        Remote = new RemoteViewModel(this);

        setupView.DataContext = Setup;
        dashboardView.DataContext = Dashboard;
        libraryView.DataContext = Library;
        detailsView.DataContext = Details;
        searchView.DataContext = Search;
        serverView.DataContext = Server;
        playersView.DataContext = Players;
        diagnosticsView.DataContext = Diagnostics;
        settingsView.DataContext = SettingsVm;
        remoteView.DataContext = Remote;

        NavigateSetupCommand = new RelayCommand(_ => Navigate(AppPage.Setup));
        NavigateDashboardCommand = new RelayCommand(_ => Navigate(AppPage.Dashboard), _ => IsConnected);
        NavigateLibrariesCommand = new RelayCommand(_ => Navigate(AppPage.Libraries), _ => IsConnected);
        NavigateServerCommand = new RelayCommand(_ => Navigate(AppPage.Server), _ => IsConnected);
        NavigatePlayersCommand = new RelayCommand(_ => Navigate(AppPage.Players));
        NavigateDiagnosticsCommand = new RelayCommand(_ => Navigate(AppPage.Diagnostics));
        NavigateSettingsCommand = new RelayCommand(_ => Navigate(AppPage.Settings));
        NavigateSearchCommand = new RelayCommand(_ => Navigate(AppPage.Search), _ => IsConnected);
        NavigateRemoteCommand = new RelayCommand(_ => Navigate(AppPage.Remote));
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());
        ToggleSidebarCommand = new RelayCommand(_ => IsSidebarCollapsed = !IsSidebarCollapsed);
        MinimizeCommand = new RelayCommand(_ =>
        {
            if (System.Windows.Application.Current?.MainWindow is { } window)
                window.WindowState = System.Windows.WindowState.Minimized;
        });
        ExitCommand = new RelayCommand(_ => System.Windows.Application.Current?.MainWindow?.Close());

        connection.StatusChanged += (_, text) =>
        {
            StatusText = text;
            IsConnected = connection.IsConnected;
            if (text.StartsWith("Playback:", StringComparison.Ordinal) &&
                _settings.Current.Notifications.PlaybackNotifications)
                ShowToast(text);
        };
        connection.StateChanged += (_, state) =>
        {
            if (!_settings.Current.Notifications.ConnectionNotifications) return;
            var message = state switch
            {
                ConnectionStatus.Connected => "Connected to " + (connection.ServerInfo?.ServerName
                    ?? connection.Profile?.ServerName ?? "server"),
                ConnectionStatus.Disconnected => "Disconnected from the server",
                ConnectionStatus.AuthenticationRequired => "Sign in again to continue",
                ConnectionStatus.InvalidCredentials => "The server rejected the credential",
                ConnectionStatus.ServerUnreachable => "The server is unreachable",
                ConnectionStatus.ConnectionError => "Connection error",
                ConnectionStatus.NotEmbyServer => "The address is not an Emby Server",
                ConnectionStatus.TlsError => "The secure connection (HTTPS) failed",
                ConnectionStatus.NotAuthorized => "The server refused access for this account",
                _ => null
            };
            if (message is not null) ShowToast(message);
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            IsToastVisible = false;
        };

        Navigate(AppPage.Setup);
    }

    public void Navigate(AppPage page)
    {
        switch (page)
        {
            case AppPage.Setup: CurrentView = GetView<Views.SetupView>(); break;
            case AppPage.Dashboard:
                CurrentView = GetView<Views.DashboardView>();
                _ = Dashboard.LoadAsync();
                break;
            case AppPage.Libraries:
                CurrentView = GetView<Views.LibraryView>();
                _ = Library.LoadAsync();
                break;
            case AppPage.Details: CurrentView = GetView<Views.DetailsView>(); break;
            case AppPage.Search: CurrentView = GetView<Views.SearchView>(); break;
            case AppPage.Server:
                CurrentView = GetView<Views.ServerView>();
                Server.Refresh();
                break;
            case AppPage.Players: CurrentView = GetView<Views.PlayersView>(); break;
            case AppPage.Diagnostics: CurrentView = GetView<Views.DiagnosticsView>(); break;
            case AppPage.Settings:
                CurrentView = GetView<Views.SettingsView>();
                _ = SettingsVm.LoadSectionAsync(SettingsVm.SelectedSectionKey);
                break;
            case AppPage.Remote:
                CurrentView = GetView<Views.RemoteView>();
                Remote.Refresh();
                break;
            case AppPage.VideoPlayer:
                CurrentView = VideoPlayerView ?? GetView<Views.DetailsView>();
                SetPlayerImmersive(true);
                break;
            case AppPage.AudioPlayer:
                CurrentView = AudioPlayerView ?? GetView<Views.PlayersView>();
                break;
        }
        if (page != AppPage.VideoPlayer) SetPlayerImmersive(false);
        PageTitle = page switch
        {
            AppPage.Setup => "Connect to server",
            AppPage.Dashboard => "Home",
            AppPage.Libraries => "Libraries",
            AppPage.Details => "Details",
            AppPage.Search => "Search",
            AppPage.Server => "Server information",
            AppPage.Players => "Player settings",
            AppPage.Settings => "Settings",
            AppPage.Remote => "Emby Remote",
            AppPage.VideoPlayer => "Video player",
            AppPage.AudioPlayer => "Music player",
            _ => "Diagnostics"
        };

        _currentPage = page;
        foreach (var name in new[]
                 {
                     nameof(IsHomeActive), nameof(IsLibrariesActive), nameof(IsSearchActive),
                     nameof(IsSettingsActive), nameof(IsConnectionActive), nameof(IsPlayersActive),
                     nameof(IsDiagnosticsActive), nameof(IsServerActive), nameof(IsRemoteActive)
                 })
            OnPropertyChanged(name);

        if (_settings.Current.Display.AnimationsEnabled &&
            CurrentView is System.Windows.UIElement element)
        {
            element.Opacity = 0;
            element.BeginAnimation(System.Windows.UIElement.OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        }
    }

    private T GetView<T>() where T : class
    {
        // Views are created once in App.xaml.cs and registered via the service locator
        // below; this keeps navigation instant and preserves scroll state.
        return App.Views.OfType<T>().First();
    }

    public void ShowDetails(BaseItemDto item)
    {
        Details.Load(item);
        Navigate(AppPage.Details);
    }

    public async Task OnConnectedAsync()
    {
        IsConnected = _connection.IsConnected;
        StatusText = "Connected";
        await Dashboard.LoadAsync();
        var landing = _settings.Current.General.DefaultLandingPage;
        Navigate(landing switch
        {
            "Libraries" => AppPage.Libraries,
            "Search" => AppPage.Search,
            "Settings" => AppPage.Settings,
            _ => AppPage.Dashboard
        });
    }

    private async Task DisconnectAsync()
    {
        await _connection.DisconnectAsync(revokeToken: false, clearSecrets: false);
        IsConnected = false;
        StatusText = "Disconnected";
        Navigate(AppPage.Setup);
        Setup.Reload();
    }
}

/// <summary>Card shown in the saved-connections dashboard.</summary>
public sealed class ProfileCardViewModel : ObservableObject
{
    public ProfileCardViewModel(ServerProfile profile) => Profile = profile;

    public ServerProfile Profile { get; }
    public string Name => Profile.Name;
    public string ServerName => string.IsNullOrWhiteSpace(Profile.ServerName) ? "Unverified server" : Profile.ServerName!;
    public string Address => string.IsNullOrWhiteSpace(Profile.Url) ? "No address" : CopyPayload.Address(Profile.Url);
    public string Account => !string.IsNullOrWhiteSpace(Profile.UserDisplayName)
        ? Profile.UserDisplayName!
        : !string.IsNullOrWhiteSpace(Profile.Username) ? Profile.Username! : "No account";
    public string Version => string.IsNullOrWhiteSpace(Profile.ServerVersion) ? string.Empty : "Emby " + Profile.ServerVersion;
    public string LibrariesText => Profile.LibraryCount is { } count ? $"{count} libraries" : string.Empty;
    public string LastConnectedText => Profile.LastConnected is { } date
        ? "Last connected " + date.ToString("yyyy-MM-dd HH:mm")
        : "Never connected";
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString().ToUpperInvariant();
    public bool IsDefault => Profile.IsDefault;

    public string StatusText => Profile.LastStatus switch
    {
        ConnectionStatus.Connected => "Connected",
        ConnectionStatus.Connecting => "Connecting…",
        ConnectionStatus.AuthenticationRequired => "Authentication required",
        ConnectionStatus.InvalidCredentials => "Invalid credentials",
        ConnectionStatus.ServerUnreachable => "Server unreachable",
        ConnectionStatus.ConnectionError => "Connection error",
        ConnectionStatus.NotEmbyServer => "Not an Emby server",
        ConnectionStatus.TlsError => "HTTPS/TLS error",
        ConnectionStatus.NotAuthorized => "Not authorized",
        ConnectionStatus.Disconnected => "Disconnected",
        _ => "Not connected"
    };

    public string StatusKind => Profile.LastStatus switch
    {
        ConnectionStatus.Connected => "ok",
        ConnectionStatus.Connecting => "accent",
        ConnectionStatus.AuthenticationRequired or ConnectionStatus.InvalidCredentials or
            ConnectionStatus.NotAuthorized => "warn",
        ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError or
            ConnectionStatus.NotEmbyServer or ConnectionStatus.TlsError => "error",
        _ => "muted"
    };
}

/// <summary>One line of the verification checklist (server, credential, identity, libraries).</summary>
public sealed class VerificationEntryViewModel
{
    public VerificationEntryViewModel(string label, string status, string message)
    {
        Label = label;
        Status = status;
        Message = message;
    }

    public string Label { get; }
    /// <summary>"ok", "warn", "error" or "muted".</summary>
    public string Status { get; }
    public string Message { get; }
    public string Icon => Status switch { "ok" => "✓", "warn" => "!", "error" => "✕", _ => "•" };
}

public enum SignInMode
{
    EmbyConnect,
    ManualServer
}

/// <summary>Row in the Emby Connect linked-server picker.</summary>
public sealed class ConnectServerItem
{
    public ConnectServerItem(EmbyConnectServer server) => Server = server;

    public EmbyConnectServer Server { get; }
    public string Name => string.IsNullOrWhiteSpace(Server.Name) ? "Emby server" : Server.Name;

    public string AddressText
    {
        get
        {
            var addresses = new[] { Server.ConnectedAddress, Server.LocalAddress, Server.RemoteAddress }
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return addresses.Count == 0 ? "No address reported" : string.Join("  ·  ", addresses);
        }
    }

    public string StatusText => Server.IsProbing
        ? "Checking reachability…"
        : Server.IsReachable
            ? "Reachable" + (string.IsNullOrWhiteSpace(Server.ServerVersion) ? string.Empty : " · Emby " + Server.ServerVersion)
            : string.IsNullOrWhiteSpace(Server.ProbeError) ? "Not checked yet" : Server.ProbeError!;

    public string StatusKind => Server.IsReachable ? "ok" : Server.IsProbing ? "accent" : "warn";
    public string ActionText => Server.IsReachable ? "Connect" : "Try connect";
}

/// <summary>Row in the LAN discovery results list.</summary>
public sealed class DiscoveredServerItem
{
    public DiscoveredServerItem(DiscoveredServer server) => Server = server;

    public DiscoveredServer Server { get; }
    public string Name => string.IsNullOrWhiteSpace(Server.Name) ? "Emby server" : Server.Name;
    public string Address => Server.DisplayAddress;
    public string Detail => string.IsNullOrWhiteSpace(Server.Id) ? "Local network" : "Server ID " + Server.Id;
}

public sealed class SetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private string _resultText = string.Empty;
    private string _resultKind = string.Empty;
    private string _liveStatusText = "Not connected";
    private CancellationTokenSource? _operationCts;

    // manual editor fields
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
    private bool _isConnectSignedIn;
    private string _connectAccountText = string.Empty;
    private string _connectStatusText = string.Empty;
    private string _connectError = string.Empty;
    private EmbyConnectSession? _connectSession;
    private bool _connectRestoreAttempted;

    // LAN discovery
    private string _discoveryStatusText = string.Empty;

    public SetupViewModel(MainViewModel main)
    {
        _main = main;
        _rememberConnect = main.Settings.Current.RememberCredentials;

        NewConnectionCommand = new RelayCommand(_ => NewConnection());
        SaveProfileCommand = new RelayCommand(_ => SaveProfile());
        DuplicateProfileCommand = new RelayCommand(_ => DuplicateProfile());
        RenameProfileCommand = new RelayCommand(_ => RenameProfile());
        SetDefaultProfileCommand = new RelayCommand(_ => SetDefaultProfile());
        RequestDeleteCommand = new RelayCommand(_ => IsDeleteConfirmVisible = true);
        CancelDeleteCommand = new RelayCommand(_ => IsDeleteConfirmVisible = false);
        ConfirmDeleteCommand = new RelayCommand(_ => DeleteProfile());
        VerifyCommand = new RelayCommand(async _ => await VerifyAsync());
        ConnectCommand = new RelayCommand(async _ => await ConnectAsync());
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());
        RefreshAccountCommand = new RelayCommand(async _ => await RefreshAccountAsync());
        ToggleApiKeyVisibilityCommand = new RelayCommand(_ => ShowApiKey = !ShowApiKey);
        TogglePasswordVisibilityCommand = new RelayCommand(_ => ShowPassword = !ShowPassword);
        ToggleTokenVisibilityCommand = new RelayCommand(_ => ShowAccessToken = !ShowAccessToken);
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
        CancelCommand = new RelayCommand(_ => _operationCts?.Cancel());

        _main.Connection.StateChanged += (_, _) => OnPropertyChanged(nameof(IsConnected));
        _main.Connection.StatusChanged += (_, text) => LiveStatusText = text;
        LiveStatusText = _main.Connection.IsConnected ? "Connected" : "Not connected";

        RefreshProfiles();
        var active = _main.Settings.ActiveProfile
                     ?? _main.Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                     ?? _main.Settings.Current.Profiles.FirstOrDefault();
        if (active is not null)
        {
            SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == active.Id);
        }
        else
        {
            NewConnection();
            // No saved connection: start on the Emby Connect sign-in panel.
            _signInMode = SignInMode.EmbyConnect;
            OnPropertyChanged(nameof(SignInMode));
            OnPropertyChanged(nameof(IsEmbyConnectMode));
            OnPropertyChanged(nameof(IsManualMode));
            _ = RestoreConnectAccountIfNeededAsync();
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

    // ----------------------------------------------------------------- editor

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
            // Swap between the Emby default ports when the field still holds one.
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
    /// Resolved server URL shown in the editor. The host field accepts a bare
    /// hostname/IP, host:port, or a complete URL; explicit scheme/port wins over
    /// the separate fields (see <see cref="ServerAddress.TryBuildUrl"/>).
    /// </summary>
    public string EffectiveUrl
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host)) return string.Empty;
            if (ServerAddress.TryBuildUrl(Host, Port, UseHttps, BasePath, out var url, out _))
                return url;

            // Preview while the user is still typing an incomplete address.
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
        set { if (Set(ref _authMethod, value)) NotifyAuthChanged(); }
    }

    public bool AllowInsecureHttp { get => _allowInsecureHttp; set => Set(ref _allowInsecureHttp, value); }
    public bool ShowApiKey { get => _showApiKey; set => Set(ref _showApiKey, value); }
    public bool ShowPassword { get => _showPassword; set => Set(ref _showPassword, value); }
    public bool ShowAccessToken { get => _showAccessToken; set => Set(ref _showAccessToken, value); }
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
            if (value == SignInMode.EmbyConnect)
                _ = RestoreConnectAccountIfNeededAsync();
        }
    }

    public bool IsEmbyConnectMode => _signInMode == SignInMode.EmbyConnect;
    public bool IsManualMode => _signInMode == SignInMode.ManualServer;

    public string ConnectUsername { get => _connectUsername; set => Set(ref _connectUsername, value); }
    public string ConnectPassword { get => _connectPassword; set => Set(ref _connectPassword, value); }
    public bool RememberConnect { get => _rememberConnect; set => Set(ref _rememberConnect, value); }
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

    public string DiscoveryStatusText => _discoveryStatusText;
    public bool HasDiscoveredServers => DiscoveredServers.Count > 0;
    public bool IsDiscoveryEmpty => DiscoveredServers.Count == 0 && !IsBusy;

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
            if (Set(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                OnPropertyChanged(nameof(IsConnectServersEmpty));
                OnPropertyChanged(nameof(IsDiscoveryEmpty));
            }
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
    public RelayCommand SelectEmbyConnectModeCommand { get; }
    public RelayCommand SelectManualModeCommand { get; }
    public RelayCommand ConnectSignInCommand { get; }
    public RelayCommand ConnectSignOutCommand { get; }
    public RelayCommand RefreshConnectServersCommand { get; }
    public RelayCommand ConnectToServerCommand { get; }
    public RelayCommand DiscoverServersCommand { get; }
    public RelayCommand UseDiscoveredServerCommand { get; }
    public RelayCommand CancelCommand { get; }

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

        // Keep the editor untouched: reassign the list item without reloading
        // fields or clearing the last result message.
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

        // Every secret field is cleared first so one connection's credential
        // can never leak into another's editor.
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
        if (profile.LastStatus != ConnectionStatus.Unknown)
            AddVerification("Last status", profile.LastStatus switch
            {
                ConnectionStatus.Connected => "ok",
                ConnectionStatus.AuthenticationRequired => "warn",
                ConnectionStatus.InvalidCredentials or ConnectionStatus.ServerUnreachable or
                    ConnectionStatus.ConnectionError or ConnectionStatus.NotEmbyServer or
                    ConnectionStatus.TlsError or ConnectionStatus.NotAuthorized => "error",
                _ => "muted"
            }, profile.LastStatusMessage ?? profile.LastStatus.ToString());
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

    // ----------------------------------------------------------------- actions

    private void SaveProfile()
    {
        if (!ValidateUrl(out _))
        {
            // Saving should never persist a malformed address.
            return;
        }
        var profile = ApplyEditor(SelectedProfile?.Profile ?? new ServerProfile());
        _main.Settings.AddOrUpdateProfile(profile);
        RefreshProfiles(profile.Id);
        Report("Connection saved.", "ok");
    }

    private void RenameProfile()
    {
        if (SelectedProfile is null) { SaveProfile(); return; }
        if (string.IsNullOrWhiteSpace(ConnectionName)) return;
        _main.Settings.RenameProfile(SelectedProfile.Profile.Id, ConnectionName);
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
        _main.Settings.SetDefaultProfile(id);
        RefreshProfiles(id);
        Report("Default connection updated.", "ok");
    }

    private void DeleteProfile()
    {
        var profile = SelectedProfile?.Profile;
        if (profile is null) return;

        if (_main.Connection.Profile?.Id == profile.Id)
            _ = _main.Connection.DisconnectAsync(revokeToken: false, clearSecrets: false);

        _main.Settings.RemoveProfile(profile.Id);
        IsDeleteConfirmVisible = false;

        RefreshProfiles();
        if (Profiles.Count > 0) SelectedProfile = Profiles[0];
        else NewConnection();
        Report($"Connection '{profile.Name}' deleted.", "ok");
    }

    private async Task VerifyAsync()
    {
        if (!TryBeginOperation("Verifying connection…", out var cts)) return;
        var ct = cts.Token;
        Verification.Clear();
        try
        {
            if (!ValidateUrl(out var normalized)) return;

            var profile = ApplyEditor(SelectedProfile?.Profile ?? new ServerProfile());
            _main.Settings.AddOrUpdateProfile(profile);
            RefreshProfiles(profile.Id);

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

            var result = await _main.Connection.VerifyAsync(profile, secret, AuthMethod, ct);
            AddVerification("Authentication", result.Success ? "ok" : "error", result.Message);
            if (result.ServerInfo is not null)
                AddVerification("Server identity", "ok",
                    $"{result.ServerInfo.ServerName} · Emby {result.ServerInfo.Version} · ID {result.ServerInfo.Id}");
            if (result.Success)
            {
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

            var profile = ApplyEditor(SelectedProfile?.Profile ?? new ServerProfile());
            // Persist before authenticating: a failed login must never lose the profile.
            _main.Settings.AddOrUpdateProfile(profile);
            RefreshProfiles(profile.Id);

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
            await _main.OnConnectedAsync();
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

    private async Task ProbeAndRefreshServersAsync(IReadOnlyList<EmbyConnectServer> servers,
        CancellationToken ct)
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

            ConnectStatusText = "Connected to " + (_main.Connection.ServerInfo?.ServerName ?? item.Name) + ".";
            var who = result.User?.Name ?? _main.Connection.Profile?.Username;
            Report(string.IsNullOrWhiteSpace(who)
                    ? $"Connected to {_main.Connection.ServerInfo?.ServerName ?? item.Name}."
                    : $"Connected to {_main.Connection.ServerInfo?.ServerName ?? item.Name} as {who}.",
                "ok");
            _main.Logger.Info("Setup", $"Connected Emby Connect server '{item.Name}'.");
            await _main.OnConnectedAsync();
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
                : $"Found {discovered.Count} server(s). Select one to fill in the address, then sign in.";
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
        _signInMode = SignInMode.ManualServer;
        OnPropertyChanged(nameof(SignInMode));
        OnPropertyChanged(nameof(IsEmbyConnectMode));
        OnPropertyChanged(nameof(IsManualMode));
        Report($"Using {item.Name} at {item.Address}. Checking the server…", "muted");
        await VerifyAsync();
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
            if (bytes[0] == 10) return true;                          // 10.0.0.0/8
            if (bytes[0] == 192 && bytes[1] == 168) return true;      // 192.168.0.0/16
            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true; // 172.16.0.0/12
            if (bytes[0] == 169 && bytes[1] == 254) return true;      // link-local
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
