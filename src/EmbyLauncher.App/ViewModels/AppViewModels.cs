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
    VideoPlayer, AudioPlayer, Remote, ServerSetup, ServerDashboard
}

/// <summary>Library page state captured before leaving the Libraries page.</summary>
public sealed class LibraryNavState
{
    public IReadOnlyList<BaseItemDto> Path { get; init; } = Array.Empty<BaseItemDto>();
    public int PageIndex { get; init; }
    public double ScrollOffset { get; init; }
}

/// <summary>
/// One entry in the application navigation history. Playback entries keep the
/// location the user came from so leaving the player returns to the same page,
/// library folder and scroll position.
/// </summary>
public sealed class NavigationEntry
{
    public AppPage Page { get; init; }
    public string Title { get; init; } = string.Empty;
    public LibraryNavState? LibraryState { get; init; }
    public double HomeScrollOffset { get; init; }
}

public sealed class NavigationHistory
{
    private readonly List<NavigationEntry> _entries = new();
    private int _index = -1;

    public bool CanGoBack => _index > 0;
    public int Count => _entries.Count;
    public NavigationEntry? Current => _index >= 0 && _index < _entries.Count ? _entries[_index] : null;
    public int Index => _index;
    public IReadOnlyList<NavigationEntry> Entries => _entries;

    /// <summary>Records a new location, discarding any forward history from an earlier Back.</summary>
    public void Push(NavigationEntry entry)
    {
        if (_index >= 0 && _index < _entries.Count - 1)
            _entries.RemoveRange(_index + 1, _entries.Count - (_index + 1));
        _entries.Add(entry);
        _index = _entries.Count - 1;
    }

    /// <summary>Updates the current entry in place (for state captured while on a page).</summary>
    public void ReplaceCurrent(NavigationEntry entry)
    {
        if (_index >= 0 && _index < _entries.Count) _entries[_index] = entry;
    }

    public NavigationEntry? Pop()
    {
        if (_index <= 0) return null;
        _index--;
        return _entries[_index];
    }

    public void Clear()
    {
        _entries.Clear();
        _index = -1;
    }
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
    private readonly NavigationHistory _history = new();
    private bool _restoringHistory;

    /// <summary>True when at least one previous location exists in the navigation history.</summary>
    public bool CanGoBack => _history.CanGoBack;

    /// <summary>True when the in-app Back action can move somewhere (page history or a parent folder).</summary>
    public bool CanNavigateBack => _currentPage == AppPage.Libraries
        ? Library.CanGoBack || _history.CanGoBack
        : _history.CanGoBack;

    /// <summary>Delegates Back to the Library page when it has internal history, else pops global history.</summary>
    public void NotifyNavigationState()
    {
        Dashboard.NotifyNavigationChanged();
        Library.NotifyNavigationChanged();
    }

    /// <summary>True when the current page is the Home dashboard.</summary>
    public bool IsHomePage => _currentPage == AppPage.Dashboard;

    /// <summary>In-app Back: delegates to the Library page when it has internal history, otherwise pops the global history.</summary>
    public RelayCommand BackCommand { get; private set; } = null!;

    /// <summary>Title of the previous history entry, for Back tooltips/labels.</summary>
    public string BackTargetTitle => _history.Entries.Count > 1 && _history.Index > 0
        ? _history.Entries[_history.Index - 1].Title
        : string.Empty;

    public string CurrentServerBanner => _connection.ServerInfo?.ServerName
        ?? _connection.Profile?.ServerName
        ?? _connection.Profile?.Name
        ?? "No server";

    public AppLogger Logger => _logger;
    public SettingsManager Settings => _settings;
    public ConnectionManager Connection => _connection;

    public bool HasLocalServer => App.Server?.Config.Initialized == true;
    public bool IsLocalServerActive => Connection.Profile?.IsLocalServer == true && Connection.IsConnected;
    public bool HasEmbyServerProfile => Settings.Current.Profiles.Any(p => !p.IsLocalServer);
    public bool IsServerDashboardActive => _currentPage == AppPage.ServerDashboard;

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
    public StorageSettingsViewModel Storage { get; }
    public ServerSetupViewModel ServerSetup { get; }
    public ServerDashboardViewModel ServerDashboard { get; }

    // Views that are hosted inside the Settings center as sub-pages.
    public object? RemotePage { get; private set; }
    public object? PlayersPage { get; private set; }
    public object? ServerPage { get; private set; }
    public object? DiagnosticsPage { get; private set; }
    public object? StoragePage { get; private set; }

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

