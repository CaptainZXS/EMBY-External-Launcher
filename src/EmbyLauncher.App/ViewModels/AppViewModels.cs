using System.Collections.ObjectModel;
using System.ComponentModel;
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
    VideoPlayer, AudioPlayer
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
        private set => Set(ref _isMiniPlayerVisible, value);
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
    public async Task PlayVideoAsync(BaseItemDto item, bool transcode = false)
    {
        if (_settings.Current.Playback.UseInternalVideoPlayer && VideoPlayerVm is not null)
        {
            await VideoPlayerVm.OpenAsync(item, transcode);
            Navigate(AppPage.VideoPlayer);
        }
        else if (_connection.Playback is not null)
        {
            var ok = await _connection.Playback.StartWithOptionsAsync(item, null, null, null, null, transcode);
            if (!ok) ShowToast("The external player could not be started.");
        }
        else ShowToast("Connect to a server before playing media.");
    }

    /// <summary>Route an item to the correct internal player based on its media type.</summary>
    public Task PlayItemAsync(BaseItemDto item, bool transcode = false) =>
        string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase)
            ? PlayAudioQueueAsync(new[] { item })
            : PlayVideoAsync(item, transcode);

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
    public ICommand DisconnectCommand { get; }

    public MainViewModel(AppLogger logger, SettingsManager settings, ConnectionManager connection,
        Views.SetupView setupView, Views.DashboardView dashboardView, Views.LibraryView libraryView,
        Views.DetailsView detailsView, Views.ServerView serverView, Views.PlayersView playersView,
        Views.DiagnosticsView diagnosticsView, Views.SettingsView settingsView, Views.SearchView searchView)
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

        setupView.DataContext = Setup;
        dashboardView.DataContext = Dashboard;
        libraryView.DataContext = Library;
        detailsView.DataContext = Details;
        searchView.DataContext = Search;
        serverView.DataContext = Server;
        playersView.DataContext = Players;
        diagnosticsView.DataContext = Diagnostics;
        settingsView.DataContext = SettingsVm;

        NavigateSetupCommand = new RelayCommand(_ => Navigate(AppPage.Setup));
        NavigateDashboardCommand = new RelayCommand(_ => Navigate(AppPage.Dashboard), _ => IsConnected);
        NavigateLibrariesCommand = new RelayCommand(_ => Navigate(AppPage.Libraries), _ => IsConnected);
        NavigateServerCommand = new RelayCommand(_ => Navigate(AppPage.Server), _ => IsConnected);
        NavigatePlayersCommand = new RelayCommand(_ => Navigate(AppPage.Players));
        NavigateDiagnosticsCommand = new RelayCommand(_ => Navigate(AppPage.Diagnostics));
        NavigateSettingsCommand = new RelayCommand(_ => Navigate(AppPage.Settings));
        NavigateSearchCommand = new RelayCommand(_ => Navigate(AppPage.Search), _ => IsConnected);
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());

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
            case AppPage.VideoPlayer:
                CurrentView = VideoPlayerView ?? GetView<Views.DetailsView>();
                break;
            case AppPage.AudioPlayer:
                CurrentView = AudioPlayerView ?? GetView<Views.PlayersView>();
                break;
        }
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
            AppPage.VideoPlayer => "Video player",
            AppPage.AudioPlayer => "Music player",
            _ => "Diagnostics"
        };

        _currentPage = page;
        foreach (var name in new[]
                 {
                     nameof(IsHomeActive), nameof(IsLibrariesActive), nameof(IsSearchActive),
                     nameof(IsSettingsActive), nameof(IsConnectionActive), nameof(IsPlayersActive),
                     nameof(IsDiagnosticsActive), nameof(IsServerActive)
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
        ConnectionStatus.Connecting => "Connectingâ€¦",
        ConnectionStatus.AuthenticationRequired => "Authentication required",
        ConnectionStatus.InvalidCredentials => "Invalid credentials",
        ConnectionStatus.ServerUnreachable => "Server unreachable",
        ConnectionStatus.ConnectionError => "Connection error",
        ConnectionStatus.Disconnected => "Disconnected",
        _ => "Not connected"
    };

    public string StatusKind => Profile.LastStatus switch
    {
        ConnectionStatus.Connected => "ok",
        ConnectionStatus.Connecting => "accent",
        ConnectionStatus.AuthenticationRequired or ConnectionStatus.InvalidCredentials => "warn",
        ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError => "error",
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
    public string Icon => Status switch { "ok" => "âœ“", "warn" => "!", "error" => "âœ•", _ => "â€¢" };
}

public sealed class SetupViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private string _resultText = string.Empty;
    private string _resultKind = string.Empty;

    // editor fields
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

    public SetupViewModel(MainViewModel main)
    {
        _main = main;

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

        _main.Connection.StateChanged += (_, _) => OnPropertyChanged(nameof(IsConnected));

        RefreshProfiles();
        var active = _main.Settings.ActiveProfile
                     ?? _main.Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                     ?? _main.Settings.Current.Profiles.FirstOrDefault();
        if (active is not null)
            SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == active.Id);
        else
            NewConnection();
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

    public string EffectiveUrl
    {
        get
        {
            var host = Host.Trim();
            if (string.IsNullOrWhiteSpace(host)) return string.Empty;
            if (host.Contains("://", StringComparison.Ordinal)) return EmbyApiClient.NormalizeUrl(host);
            var scheme = UseHttps ? "https" : "http";
            var port = Port.Trim();
            var path = BasePath.Trim().Trim('/');
            var suffix = path.Length > 0 ? "/" + path : string.Empty;
            return $"{scheme}://{host}{(string.IsNullOrWhiteSpace(port) ? string.Empty : ":" + port)}{suffix}";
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

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value)) OnPropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !IsBusy;
    public string BusyText { get => _busyText; private set => Set(ref _busyText, value); }
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public string ResultKind { get => _resultKind; private set => Set(ref _resultKind, value); }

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

    // ---------------------------------------------------------------- helpers

    private void Report(string message, string kind)
    {
        ResultText = message;
        ResultKind = kind;
    }

    private void AddVerification(string label, string status, string message) =>
        Verification.Add(new VerificationEntryViewModel(label, status, message));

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
            ConnectionStatus.InvalidCredentials or ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError => "error",
            ConnectionStatus.AuthenticationRequired => "warn",
            _ => string.Empty
        };

        Verification.Clear();
        if (!string.IsNullOrWhiteSpace(profile.ServerName))
            AddVerification("Server identity", "ok",
                $"{profile.ServerName} Â· {(string.IsNullOrWhiteSpace(profile.ServerVersion) ? "Emby" : "Emby " + profile.ServerVersion)}");
        if (!string.IsNullOrWhiteSpace(profile.ServerId))
            AddVerification("Server ID", "ok", profile.ServerId!);
        if (!string.IsNullOrWhiteSpace(profile.UserDisplayName) || !string.IsNullOrWhiteSpace(profile.Username))
            AddVerification("Account", "ok", profile.UserDisplayName ?? profile.Username!);
        if (profile.LastStatus != ConnectionStatus.Unknown)
            AddVerification("Last status", profile.LastStatus switch
            {
                ConnectionStatus.Connected => "ok",
                ConnectionStatus.AuthenticationRequired => "warn",
                ConnectionStatus.InvalidCredentials or ConnectionStatus.ServerUnreachable or ConnectionStatus.ConnectionError => "error",
                _ => "muted"
            }, profile.LastStatusMessage ?? profile.LastStatus.ToString());
    }

    private void ParseUrl(string url)
    {
        var normalized = EmbyApiClient.NormalizeUrl(url);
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
            _port = "8096";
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
        if (!EmbyApiClient.TryValidateUrl(EffectiveUrl, out normalized, out var error))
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
        if (uri.Scheme == Uri.UriSchemeHttp && !AllowInsecureHttp && !IsLocal(uri.Host))
        {
            Report("Insecure HTTP to a remote server requires explicit approval. Tick the checkbox to continue.", "error");
            AddVerification("Transport", "warn", "Remote HTTP requires explicit approval.");
            return false;
        }
        return true;
    }

    // ----------------------------------------------------------------- actions

    private void SaveProfile()
    {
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
        if (IsBusy) return;
        IsBusy = true;
        BusyText = "Verifying connectionâ€¦";
        Verification.Clear();
        try
        {
            if (!ValidateUrl(out var normalized)) return;

            var profile = ApplyEditor(SelectedProfile?.Profile ?? new ServerProfile());
            _main.Settings.AddOrUpdateProfile(profile);
            RefreshProfiles(profile.Id);

            var probe = await _main.Connection.TestAsync(normalized);
            if (probe.Success)
                AddVerification("Server reachable", "ok",
                    $"{probe.Info?.ServerName} Â· Emby {probe.Info?.Version} Â· {probe.DurationMs} ms");
            else
            {
                AddVerification("Server reachable", "error", probe.Error ?? "The server did not answer.");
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

            var result = await _main.Connection.VerifyAsync(profile, secret, AuthMethod);
            AddVerification("Authentication", result.Success ? "ok" : "error", result.Message);
            if (result.ServerInfo is not null)
                AddVerification("Server identity", "ok",
                    $"{result.ServerInfo.ServerName} Â· Emby {result.ServerInfo.Version} Â· ID {result.ServerInfo.Id}");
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
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
            RefreshProfiles(SelectedProfile?.Profile.Id);
        }
    }

    private async Task ConnectAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = "Connectingâ€¦";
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

            var result = await _main.Connection.ConnectAsync(profile, secret);
            if (!result.Success)
            {
                Report(result.Error ?? "Authentication failed.", "error");
                return;
            }

            await _main.Connection.RefreshServerInformationAsync();
            RefreshProfiles(profile.Id);
            SelectedProfile = Profiles.FirstOrDefault(c => c.Profile.Id == profile.Id) ?? SelectedProfile;

            var who = result.User?.Name ?? profile.Username;
            Report(string.IsNullOrWhiteSpace(who)
                    ? "Connected (server-level credential)."
                    : $"Authenticated as {who}.",
                "ok");
            _main.Logger.Info("Setup", $"Connected profile '{profile.Name}'.");
            await _main.OnConnectedAsync();
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private async Task DisconnectAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = "Disconnectingâ€¦";
        try
        {
            await _main.Connection.DisconnectAsync(revokeToken: false, clearSecrets: false);
            RefreshProfiles(SelectedProfile?.Profile.Id);
            Report("Disconnected. The saved connection is kept.", "ok");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private async Task RefreshAccountAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        BusyText = "Refreshing account informationâ€¦";
        try
        {
            var info = await _main.Connection.RefreshServerInformationAsync();
            if (info is null)
            {
                Report("Connect to a server first.", "warn");
                return;
            }
            RefreshProfiles(SelectedProfile?.Profile.Id);
            Verification.Clear();
            AddVerification("Server identity", "ok", $"{info.ServerName} Â· Emby {info.Version} Â· ID {info.Id}");
            var user = _main.Connection.User;
            AddVerification("Account", user is null ? "warn" : "ok", user?.Name ?? "Server-level credential");
            var libraries = _main.Connection.Profile?.LibraryCount;
            AddVerification("Libraries", libraries is null ? "muted" : "ok",
                libraries is null ? "Not reported" : $"{libraries} accessible libraries");
            Report("Server and account information refreshed.", "ok");
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("127.0.0.1", StringComparison.Ordinal) ||
        host.Equals("::1", StringComparison.Ordinal);

    private static string DeriveName(string url)
    {
        if (Uri.TryCreate(EmbyApiClient.NormalizeUrl(url), UriKind.Absolute, out var uri))
            return uri.Host + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port);
        return "Emby server";
    }
}