    /// <summary>
    /// Persistent video navigation bar shown on other pages while a video is
    /// playing. It binds to the same VideoPlayerViewModel and folder queue as
    /// the full player, so Previous/Next stay available after leaving the
    /// player page.
    /// </summary>
    public bool ShowVideoMiniPlayer =>
        IsChromeVisible && _currentPage != AppPage.VideoPlayer &&
        VideoPlayerVm is { HasMedia: true, HasError: false } video &&
        (video.IsPlaying || video.IsPaused);

    private bool _isPlayerImmersive;

    /// <summary>
    /// When true the sidebar and page header are hidden for an edge-to-edge
    /// player. The dedicated first-launch / connection wizard also owns the
    /// full window so no technical chrome distracts from onboarding.
    /// </summary>
    public bool IsChromeVisible => !_isPlayerImmersive && _currentPage != AppPage.Setup;

    public void SetPlayerImmersive(bool immersive)
    {
        if (_isPlayerImmersive == immersive) return;
        _isPlayerImmersive = immersive;
        OnPropertyChanged(nameof(IsChromeVisible));
        OnPropertyChanged(nameof(ShowMiniPlayer));
        OnPropertyChanged(nameof(ShowVideoMiniPlayer));
    }

    public string SidebarToggleLabel => IsSidebarCollapsed ? "Expand" : "Collapse";

    /// <summary>Persisted expand/collapse state of the minimal sidebar.</summary>
    public bool IsSidebarCollapsed
    {
        get => _settings.Current.General.SidebarCollapsed;
        set
        {
            if (_settings.Current.General.SidebarCollapsed == value) return;
            var previous = _settings.Current.General.SidebarCollapsed;
            _settings.Current.General.SidebarCollapsed = value;
            var save = _settings.Save();
            if (!save.Success)
            {
                _settings.Current.General.SidebarCollapsed = previous;
                ShowToast("Could not save sidebar preference: " + (save.Error ?? "storage error"));
                _logger.Warning("Settings", "Could not save sidebar preference: " + save.Error);
                return;
            }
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
        videoVm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(VideoPlayerViewModel.HasMedia)
                or nameof(VideoPlayerViewModel.IsPlaying) or nameof(VideoPlayerViewModel.IsPaused)
                or nameof(VideoPlayerViewModel.HasError) or nameof(VideoPlayerViewModel.ShowLoading))
                OnPropertyChanged(nameof(ShowVideoMiniPlayer));
        };
    }

    /// <summary>Play a video in the internal player, or with the configured external player.</summary>
    public async Task PlayVideoAsync(BaseItemDto item, bool transcode = false,
        IReadOnlyList<BaseItemDto>? queue = null, BaseItemDto? contextFolder = null)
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
            // video output before the stream opens, then start playback. The
            // current location is preserved as the return target for Back/Esc.
            Navigate(AppPage.VideoPlayer, recordHistory: true);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            await VideoPlayerVm.OpenAsync(item, transcode, queue, contextFolder);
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
        IReadOnlyList<BaseItemDto>? queue = null, BaseItemDto? contextFolder = null) =>
        string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase)
            ? PlayAudioQueueAsync(new[] { item })
            : PlayVideoAsync(item, transcode, queue, contextFolder);

    /// <summary>Clearly identifiable local Demo Mode state (development testing only).</summary>
    public bool IsDemoMode => _connection.IsDemoMode;
    public bool ShowDemoBadge => IsDemoMode;

    /// <summary>Open a Home section heading/library tile on the Library page.</summary>
    public async Task OpenLibraryAsync(BaseItemDto library)
    {
        if (IsConnected) Navigate(AppPage.Libraries, loadLibraries: false);
        else ShowToast("Connect to a server before browsing libraries.");
        await Library.OpenLibrary(library);
    }

    /// <summary>Open a collection/container (Series, Season, BoxSet, folder) on the Library page.</summary>
    public async Task OpenLibraryContainerAsync(BaseItemDto item)
    {
        if (IsConnected) Navigate(AppPage.Libraries, loadLibraries: false);
        else ShowToast("Connect to a server before browsing libraries.");
        await Library.OpenContainerAsync(item);
    }

    /// <summary>Open the Libraries overview (one artwork tile per Emby library).</summary>
    public void ShowLibraryRoot()
    {
        if (IsConnected) Navigate(AppPage.Libraries, loadLibraries: false, libraryRoot: true);
        _ = Library.ShowRootAsync();
    }

    /// <summary>Start a music queue in the dedicated audio player.</summary>
    public async Task PlayAudioQueueAsync(IReadOnlyList<BaseItemDto> tracks, int startIndex = 0)
    {
        if (AudioPlayerVm is null) return;
        await AudioPlayerVm.OpenQueueAsync(tracks, startIndex);
        if (_settings.Current.Playback.UseInternalAudioPlayer)
            Navigate(AppPage.AudioPlayer);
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
        private set
        {
            if (!Set(ref _statusText, value)) return;
            OnPropertyChanged(nameof(ConnectionBrush));
        }
    }

    // ---- account / server status shown in the quiet sidebar footer ----
    public string AccountName => _connection.User?.Name
        ?? _connection.Profile?.UserDisplayName
        ?? _connection.Profile?.Username
        ?? "Not signed in";

    public string ServerDisplayName => _connection.ServerInfo?.ServerName
        ?? _connection.Profile?.ServerName
        ?? _connection.Profile?.Name
        ?? "No server";

    public string AccountInitial
    {
        get
        {
            var name = _connection.User?.Name ?? _connection.Profile?.UserDisplayName
                ?? _connection.Profile?.Username ?? _connection.Profile?.ServerName ?? string.Empty;
            var trimmed = name.Trim();
            return trimmed.Length == 0 ? "?" : trimmed[..1].ToUpperInvariant();
        }
    }

    public System.Windows.Media.Brush ConnectionBrush
    {
        get
        {
            if (_connection.IsConnected) return ThemeBrush("SuccessBrush", 0x3D, 0xD6, 0x8C);
            if (_connection.State == ConnectionStatus.Connecting) return ThemeBrush("AccentBrush", 0x2A, 0xA8, 0xFF);
            return ThemeBrush("MutedBrush", 0x8B, 0x90, 0x99);
        }
    }

    private static System.Windows.Media.Brush ThemeBrush(string key, byte r, byte g, byte b)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is System.Windows.Media.Brush brush)
            return brush;
        var frozen = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        frozen.Freeze();
        return frozen;
    }

    private void NotifyAccountChanged()
    {
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(ServerDisplayName));
        OnPropertyChanged(nameof(AccountInitial));
        OnPropertyChanged(nameof(ConnectionBrush));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(CanBrowse));
        OnPropertyChanged(nameof(IsDemoMode));
        OnPropertyChanged(nameof(ShowDemoBadge));
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (Set(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(CanBrowse));
                OnPropertyChanged(nameof(ConnectionBrush));
                OnPropertyChanged(nameof(AccountName));
                OnPropertyChanged(nameof(ServerDisplayName));
                OnPropertyChanged(nameof(AccountInitial));
                NavigateDashboardCommand.RaiseCanExecuteChanged();
                NavigateLibrariesCommand.RaiseCanExecuteChanged();
                NavigateSearchCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanBrowse => IsConnected;

    /// <summary>
    /// The Details page is hidden from normal navigation for now; its view and
    /// view model remain in the codebase for future use.
    /// </summary>
    public bool IsDetailsPageEnabled => false;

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
    public RelayCommand NavigateLocalServerCommand { get; }
    public RelayCommand SwitchToLocalServerCommand { get; }
    public RelayCommand SwitchToEmbyServerCommand { get; }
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
    public ICommand OpenAccountSettingsCommand { get; }
    public ICommand OpenVideoPlayerCommand { get; }

    public MainViewModel(AppLogger logger, SettingsManager settings, ConnectionManager connection,
        Views.SetupView setupView, Views.DashboardView dashboardView, Views.LibraryView libraryView,
        Views.DetailsView detailsView, Views.ServerView serverView, Views.PlayersView playersView,
        Views.DiagnosticsView diagnosticsView, Views.SettingsView settingsView, Views.SearchView searchView,
        Views.RemoteView remoteView, Views.ServerSetupView serverSetupView,
        Views.ServerDashboardView serverDashboardView)
    {
        _logger = logger;
        _settings = settings;
        _connection = connection;

        RemotePage = remoteView;
        PlayersPage = playersView;
        ServerPage = serverView;
        DiagnosticsPage = diagnosticsView;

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
        Storage = new StorageSettingsViewModel(this);
        StoragePage = new Views.StorageSettingsView { DataContext = Storage };
        ServerSetup = new ServerSetupViewModel(this);
        ServerDashboard = new ServerDashboardViewModel(this);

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
        serverSetupView.DataContext = ServerSetup;
        serverDashboardView.DataContext = ServerDashboard;
        _connection.StateChanged += (_, _) => NotifyServerModeChanged();

        NavigateSetupCommand = new RelayCommand(_ => Navigate(AppPage.Setup, recordHistory: false));
        NavigateLocalServerCommand = new RelayCommand(_ => OpenServerDashboard());
        SwitchToLocalServerCommand = new RelayCommand(async _ => await SwitchToLocalServerAsync());
        SwitchToEmbyServerCommand = new RelayCommand(async _ => await SwitchToEmbyServerAsync());
        NavigateDashboardCommand = new RelayCommand(_ => Navigate(AppPage.Dashboard), _ => IsConnected);
        NavigateLibrariesCommand = new RelayCommand(_ => Navigate(AppPage.Libraries, libraryRoot: true), _ => IsConnected);
        NavigateServerCommand = new RelayCommand(_ => Navigate(AppPage.Server), _ => IsConnected);
        NavigatePlayersCommand = new RelayCommand(_ => Navigate(AppPage.Players));
        NavigateDiagnosticsCommand = new RelayCommand(_ => Navigate(AppPage.Diagnostics));
        NavigateSettingsCommand = new RelayCommand(_ => Navigate(AppPage.Settings));
        NavigateSearchCommand = new RelayCommand(_ => Navigate(AppPage.Search), _ => IsConnected);
        NavigateRemoteCommand = new RelayCommand(_ => Navigate(AppPage.Remote));
        BackCommand = new RelayCommand(_ => _ = GoBackAsync());
        Library.LocationChanged += OnLibraryLocationChanged;
        DisconnectCommand = new RelayCommand(async _ => await DisconnectAsync());
        OpenAccountSettingsCommand = new RelayCommand(_ => NavigateSettings(SettingsSections.UsersApp));
        ToggleSidebarCommand = new RelayCommand(_ => IsSidebarCollapsed = !IsSidebarCollapsed);
        MinimizeCommand = new RelayCommand(_ =>
        {
            if (System.Windows.Application.Current?.MainWindow is { } window)
                window.WindowState = System.Windows.WindowState.Minimized;
        });
        ExitCommand = new RelayCommand(_ => System.Windows.Application.Current?.MainWindow?.Close());
        OpenVideoPlayerCommand = new RelayCommand(_ =>
        {
            if (VideoPlayerVm?.HasMedia == true)
            {
                VideoPlayerVm.IsFullscreen = true;
                Navigate(AppPage.VideoPlayer, recordHistory: true);
            }
        });

        connection.StatusChanged += (_, text) =>
        {
            StatusText = text;
            IsConnected = connection.IsConnected;
            NotifyAccountChanged();
            if (text.StartsWith("Playback:", StringComparison.Ordinal) &&
                _settings.Current.Notifications.PlaybackNotifications)
                ShowToast(text);
            // Continue Watching and resume positions are server-authoritative:
            // refresh Home after playback ends so the real updated user data is
            // shown, including after external-player exits.
            if (_connection.IsConnected &&
                (text == "Playback: Stopped" || text == "Playback: Completed" || text == "Playback: Failed"))
                RunOnUi(() => _ = Dashboard.RefreshAsync(force: true));
        };
        connection.StateChanged += (_, state) =>
        {
            IsConnected = connection.IsConnected;
            NotifyAccountChanged();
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
                ConnectionStatus.ServerIdentityMismatch => "The server identity does not match the saved connection",
                _ => null
            };
            if (message is not null) ShowToast(message);
        };
        connection.SessionExpired += (_, _) =>
        {
            var profile = connection.Profile ?? _settings.ActiveProfile;
            if (profile is null) return;
            RunOnUi(() =>
            {
                if (_settings.Current.Notifications.ConnectionNotifications)
                    ShowToast("Your Emby session expired. Sign in again to continue.");
                OpenSetupForReauthenticate(profile, "Your session has expired. Sign in again to continue.");
            });
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            IsToastVisible = false;
        };

        Navigate(AppPage.Setup);
    }

    /// <summary>
    /// Central navigation entry point. Records the previous location in the
    /// navigation history before switching pages and triggers page-specific loading.
    /// </summary>
    public void Navigate(AppPage page, bool loadLibraries = true, bool recordHistory = true,
        bool libraryRoot = false, bool restoring = false, bool resetHistory = false)
    {
        if (page == AppPage.Details) page = AppPage.Dashboard;
        if (resetHistory) _history.Clear();

        var previousPage = _currentPage;

        // Record the history transition before the old view is replaced so the
        // Library page can capture its folder, page and scroll state.
        if (!restoring)
        {
            if (resetHistory || _history.Count == 0)
            {
                _history.Push(new NavigationEntry { Page = page, Title = PageTitleFor(page) });
            }
            else if (recordHistory)
            {
                CaptureCurrentState(previousPage);
                if (_history.Current?.Page != page)
                    _history.Push(new NavigationEntry { Page = page, Title = PageTitleFor(page) });
            }
        }

        switch (page)
        {
            case AppPage.Setup: CurrentView = GetView<Views.SetupView>(); break;
            case AppPage.Dashboard:
                CurrentView = GetView<Views.DashboardView>();
                _ = Dashboard.LoadAsync();
                break;
            case AppPage.Libraries:
                CurrentView = GetView<Views.LibraryView>();
                if (loadLibraries)
                {
                    if (libraryRoot) _ = Library.ShowRootAsync();
                    else _ = Library.LoadAsync();
                }
                break;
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
            case AppPage.ServerSetup:
                CurrentView = GetView<Views.ServerSetupView>();
                ServerSetup.Begin();
                break;
            case AppPage.ServerDashboard:
                CurrentView = GetView<Views.ServerDashboardView>();
                ServerDashboard.Refresh();
                break;
            case AppPage.VideoPlayer:
                CurrentView = VideoPlayerView ?? GetView<Views.DashboardView>();
                SetPlayerImmersive(true);
                break;
            case AppPage.AudioPlayer:
                CurrentView = AudioPlayerView ?? GetView<Views.PlayersView>();
                break;
        }
        if (page != AppPage.VideoPlayer) SetPlayerImmersive(false);
        PageTitle = PageTitleFor(page);
        _currentPage = page;
        _logger.Debug("Navigation", $"Navigate {page} (history {_history.Index + 1}/{_history.Count}, canBack={CanNavigateBack})");
        RaiseNavigationState();
        NotifyNavigationState();
        if (!restoring && _settings.Current.Display.AnimationsEnabled &&
            CurrentView is System.Windows.UIElement element)
        {
            element.Opacity = 0;
            // Start the fade once the view is loaded so newly created views
            // never remain stuck at zero opacity.
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                new Action(() => element.BeginAnimation(System.Windows.UIElement.OpacityProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)))),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private double _pendingHomeScrollOffset;
    private bool _restoreHomeScrollPending;

    /// <summary>Called by the Dashboard view while scrolling, so Home keeps its position.</summary>
    public void RememberHomeScroll(double offset)
    {
        _pendingHomeScrollOffset = Math.Max(0, offset);
        if (_history.Current?.Page == AppPage.Dashboard)
            _history.ReplaceCurrent(new NavigationEntry
            {
                Page = AppPage.Dashboard,
                Title = "Home",
                HomeScrollOffset = _pendingHomeScrollOffset
            });
    }

    /// <summary>Returns the Home scroll offset to restore after a Back navigation (or null).</summary>
    public double? ConsumeHomeScrollRestore()
    {
        if (!_restoreHomeScrollPending) return null;
        _restoreHomeScrollPending = false;
        return _pendingHomeScrollOffset;
    }

    private static string PageTitleFor(AppPage page) => page switch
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
        AppPage.ServerSetup => "Create New Server",
        AppPage.ServerDashboard => "Media Server",
        AppPage.VideoPlayer => "Video player",
        AppPage.AudioPlayer => "Music player",
        _ => "Diagnostics"
    };

    private void CaptureCurrentState(AppPage previousPage)
    {
        if (_history.Current is null) return;
        if (previousPage == AppPage.Libraries || _history.Current.Page == AppPage.Libraries)
            UpdateCurrentHistoryEntry(Library.CaptureNavState());
        else if (_history.Current.Page == AppPage.Dashboard)
            UpdateCurrentHistoryEntry(homeOffset: _pendingHomeScrollOffset);
        else
            UpdateCurrentHistoryEntry();
    }

    /// <summary>Keeps the current history entry in sync with Library folders, selected library and scroll.</summary>
    private void UpdateCurrentHistoryEntry(LibraryNavState? libraryState = null, double? homeOffset = null)
    {
        var current = _history.Current;
        if (current is null) return;
        var state = libraryState ??
            (current.Page == AppPage.Libraries ? Library.CaptureNavState() : current.LibraryState);
        _history.ReplaceCurrent(new NavigationEntry
        {
            Page = current.Page,
            Title = current.Title,
            LibraryState = state,
            HomeScrollOffset = current.Page == AppPage.Dashboard
                ? (homeOffset ?? _pendingHomeScrollOffset)
                : current.HomeScrollOffset
        });
    }

    private void OnLibraryLocationChanged(object? sender, LibraryLocationChangedEventArgs e)
    {
        if (_restoringHistory) return;
        if (_history.Current?.Page != AppPage.Libraries) return;
        if (e.PushHistory)
        {
            // Switching libraries or opening a library from the Libraries root
            // creates a new history entry so Back returns to that location.
            _history.Push(new NavigationEntry
            {
                Page = AppPage.Libraries,
                Title = "Libraries",
                LibraryState = e.State
            });
        }
        else
        {
            _history.ReplaceCurrent(new NavigationEntry
            {
                Page = AppPage.Libraries,
                Title = "Libraries",
                LibraryState = e.State
            });
        }
        RaiseNavigationState();
        NotifyNavigationState();
    }
    private void RaiseNavigationState()
    {
        foreach (var name in new[]
                 {
                     nameof(IsHomeActive), nameof(IsLibrariesActive), nameof(IsSearchActive),
                     nameof(IsSettingsActive), nameof(IsConnectionActive), nameof(IsPlayersActive),
                     nameof(IsDiagnosticsActive), nameof(IsServerActive), nameof(IsRemoteActive),
                     nameof(CurrentPage), nameof(IsChromeVisible), nameof(ShowMiniPlayer),
                     nameof(ShowVideoMiniPlayer), nameof(CanGoBack), nameof(CanNavigateBack),
                     nameof(BackTargetTitle), nameof(IsHomePage), nameof(PageTitle), nameof(IsLibraries),
                     nameof(IsServerDashboardActive), nameof(HasLocalServer), nameof(IsLocalServerActive)
                 })
            OnPropertyChanged(name);
        BackCommand?.RaiseCanExecuteChanged();
    }

    public bool IsLibraries => _currentPage == AppPage.Libraries;
    public bool IsPlayerPage => _currentPage is AppPage.VideoPlayer or AppPage.AudioPlayer;

    /// <summary>
    /// Back system: if the Library page has internal folder history it pops one
    /// level; otherwise the global navigation history returns to the previous
    /// location (restoring library folder/scroll or Home scroll).
    /// </summary>
    public async Task GoBackAsync()
    {
        if (_currentPage == AppPage.Libraries && Library.CanGoBack)
        {
            await Library.GoBackAsync();
            UpdateCurrentHistoryEntry(Library.CaptureNavState());
            RaiseNavigationState();
            NotifyNavigationState();
            return;
        }
        if (!_history.CanGoBack)
        {
            if (_currentPage is AppPage.VideoPlayer or AppPage.AudioPlayer)
                Navigate(AppPage.Dashboard, resetHistory: true);
            return;
        }
        var target = _history.Pop();
        if (target is null) return;
        _restoringHistory = true;
        try
        {
            if (target.Page == AppPage.Libraries)
            {
                Navigate(AppPage.Libraries, loadLibraries: false, restoring: true);
                await Library.RestoreLocationAsync(target.LibraryState);
            }
            else
            {
                if (target.Page == AppPage.Dashboard)
                {
                    _pendingHomeScrollOffset = target.HomeScrollOffset;
                    _restoreHomeScrollPending = true;
                }
                Navigate(target.Page, restoring: true);
            }
        }
        finally
        {
            _restoringHistory = false;
        }
        RaiseNavigationState();
        NotifyNavigationState();
    }

    /// <summary>Open the Settings center directly on a specific section.</summary>
    public void NavigateSettings(string sectionKey)
    {
        SettingsVm.SelectSection(sectionKey);
        if (_currentPage == AppPage.Settings)
        {
            // The SelectedNav setter already started the section load.
            return;
        }
        Navigate(AppPage.Settings);
    }

    /// <summary>Start the simplified connection wizard without the first-launch welcome screen.</summary>
    public void OpenSetupForAddServer()
    {
        Setup.BeginAddServer();
        Navigate(AppPage.Setup);
    }

    /// <summary>Open the connection wizard to edit a saved server's address.</summary>
    public void OpenSetupForEdit(ServerProfile profile)
    {
        Setup.BeginEditProfile(profile);
        Navigate(AppPage.Setup);
    }

    /// <summary>Open the sign-in experience for a saved account that needs a new credential.</summary>
    public void OpenSetupForReauthenticate(ServerProfile profile, string? message = null)
    {
        Setup.BeginReauthenticate(profile, message);
        Navigate(AppPage.Setup);
    }

    /// <summary>Leave the connection wizard and return to account management.</summary>
    public void ReturnFromSetup()
    {
        if (_settings.Current.Profiles.Count > 0)
        {
            NavigateSettings(SettingsSections.UsersApp);
            return;
        }
        Navigate(AppPage.Setup);
        Setup.BeginOnboarding();
    }

    /// <summary>Open the integrated standalone server introduction/setup flow in-app.</summary>
    public void OpenServerSetup()
    {
        _logger.Info("Server", "Opening integrated Create New Server page.");
        ServerSetup.Begin();
        Navigate(AppPage.ServerSetup);
    }

    /// <summary>Open the integrated standalone server management dashboard in-app.</summary>
    public void OpenServerDashboard()
    {
        _logger.Info("Server", "Opening integrated Media Server dashboard.");
        Navigate(AppPage.ServerDashboard);
    }

    /// <summary>Notify bindings when local server availability or active mode changes.</summary>
    public void NotifyServerModeChanged()
    {
        foreach (var name in new[]
                 {
                     nameof(HasLocalServer), nameof(IsLocalServerActive),
                     nameof(HasEmbyServerProfile), nameof(ServerDisplayName)
                 })
            OnPropertyChanged(name);
        SwitchToLocalServerCommand.RaiseCanExecuteChanged();
        SwitchToEmbyServerCommand.RaiseCanExecuteChanged();
        ServerSetup?.RefreshCommands();
    }

    /// <summary>Switch the active client connection to the independent local server.</summary>
    public async Task SwitchToLocalServerAsync()
    {
        if (!HasLocalServer) return;
        try
        {
            App.Server.Start();
            var profile = Settings.Current.Profiles.FirstOrDefault(p => p.IsLocalServer);
            if (profile is null)
            {
                // Legacy local server created before local profiles existed: sign in first.
                Navigate(AppPage.Setup);
                Setup.BeginReauthenticate(new ServerProfile
                {
                    Name = App.Server.Config.ServerName,
                    Url = App.Server.BaseUrl,
                    ServerId = App.Server.Config.ServerId,
                    ServerName = App.Server.Config.ServerName,
                    IsLocalServer = true,
                    AllowInsecureHttp = true
                }, "Sign in to your local server to connect Home and Libraries.");
                return;
            }
            Settings.SetActiveProfile(profile.Id);
            var result = await Connection.RestoreAsync();
            if (result.Success)
            {
                NotifyServerModeChanged();
                await OnConnectedAsync(preferHome: true);
            }
            else
            {
                Navigate(AppPage.Setup);
                Setup.BeginReauthenticate(profile, "Sign in to your local server to continue.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Server", "Switch to local server failed: " + ex.Message);
            ShowToast("Could not switch to local server: " + ex.Message);
        }
    }

    /// <summary>Switch the active client connection back to a saved Emby server.</summary>
    public async Task SwitchToEmbyServerAsync()
    {
        var profile = Settings.Current.Profiles.LastOrDefault(p => !p.IsLocalServer);
        if (profile is null) return;
        try
        {
            Settings.SetActiveProfile(profile.Id);
            var result = await Connection.RestoreAsync();
            if (result.Success)
            {
                NotifyServerModeChanged();
                await OnConnectedAsync(preferHome: true);
            }
            else
            {
                Navigate(AppPage.Setup);
                Setup.BeginReauthenticate(profile, "Sign in again to switch to this Emby server.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Server", "Switch to Emby server failed: " + ex.Message);
            ShowToast("Could not switch to Emby server: " + ex.Message);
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
        // Details is hidden from normal navigation for now; direct playback is
        // the default everywhere. The DetailsViewModel/DetailsView stay in the
        // codebase so they can be re-enabled later.
        _logger.Debug("Navigation", $"Details requested for '{item?.Name}' while Details page is hidden; ignoring.");
    }

    public async Task OnConnectedAsync(bool preferHome = false)
    {
        IsConnected = _connection.IsConnected;
        StatusText = "Connected";
        NotifyAccountChanged();
        Search.Reset();
        if (SettingsVm.SelectedSectionKey == SettingsSections.Storage)
            _ = Storage.OnActivatedAsync();
        // Force-refresh the dashboard so switching accounts or servers never
        // shows the previous account's cached home data.
        await Dashboard.RefreshAsync(force: true);
        var landing = preferHome ? "Home" : _settings.Current.General.DefaultLandingPage;
        Navigate(landing switch
        {
            "Libraries" => AppPage.Libraries,
            "Search" => AppPage.Search,
            "Settings" => AppPage.Settings,
            _ => AppPage.Dashboard
        }, libraryRoot: landing == "Libraries", resetHistory: true);
    }

    private async Task DisconnectAsync()
    {
        await _connection.DisconnectAsync(revokeToken: false, clearSecrets: false);
        IsConnected = false;
        StatusText = "Disconnected";
        NotifyAccountChanged();
        if (_settings.Current.Profiles.Count == 0)
        {
            Navigate(AppPage.Setup, resetHistory: true);
            Setup.BeginOnboarding();
            return;
        }
        // Signing out keeps the saved account and credentials: manage or
        // reconnect from Settings → Users.
        NavigateSettings(SettingsSections.UsersApp);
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
        ConnectionStatus.ServerIdentityMismatch => "Server identity mismatch",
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
            ConnectionStatus.NotEmbyServer or ConnectionStatus.TlsError or
            ConnectionStatus.ServerIdentityMismatch => "error",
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

/// <summary>Selectable card in the automatic LAN discovery results list.</summary>
public sealed class DiscoveredServerItem : ObservableObject
{
    private bool _isSelected;
    private bool _isChecking;
    private bool _isAvailable = true;
    private string _serverVersion = string.Empty;
    private string _name;
    private string _verifiedServerId = string.Empty;
    private ServerProfile? _matchedProfile;
    private string _matchText = string.Empty;

    public DiscoveredServerItem(DiscoveredServer server)
    {
        Server = server;
        _name = string.IsNullOrWhiteSpace(server.Name) ? "Emby server" : server.Name;
    }

    public DiscoveredServer Server { get; }
    public string Name
    {
        get => string.IsNullOrWhiteSpace(_name) ? "Emby server" : _name;
        set => Set(ref _name, value);
    }

    public string Address => Server.DisplayAddress;
    public string Detail => string.IsNullOrWhiteSpace(Server.Id) ? "Local network" : "Server ID " + Server.Id;

    /// <summary>Server ID confirmed via System/Info/Public, independent of the UDP reply.</summary>
    public string VerifiedServerId
    {
        get => _verifiedServerId;
        set => Set(ref _verifiedServerId, value);
    }

    public ServerProfile? MatchedProfile
    {
        get => _matchedProfile;
        set
        {
            if (!Set(ref _matchedProfile, value)) return;
            OnPropertyChanged(nameof(IsSavedServer));
            OnPropertyChanged(nameof(HasSavedCredentials));
            OnPropertyChanged(nameof(MatchText));
        }
    }

    public string MatchText
    {
        get => _matchText;
        set { if (Set(ref _matchText, value)) OnPropertyChanged(nameof(MatchKind)); }
    }

    public bool IsSavedServer => MatchedProfile is not null;
    public bool HasSavedCredentials { get; set; }
    public string MatchKind => string.IsNullOrWhiteSpace(MatchText) ? string.Empty : IsSavedServer ? "ok" : "muted";

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public bool IsChecking { get => _isChecking; set { if (Set(ref _isChecking, value)) NotifyStatus(); } }
    public bool IsAvailable { get => _isAvailable; set { if (Set(ref _isAvailable, value)) NotifyStatus(); } }

    public string ServerVersion
    {
        get => _serverVersion;
        set { if (Set(ref _serverVersion, value)) NotifyStatus(); }
    }

    public string StatusText => IsChecking
        ? "Checking availability…"
        : IsAvailable
            ? (string.IsNullOrWhiteSpace(ServerVersion) ? "Online" : "Online · Emby " + ServerVersion)
            : "Offline";

    public string StatusKind => IsChecking ? "accent" : IsAvailable ? "ok" : "warn";

    private void NotifyStatus()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
    }
}

