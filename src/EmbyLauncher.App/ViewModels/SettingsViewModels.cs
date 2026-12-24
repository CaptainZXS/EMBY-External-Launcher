using System.Collections.ObjectModel;
using System.Windows.Input;
using EmbyLauncher.App.Services;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;
using RepeatMode = EmbyLauncher.Core.Models.RepeatMode;

namespace EmbyLauncher.App.ViewModels;

public static class SettingsSections
{
    public const string General = "app-general";
    public const string PlaybackApp = "app-playback";
    public const string Keyboard = "app-keyboard";
    public const string RemoteControls = "app-remote-controls";
    public const string UsersApp = "app-users";
    public const string PlayersApp = "app-players";
    public const string RemoteApp = "app-remote";
    public const string ServerInfo = "app-server-info";
    public const string DiagnosticsApp = "app-diagnostics";
    public const string Display = "user-display";
    public const string HomeScreen = "user-home";
    public const string PlaybackUser = "user-playback";
    public const string Subtitles = "user-subtitles";
    public const string Profile = "user-profile";
    public const string Notifications = "user-notifications";
    public const string Dashboard = "server-dashboard";
    public const string ServerGeneral = "server-general";
    public const string Users = "server-users";
    public const string Premiere = "server-premiere";
    public const string Library = "server-library";
    public const string Storage = "server-storage";
    public const string LiveTv = "server-livetv";
    public const string Network = "server-network";
    public const string Transcoding = "server-transcoding";
    public const string Database = "server-database";
    public const string Conversions = "server-conversions";
    public const string Tasks = "server-tasks";
    public const string Logs = "server-logs";
}

public sealed class SettingsNavItem
{
    public SettingsNavItem(string key, string label, string icon, string group, bool showGroup,
        string description = "")
    {
        Key = key;
        Label = label;
        Icon = icon;
        Group = group;
        ShowGroup = showGroup;
        Description = description;
    }

    public string Key { get; }
    public string Label { get; }
    public string Icon { get; }
    public string Group { get; }
    public bool ShowGroup { get; }
    public string Description { get; }
}

public sealed class ServerUserRow
{
    public ServerUserRow(UserDto user, string imageUrl)
    {
        User = user;
        ImageUrl = imageUrl;
    }

    public UserDto User { get; }
    public string ImageUrl { get; }
    public string Name => User.Name ?? User.Id;
    public string Id => User.Id;
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString().ToUpperInvariant();
    public bool IsAdmin => User.Policy?.IsAdministrator == true;
    public string Role => IsAdmin ? "Administrator" : "User";
    public string Status => User.Policy?.IsDisabled == true ? "Disabled" : "Active";
    public string Details => $"{(User.HasPassword == true ? "Password set" : "No password")} · {Role} · {Status}";
}

public sealed class ServerLibraryRow
{
    public ServerLibraryRow(VirtualFolderInfo folder)
    {
        Folder = folder;
        Paths = folder.Locations is { Count: > 0 } paths ? string.Join(Environment.NewLine, paths) : "No paths reported";
        CollectionType = string.IsNullOrWhiteSpace(folder.CollectionType)
            ? "mixed content"
            : ItemTile.FriendlyCollection(folder.CollectionType!);
        ScanState = folder.RefreshStatus is null
            ? "Idle"
            : $"{folder.RefreshStatus}{(folder.RefreshProgress is { } p ? $" · {p:0}%" : string.Empty)}";
    }

    public VirtualFolderInfo Folder { get; }
    public string Name => Folder.Name ?? "(unnamed)";
    public string Paths { get; }
    public string CollectionType { get; }
    public string ScanState { get; }
}

public sealed class ServerTaskRow
{
    public ServerTaskRow(TaskInfo task) => Task = task;

    public TaskInfo Task { get; }
    public string Name => Task.Name ?? "(task)";
    public string Id => Task.Id;
    public string State => Task.State.ToString();
    public bool IsRunning => Task.State.ToString().Contains("Running", StringComparison.OrdinalIgnoreCase);
    public string Progress => Task.CurrentProgressPercentage is { } p ? $"{p:0}%" : string.Empty;
    public string LastRun => Task.LastExecutionResult?.StartTimeUtc is { } start
        ? PresentationFormat.DateTime(start.LocalDateTime)
        : "Never";
    public string Category => Task.Category ?? "General";
    public string Description => Task.Description ?? string.Empty;
}

public sealed class ServerLogRow
{
    public ServerLogRow(LogFile file) => File = file;
    public LogFile File { get; }
    public string Name => File.Name ?? "(log)";
    public string Size => File.Size is { } size ? $"{size / 1024.0:0.0} KB" : string.Empty;
    public string Modified => File.DateModified is { } date ? PresentationFormat.DateTime(date.LocalDateTime) : string.Empty;
}

public sealed class ActivityRow
{
    public ActivityRow(ActivityLogEntry entry) => Entry = entry;
    public ActivityLogEntry Entry { get; }
    public string Time => Entry.Date is { } date ? PresentationFormat.Time(date.LocalDateTime) : "—";
    public string Name => Entry.Name ?? Entry.Type ?? "Activity";
    public string Overview => Entry.ShortOverview ?? Entry.Overview ?? string.Empty;
    public string Severity => Entry.Severity.ToString();
}

/// <summary>One library checkbox on the home-screen preferences.</summary>
public sealed class LibraryVisibility : ObservableObject
{
    private readonly BaseItemDto _view;
    private readonly HomeScreenSettings _settings;
    private readonly SettingsManager _manager;

    public LibraryVisibility(BaseItemDto view, HomeScreenSettings settings, SettingsManager manager)
    {
        _view = view;
        _settings = settings;
        _manager = manager;
    }

    public string Id => _view.Id ?? string.Empty;
    public string Name => _view.Name ?? "(library)";
    public string Kind => _view.CollectionType is { } type ? ItemTile.FriendlyCollection(type) : "Library";

    public bool IsVisible
    {
        get => !string.IsNullOrEmpty(Id) && !_settings.HiddenLibraryIds.Contains(Id);
        set
        {
            if (string.IsNullOrEmpty(Id) || IsVisible == value) return;
            _settings.HiddenLibraryIds ??= new List<string>();
            _settings.HiddenLibraryIds.Remove(Id);
            if (!value) _settings.HiddenLibraryIds.Add(Id);
            _manager.Save();
            OnPropertyChanged();
        }
    }
}

/// <summary>
/// The settings center. Local preferences live in <see cref="AppSettings"/>;
/// server operations go through <see cref="ServerAdministrationService"/> and
/// are only shown as available when the server grants the required permission.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private SettingsNavItem? _selectedNav;
    private string _localSaveStatus = string.Empty;
    private string _serverStatus = string.Empty;
    private string _serverError = string.Empty;
    private bool _isServerLoading;
    private bool _isServerBusy;

    private ServerDashboardInfo? _serverDashboard;
    private ServerConfiguration? _serverConfiguration;
    private string _serverNameEdit = string.Empty;
    private string _logText = string.Empty;
    private string _logFilter = string.Empty;
    private string? _selectedLogName;
    private string _newUserName = string.Empty;
    private string _newUserPassword = string.Empty;
    private string _newLibraryName = string.Empty;
    private string _newLibraryType = "movies";
    private string _newLibraryPath = string.Empty;
    private string _newLibraryMetadataLanguage = "en";
    private string _profileNameEdit = string.Empty;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        Users = new UsersSettingsViewModel(main);
        Navigation = BuildNavigation();
        _selectedNav = Navigation.FirstOrDefault();
        SectionOrder = new ObservableCollection<string>(
            _main.Settings.Current.HomeScreen.SectionOrder ?? new List<string>());
        Languages = new[] { "en-US", "en-GB", "de-DE", "fr-FR", "es-ES", "hi-IN", "bn-BD", "ja-JP", "pt-BR", "ru-RU", "zh-CN" };
        RefreshCommand = new RelayCommand(async _ => await LoadSectionAsync(SelectedSectionKey));
        SaveCommand = new RelayCommand(_ => Save());
        ResetSectionCommand = new RelayCommand(_ => ResetCurrentSection());
        SaveServerNameCommand = new RelayCommand(async _ => await SaveServerNameAsync());
        AddUserCommand = new RelayCommand(async _ => await AddUserAsync());
        DeleteUserCommand = new RelayCommand(async obj => { if (obj is ServerUserRow row) await DeleteUserAsync(row); });
        ToggleAdminCommand = new RelayCommand(async obj => { if (obj is ServerUserRow row) await ToggleAdminAsync(row); });
        AddLibraryCommand = new RelayCommand(async _ => await AddLibraryAsync());
        RemoveLibraryCommand = new RelayCommand(async obj => { if (obj is ServerLibraryRow row) await RemoveLibraryAsync(row); });
        ScanLibrariesCommand = new RelayCommand(async _ => await ScanLibrariesAsync());
        StartTaskCommand = new RelayCommand(async obj => { if (obj is ServerTaskRow row) await RunTaskAsync(row, start: true); });
        StopTaskCommand = new RelayCommand(async obj => { if (obj is ServerTaskRow row) await RunTaskAsync(row, start: false); });
        LoadLogCommand = new RelayCommand(async obj => { if (obj is ServerLogRow row) await LoadLogAsync(row); });
        FilterLogCommand = new RelayCommand(_ => ApplyLogFilter());
        SaveProfileNameCommand = new RelayCommand(async _ => await SaveProfileNameAsync());
        MoveSectionUpCommand = new RelayCommand(obj => MoveSection(obj as string, -1));
        MoveSectionDownCommand = new RelayCommand(obj => MoveSection(obj as string, +1));
        RefreshHomeLibrariesCommand = new RelayCommand(async _ => await LoadHomeLibraryOptionsAsync());
        InitializeRemoteBindings();
    }

    // ----------------------------------------------------------- navigation

    public UsersSettingsViewModel Users { get; }
    public ObservableCollection<SettingsNavItem> Navigation { get; }

    public SettingsNavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!Set(ref _selectedNav, value) || value is null) return;
            NotifySelectionChanged();
            if (_main.CurrentPage == AppPage.Settings)
                _ = LoadSectionAsync(value.Key);
        }
    }

    public void SelectSection(string key)
    {
        var item = Navigation.FirstOrDefault(n => string.Equals(n.Key, key, StringComparison.OrdinalIgnoreCase));
        if (item is not null) SelectedNav = item;
    }

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedSectionKey));
        OnPropertyChanged(nameof(SelectedSectionTitle));
        OnPropertyChanged(nameof(SelectedSectionDescription));
        OnPropertyChanged(nameof(IsServerSectionSelected));
        OnPropertyChanged(nameof(EmbeddedView));
        OnPropertyChanged(nameof(IsEmbeddedSection));
        OnPropertyChanged(nameof(ShowSettingsHeader));
        OnPropertyChanged(nameof(CanSaveLocally));
        OnPropertyChanged(nameof(CanRefreshSection));
    }

    public string SelectedSectionKey => SelectedNav?.Key ?? SettingsSections.General;
    public string SelectedSectionTitle => SelectedNav?.Label ?? "Settings";
    public string SelectedSectionDescription => SelectedNav?.Description ?? string.Empty;
    public bool IsServerSectionSelected => SelectedSectionKey.StartsWith("server-", StringComparison.Ordinal);

    /// <summary>Storage and existing pages hosted inside Settings.</summary>
    public object? EmbeddedView => SelectedSectionKey switch
    {
        SettingsSections.Storage => _main.StoragePage,
        SettingsSections.RemoteApp => _main.RemotePage,
        SettingsSections.PlayersApp => _main.PlayersPage,
        SettingsSections.ServerInfo => _main.ServerPage,
        SettingsSections.DiagnosticsApp => _main.DiagnosticsPage,
        _ => null
    };

    public StorageSettingsViewModel Storage => _main.Storage;

    public bool IsEmbeddedSection => EmbeddedView is not null;
    public bool ShowSettingsHeader => !IsEmbeddedSection;

    public bool CanSaveLocally => SelectedSectionKey is
        SettingsSections.General or SettingsSections.PlaybackApp or SettingsSections.Keyboard or
        SettingsSections.RemoteControls or SettingsSections.Display or SettingsSections.HomeScreen or
        SettingsSections.PlaybackUser or SettingsSections.Subtitles or
        SettingsSections.Notifications;

    public bool CanRefreshSection => !IsEmbeddedSection && IsServerSectionSelected;

    private static ObservableCollection<SettingsNavItem> BuildNavigation()
    {
        var items = new List<SettingsNavItem>();
        void Add(string group, params (string Key, string Label, string Icon, string Description)[] entries)
        {
            for (var i = 0; i < entries.Length; i++)
                items.Add(new SettingsNavItem(entries[i].Key, entries[i].Label, entries[i].Icon, group,
                    i == 0, entries[i].Description));
        }

        Add("General",
            (SettingsSections.General, "General", "\uE713", "Application preferences, startup behavior and local storage."),
            (SettingsSections.Display, "Display", "\uE7F4", "Homepage and library artwork, appearance and animation."),
            (SettingsSections.HomeScreen, "Home Screen", "\uE80F", "Choose what appears on the home screen and in which order."),
            (SettingsSections.Profile, "Profile", "\uE77B", "Your signed-in Emby account details."),
            (SettingsSections.Notifications, "Notifications", "\uEA8F", "Control notifications for connection, playback and server events."));
        Add("Accounts",
            (SettingsSections.UsersApp, "Users", "\uE77B", "Manage saved Emby servers and accounts. Add, switch, edit or remove connections."));
        Add("Playback",
            (SettingsSections.PlaybackApp, "Playback", "\uE768", "Player preference, transcoding behavior and internal LibVLC playback."),
            (SettingsSections.PlaybackUser, "Audio & Resume", "\uE8D6", "Resume behavior, audio, shuffle and repeat preferences."),
            (SettingsSections.Subtitles, "Subtitles", "\uE8D2", "Subtitle language, styling, position and source."),
            (SettingsSections.PlayersApp, "External Players", "\uE7FC", "Configure external players and network path mappings."));
        Add("Remote",
            (SettingsSections.RemoteApp, "Emby Remote", "\uE8EA", "Emby Remote server, Android pairing and connected devices."),
            (SettingsSections.RemoteControls, "Remote Controls", "\uE962", "Customize the keyboard shortcuts used by the Android remote."),
            (SettingsSections.Keyboard, "Keyboard", "\uE765", "Keyboard shortcuts for navigation and playback."));
        Add("Server",
            (SettingsSections.ServerInfo, "Server Information", "\uE774", "Live server identity, connection and API information."),
            (SettingsSections.Dashboard, "Dashboard", "\uE80F", "Server status, activity and session overview."),
            (SettingsSections.ServerGeneral, "Server General", "\uE713", "Server identity and read-only configuration."),
            (SettingsSections.Users, "Server Users", "\uE716", "Emby server user accounts and permissions."),
            (SettingsSections.Premiere, "Emby Premiere", "\uE735", "Emby Premiere information reported by the server."),
            (SettingsSections.Library, "Library", "\uE8B7", "Manage the libraries configured on the Emby server."),
            (SettingsSections.Storage, "Storage", "\uEDA2", "Indexed media sizes by library, folder and file, deletion and library refresh."),
            (SettingsSections.LiveTv, "Live TV", "\uE7F4", "Live TV status and tuner information."),
            (SettingsSections.Network, "Network", "\uE774", "Server network configuration (read-only)."),
            (SettingsSections.Transcoding, "Transcoding", "\uE8B5", "Transcoding and hardware acceleration information."),
            (SettingsSections.Database, "Database", "\uE8F1", "Database settings reported by the server (read-only)."),
            (SettingsSections.Conversions, "Conversions", "\uE895", "Conversion and sync jobs on the server."),
            (SettingsSections.Tasks, "Scheduled Tasks", "\uE823", "Scheduled tasks on the Emby server."));
        Add("Diagnostics",
            (SettingsSections.DiagnosticsApp, "Diagnostics", "\uE9D9", "Connection diagnostics, live status and the application event log."),
            (SettingsSections.Logs, "Server Logs", "\uE8A5", "Read server log files with credential redaction."));
        return new ObservableCollection<SettingsNavItem>(items);
    }

    // ------------------------------------------------------- local settings

    public AppSettings Settings => _main.Settings.Current;
    public GeneralSettings General => _main.Settings.Current.General;
    public bool StartMaximized
    {
        get => _main.Settings.Current.Window.IsMaximized;
        set
        {
            if (_main.Settings.Current.Window.IsMaximized == value) return;
            _main.Settings.Current.Window.IsMaximized = value;
            if (System.Windows.Application.Current?.MainWindow is { } window)
            {
                window.ResizeMode = value ? System.Windows.ResizeMode.NoResize : System.Windows.ResizeMode.CanResize;
                window.WindowState = value ? System.Windows.WindowState.Maximized : System.Windows.WindowState.Normal;
            }
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool RememberCredentials
    {
        get => _main.Settings.Current.RememberCredentials;
        set
        {
            if (_main.Settings.Current.RememberCredentials == value) return;
            _main.Settings.Current.RememberCredentials = value;
            if (!value)
            {
                // Honor the opt-out immediately: remove stored profile and
                // Connect credentials rather than merely skipping restore.
                _main.Settings.ClearAllProfileCredentials();
                _main.Settings.ClearConnectSession();
            }
            if (!PersistLocalSettings())
            {
                _main.Settings.Current.RememberCredentials = !value;
                OnPropertyChanged();
                return;
            }
            OnPropertyChanged();
        }
    }
    public DisplaySettings Display => _main.Settings.Current.Display;
    public HomeScreenSettings HomeScreen => _main.Settings.Current.HomeScreen;
    public PlaybackPreferences PlaybackPrefs => _main.Settings.Current.Playback;
    public SubtitlePreferences SubtitlePrefs => _main.Settings.Current.Subtitles;
    public NotificationPreferences NotificationPrefs => _main.Settings.Current.Notifications;
    public KeyboardSettings KeyboardPrefs => _main.Settings.Current.Keyboard;
    public PlayerSettings Players => _main.Settings.Current.Players;
    public PerformanceSettings Performance => _main.Settings.Current.Performance;

    // ------------------------------------------- playback / performance bindings
    // Auto-saving proxies for the newer tuning values. Each setter writes straight
    // to the underlying model (mirroring LibraryVisibility.IsVisible) and persists
    // immediately so these controls do not depend on the "Save local settings" button.

    public bool PlaybackUseInternalVideoPlayer
    {
        get => PlaybackPrefs.UseInternalVideoPlayer;
        set
        {
            if (PlaybackPrefs.UseInternalVideoPlayer == value) return;
            PlaybackPrefs.UseInternalVideoPlayer = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackUseInternalAudioPlayer
    {
        get => PlaybackPrefs.UseInternalAudioPlayer;
        set
        {
            if (PlaybackPrefs.UseInternalAudioPlayer == value) return;
            PlaybackPrefs.UseInternalAudioPlayer = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public float PlaybackDefaultVolume
    {
        get => PlaybackPrefs.DefaultVolume;
        set
        {
            var volume = Math.Clamp(value, 0f, 1f);
            if (Math.Abs(PlaybackPrefs.DefaultVolume - volume) < 0.0001f) return;
            PlaybackPrefs.DefaultVolume = volume;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackShuffle
    {
        get => PlaybackPrefs.Shuffle;
        set
        {
            if (PlaybackPrefs.Shuffle == value) return;
            PlaybackPrefs.Shuffle = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    /// <summary>User-facing repeat choices; mapped to/from the <see cref="RepeatMode"/> enum.</summary>
    public string[] RepeatModes => Enum.GetValues<RepeatMode>().Select(m => m.ToString()).ToArray();

    public string PlaybackRepeat
    {
        get => PlaybackPrefs.Repeat.ToString();
        set
        {
            if (!Enum.TryParse<RepeatMode>(value, true, out var mode) || mode == PlaybackPrefs.Repeat) return;
            PlaybackPrefs.Repeat = mode;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackContinueAudioWhileNavigating
    {
        get => PlaybackPrefs.ContinueAudioWhileNavigating;
        set
        {
            if (PlaybackPrefs.ContinueAudioWhileNavigating == value) return;
            PlaybackPrefs.ContinueAudioWhileNavigating = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackShowMiniPlayer
    {
        get => PlaybackPrefs.ShowMiniPlayer;
        set
        {
            if (PlaybackPrefs.ShowMiniPlayer == value) return;
            PlaybackPrefs.ShowMiniPlayer = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackHardwareAcceleration
    {
        get => PlaybackPrefs.HardwareAcceleration;
        set
        {
            if (PlaybackPrefs.HardwareAcceleration == value) return;
            PlaybackPrefs.HardwareAcceleration = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public string PlaybackInternalAudioLanguage
    {
        get => PlaybackPrefs.InternalAudioLanguage;
        set
        {
            if (PlaybackPrefs.InternalAudioLanguage == value) return;
            PlaybackPrefs.InternalAudioLanguage = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public string PlaybackInternalSubtitleLanguage
    {
        get => PlaybackPrefs.InternalSubtitleLanguage;
        set
        {
            if (PlaybackPrefs.InternalSubtitleLanguage == value) return;
            PlaybackPrefs.InternalSubtitleLanguage = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackShowPlayerControlsInfo
    {
        get => PlaybackPrefs.ShowPlayerControlsInfo;
        set
        {
            if (PlaybackPrefs.ShowPlayerControlsInfo == value) return;
            PlaybackPrefs.ShowPlayerControlsInfo = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    // ---- in-player navigation preferences (wheel + keyboard video skipping) ----

    public bool PlaybackWheelNavigationEnabled
    {
        get => PlaybackPrefs.WheelNavigationEnabled;
        set
        {
            if (PlaybackPrefs.WheelNavigationEnabled == value) return;
            PlaybackPrefs.WheelNavigationEnabled = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public string[] WheelDirectionOptions => new[]
    {
        "Wheel up: previous video",
        "Wheel up: next video"
    };

    public string PlaybackWheelDirection
    {
        get => string.Equals(PlaybackPrefs.WheelDirection, "UpNext", StringComparison.OrdinalIgnoreCase)
            ? WheelDirectionOptions[1]
            : WheelDirectionOptions[0];
        set
        {
            var direction = string.Equals(value, WheelDirectionOptions[1], StringComparison.OrdinalIgnoreCase)
                ? "UpNext" : "UpPrevious";
            if (string.Equals(PlaybackPrefs.WheelDirection, direction, StringComparison.OrdinalIgnoreCase)) return;
            PlaybackPrefs.WheelDirection = direction;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int[] WheelSensitivityOptions => new[] { 1, 2, 3, 4, 5 };

    public int PlaybackWheelSensitivity
    {
        get => Math.Clamp(PlaybackPrefs.WheelSensitivity, 1, 5);
        set
        {
            var clamped = Math.Clamp(value, 1, 5);
            if (PlaybackPrefs.WheelSensitivity == clamped) return;
            PlaybackPrefs.WheelSensitivity = clamped;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PlaybackKeyboardNavigationEnabled
    {
        get => PlaybackPrefs.PlayerKeyboardNavigationEnabled;
        set
        {
            if (PlaybackPrefs.PlayerKeyboardNavigationEnabled == value) return;
            PlaybackPrefs.PlayerKeyboardNavigationEnabled = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public string PlaybackPreviousVideoShortcut
    {
        get => PlaybackPrefs.PreviousVideoShortcut;
        set
        {
            var text = (value ?? string.Empty).Trim();
            if (PlaybackPrefs.PreviousVideoShortcut == text) return;
            PlaybackPrefs.PreviousVideoShortcut = text;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public string PlaybackNextVideoShortcut
    {
        get => PlaybackPrefs.NextVideoShortcut;
        set
        {
            var text = (value ?? string.Empty).Trim();
            if (PlaybackPrefs.NextVideoShortcut == text) return;
            PlaybackPrefs.NextVideoShortcut = text;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformanceHomeCacheSeconds
    {
        get => Performance.HomeCacheSeconds;
        set
        {
            if (Performance.HomeCacheSeconds == value) return;
            Performance.HomeCacheSeconds = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformanceLibraryPageSize
    {
        get => Performance.LibraryPageSize;
        set
        {
            if (Performance.LibraryPageSize == value) return;
            Performance.LibraryPageSize = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformanceConcurrentImageRequests
    {
        get => Performance.ConcurrentImageRequests;
        set
        {
            if (Performance.ConcurrentImageRequests == value) return;
            Performance.ConcurrentImageRequests = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformancePosterRequestWidth
    {
        get => Performance.PosterRequestWidth;
        set
        {
            if (Performance.PosterRequestWidth == value) return;
            Performance.PosterRequestWidth = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformanceBackdropRequestWidth
    {
        get => Performance.BackdropRequestWidth;
        set
        {
            if (Performance.BackdropRequestWidth == value) return;
            Performance.BackdropRequestWidth = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public bool PerformanceBackgroundRefresh
    {
        get => Performance.BackgroundRefresh;
        set
        {
            if (Performance.BackgroundRefresh == value) return;
            Performance.BackgroundRefresh = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    public int PerformanceImageCacheLimitMb
    {
        get => Performance.ImageCacheLimitMb;
        set
        {
            if (Performance.ImageCacheLimitMb == value) return;
            Performance.ImageCacheLimitMb = value;
            OnPropertyChanged();
            PersistLocalSettings();
        }
    }

    // ------------------------------------------- homepage artwork size (live)
    public string[] HomeArtworkSizePresets => new[] { "Small", "Medium", "Large", "ExtraLarge", "Custom" };
    public double HomeArtworkWidthMin => 96;
    public double HomeArtworkWidthMax => 420;

    // Content-first artwork presets: larger tiles than the compact sidebar-era
    // layout so the artwork dominates the window.
    public static double ArtworkWidthForPreset(string? preset) => preset?.ToLowerInvariant() switch
    {
        "small" => 170,
        "large" => 280,
        "extralarge" => 340,
        _ => 220
    };

    /// <summary>Preset selector for homepage artwork size; updates the exact width too.</summary>
    public string HomeArtworkSize
    {
        get
        {
            var current = Display.HomeArtworkSize;
            if (string.IsNullOrWhiteSpace(current)) return "Medium";
            return HomeArtworkSizePresets.FirstOrDefault(p =>
                       string.Equals(p, current, StringComparison.OrdinalIgnoreCase)) ?? "Custom";
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == "Custom") return;
            var width = ArtworkWidthForPreset(value);
            if (string.Equals(Display.HomeArtworkSize, value, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(Display.HomeArtworkWidth - width) < 0.01) return;
            Display.HomeArtworkSize = value;
            Display.HomeArtworkWidth = width;
            RaiseHomeArtworkProxyChanges();
            PersistLocalSettings();
        }
    }

    /// <summary>Exact homepage artwork width in device-independent pixels.</summary>
    public double HomeArtworkWidth
    {
        get => Math.Clamp(Display.HomeArtworkWidth > 0 ? Display.HomeArtworkWidth : 170, 96, 360);
        set
        {
            var width = Math.Clamp(Math.Round(value), 96, 360);
            if (Math.Abs(Display.HomeArtworkWidth - width) < 0.01) return;
            Display.HomeArtworkWidth = width;
            Display.HomeArtworkSize = HomeArtworkSizePresets.FirstOrDefault(p =>
                Math.Abs(ArtworkWidthForPreset(p) - width) < 0.5) ?? "Custom";
            RaiseHomeArtworkProxyChanges();
            PersistLocalSettings();
        }
    }

    public string HomeArtworkWidthText => $"{HomeArtworkWidth:0} px";

    // ------------------------------------------- library artwork density (live)
    public double LibraryDensityMin => DisplaySettings.LibraryDensityMinimum;
    public double LibraryDensityMax => DisplaySettings.LibraryDensityMaximum;

    /// <summary>
    /// Overall Library artwork density: 1 = one large artwork per row,
    /// 10 = dense multi-column/multi-row grid. The Library page derives actual
    /// tile size and column count from this plus the current viewport width.
    /// </summary>
    public double LibraryDensity
    {
        get => Display.ResolveLibraryDensity();
        set
        {
            var density = Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero),
                LibraryDensityMin, LibraryDensityMax);
            if (Display.LibraryDensity > 0 && Math.Abs(Display.LibraryDensity - density) < 0.01) return;
            Display.LibraryDensity = density;
            RaiseLibraryDensityProxyChanges();
            PersistLocalSettings();
        }
    }

    public string LibraryDensityText => $"{LibraryDensity:0} / 10";

    public string LibraryDensityDetail => LibraryDensity switch
    {
        <= 2 => "Large artwork",
        <= 5 => "Comfortable grid",
        <= 8 => "Dense grid",
        _ => "Very dense grid"
    };

    private void RaiseLibraryDensityProxyChanges()
    {
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(LibraryDensity));
        OnPropertyChanged(nameof(LibraryDensityText));
        OnPropertyChanged(nameof(LibraryDensityDetail));
    }

    private void RaiseHomeArtworkProxyChanges()
    {
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(HomeArtworkSize));
        OnPropertyChanged(nameof(HomeArtworkWidth));
        OnPropertyChanged(nameof(HomeArtworkWidthText));
    }

    private void RaisePlaybackProxyChanges()
    {
        OnPropertyChanged(nameof(PlaybackUseInternalVideoPlayer));
        OnPropertyChanged(nameof(PlaybackUseInternalAudioPlayer));
        OnPropertyChanged(nameof(PlaybackDefaultVolume));
        OnPropertyChanged(nameof(PlaybackShuffle));
        OnPropertyChanged(nameof(PlaybackRepeat));
        OnPropertyChanged(nameof(PlaybackContinueAudioWhileNavigating));
        OnPropertyChanged(nameof(PlaybackShowMiniPlayer));
        OnPropertyChanged(nameof(PlaybackHardwareAcceleration));
        OnPropertyChanged(nameof(PlaybackInternalAudioLanguage));
        OnPropertyChanged(nameof(PlaybackInternalSubtitleLanguage));
        OnPropertyChanged(nameof(PlaybackShowPlayerControlsInfo));
        OnPropertyChanged(nameof(PlaybackWheelNavigationEnabled));
        OnPropertyChanged(nameof(PlaybackWheelDirection));
        OnPropertyChanged(nameof(PlaybackWheelSensitivity));
        OnPropertyChanged(nameof(PlaybackKeyboardNavigationEnabled));
        OnPropertyChanged(nameof(PlaybackPreviousVideoShortcut));
        OnPropertyChanged(nameof(PlaybackNextVideoShortcut));
    }

    private void RaisePerformanceProxyChanges()
    {
        OnPropertyChanged(nameof(Performance));
        OnPropertyChanged(nameof(PerformanceHomeCacheSeconds));
        OnPropertyChanged(nameof(PerformanceLibraryPageSize));
        OnPropertyChanged(nameof(PerformanceConcurrentImageRequests));
        OnPropertyChanged(nameof(PerformancePosterRequestWidth));
        OnPropertyChanged(nameof(PerformanceBackdropRequestWidth));
        OnPropertyChanged(nameof(PerformanceBackgroundRefresh));
        OnPropertyChanged(nameof(PerformanceImageCacheLimitMb));
    }

    public Array ThemeModes => Enum.GetValues<ThemeMode>();
    public string[] Languages { get; }
    public Array PlayerChoices => Enum.GetValues<PreferredPlayer>();
    public Array PlaybackModes => Enum.GetValues<PlaybackMode>();
    public string[] LandingPages => new[] { "Home", "Libraries", "Search", "Settings" };
    public string[] QualityChoices => new[] { "Auto", "Original", "1080p", "720p", "480p" };
    public string[] SubtitlePositions => new[] { "Bottom", "Top", "Center" };
    public string[] SubtitleSources => new[] { "Embedded", "External", "Automatic" };
    public string[] LibraryTypes => new[] { "movies", "tvshows", "music", "musicvideos", "homevideos", "books", "photos", "mixed" };

    public string LocalSaveStatus { get => _localSaveStatus; set => Set(ref _localSaveStatus, value); }

    public void Save()
    {
        PersistLocalSettings("Saved " + DateTime.Now.ToString("HH:mm:ss") + " · local preferences");
    }

    /// <summary>
    /// Persists local settings and reports the real write outcome. Used by both
    /// explicit Save and auto-saving setters so the UI never claims success
    /// after a failed disk write.
    /// </summary>
    private bool PersistLocalSettings(string? successMessage = null)
    {
        var result = _main.Settings.Save();
        if (!result.Success)
        {
            var message = "Could not save local preferences: " + (result.Error ?? "unknown storage error");
            LocalSaveStatus = message;
            _main.Logger.Warning("Settings", message);
            _main.ShowToast(message);
            return false;
        }
        LocalSaveStatus = successMessage ??
                          "Saved " + DateTime.Now.ToString("HH:mm:ss") + " · local preferences";
        return true;
    }

    private void ResetCurrentSection()
    {
        var defaults = new AppSettings();
        switch (SelectedSectionKey)
        {
            case SettingsSections.General:
                _main.Settings.Current.General = defaults.General;
                _main.Settings.Current.Performance = defaults.Performance;
                OnPropertyChanged(nameof(General));
                RaisePerformanceProxyChanges();
                break;
            case SettingsSections.PlaybackApp:
            case SettingsSections.PlaybackUser:
                _main.Settings.Current.Playback = defaults.Playback;
                OnPropertyChanged(nameof(PlaybackPrefs));
                RaisePlaybackProxyChanges();
                break;
            case SettingsSections.Keyboard:
                _main.Settings.Current.Keyboard = defaults.Keyboard;
                OnPropertyChanged(nameof(KeyboardPrefs));
                break;
            case SettingsSections.RemoteControls:
                _main.Settings.Current.Remote.KeyBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                ReloadRemoteBindings();
                RemoteBindingStatus = "Default key bindings restored.";
                break;
            case SettingsSections.Display:
                _main.Settings.Current.Display = defaults.Display;
                OnPropertyChanged(nameof(Display));
                RaiseHomeArtworkProxyChanges();
                RaiseLibraryDensityProxyChanges();
                break;
            case SettingsSections.HomeScreen:
                _main.Settings.Current.HomeScreen = defaults.HomeScreen;
                OnPropertyChanged(nameof(HomeScreen));
                break;
            case SettingsSections.Subtitles:
                _main.Settings.Current.Subtitles = defaults.Subtitles;
                OnPropertyChanged(nameof(SubtitlePrefs));
                break;
            case SettingsSections.Notifications:
                _main.Settings.Current.Notifications = defaults.Notifications;
                OnPropertyChanged(nameof(NotificationPrefs));
                break;
            case SettingsSections.Profile:
                LocalSaveStatus = "Account profile details are managed by Emby and cannot be reset locally.";
                return;
            default:
                LocalSaveStatus = "This section is served by Emby and cannot be reset locally.";
                return;
        }
        if (PersistLocalSettings())
            LocalSaveStatus = "Section reset to defaults and saved.";
    }

    // ------------------------------------------------------- server state

    public ServerAdministrationService? Admin => _main.Connection.Api is { } api
        ? new ServerAdministrationService(api, _main.Logger)
        : null;

    public bool IsAdmin => _main.Connection.IsAdministrator;
    public string PermissionNote => _main.Connection.Api is null
        ? "Not connected to a server."
        : IsAdmin
            ? "Signed in as an administrator: server settings are available."
            : "This account is not a server administrator. Administrative controls will report a permission error from Emby.";

    public ServerDashboardInfo? ServerDashboard { get => _serverDashboard; private set => Set(ref _serverDashboard, value); }
    public ServerConfiguration? ServerConfiguration { get => _serverConfiguration; private set => Set(ref _serverConfiguration, value); }
    public string ServerNameEdit { get => _serverNameEdit; set => Set(ref _serverNameEdit, value); }
    public string ServerStatus { get => _serverStatus; private set => Set(ref _serverStatus, value); }
    public string ServerError { get => _serverError; private set { if (Set(ref _serverError, value)) OnPropertyChanged(nameof(HasServerError)); } }
    public bool HasServerError => !string.IsNullOrWhiteSpace(ServerError);
    public bool IsServerLoading { get => _isServerLoading; private set => Set(ref _isServerLoading, value); }
    public bool IsServerBusy { get => _isServerBusy; private set => Set(ref _isServerBusy, value); }

    public ObservableCollection<ServerUserRow> ServerUsers { get; } = new();
    public ObservableCollection<ServerLibraryRow> ServerLibraries { get; } = new();
    public ObservableCollection<ServerTaskRow> ServerTasks { get; } = new();
    public ObservableCollection<ServerLogRow> ServerLogs { get; } = new();
    public ObservableCollection<ActivityRow> ServerActivity { get; } = new();

    public string LogText { get => _logText; private set => Set(ref _logText, value); }
    public string LogFilter { get => _logFilter; set => Set(ref _logFilter, value); }
    public string? SelectedLogName { get => _selectedLogName; private set => Set(ref _selectedLogName, value); }

    public string NewUserName { get => _newUserName; set => Set(ref _newUserName, value); }
    public string NewUserPassword { get => _newUserPassword; set => Set(ref _newUserPassword, value); }
    public string NewLibraryName { get => _newLibraryName; set => Set(ref _newLibraryName, value); }
    public string NewLibraryType { get => _newLibraryType; set => Set(ref _newLibraryType, value); }
    public string NewLibraryPath { get => _newLibraryPath; set => Set(ref _newLibraryPath, value); }
    public string NewLibraryMetadataLanguage { get => _newLibraryMetadataLanguage; set => Set(ref _newLibraryMetadataLanguage, value); }

    // profile
    public ObservableCollection<KeyValuePair<string, string>> ProfileRows { get; } = new();
    public string ProfileImageUrl { get; private set; } = string.Empty;
    public string ProfileNameEdit { get => _profileNameEdit; set => Set(ref _profileNameEdit, value); }
    public string ProfileSummary { get; private set; } = string.Empty;

    // home screen helpers
    public ObservableCollection<string> SectionOrder { get; }
    public ObservableCollection<LibraryVisibility> HomeLibraryOptions { get; } = new();

    // server capability text
    public SystemInfo? ServerInfo => _main.Connection.ServerInfo;
    public string TranscodingTempPathText => ServerInfo?.TranscodingTempPath ?? "Not reported";
    public string HardwareAccelerationText => ServerInfo?.HardwareAccelerationRequiresPremiere switch
    {
        true => "Hardware acceleration requires Emby Premiere on this server.",
        false => "Hardware acceleration does not require Emby Premiere on this server.",
        null => "Not reported by the server."
    };
    public string ServerAddressText => _main.Connection.Api?.BaseUrl ?? "Not connected";

    private void MoveSection(string? key, int delta)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        var index = SectionOrder.IndexOf(key);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= SectionOrder.Count) return;
        SectionOrder.Move(index, target);
        HomeScreen.SectionOrder = SectionOrder.ToList();
        PersistLocalSettings();
    }

    public async Task LoadHomeLibraryOptionsAsync()
    {
        var api = _main.Connection.Api;
        if (api is null) return;
        try
        {
            var views = await api.GetUserViewsAsync();
            HomeLibraryOptions.Clear();
            foreach (var view in views?.Items ?? new List<BaseItemDto>())
                HomeLibraryOptions.Add(new LibraryVisibility(view, HomeScreen, _main.Settings));
        }
        catch (Exception ex)
        {
            ServerError = "Libraries could not be loaded: " + ex.Message;
        }
    }

    // ------------------------------------------------------------- commands

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand ResetSectionCommand { get; }
    public RelayCommand SaveServerNameCommand { get; }
    public RelayCommand AddUserCommand { get; }
    public RelayCommand DeleteUserCommand { get; }
    public RelayCommand ToggleAdminCommand { get; }
    public RelayCommand AddLibraryCommand { get; }
    public RelayCommand RemoveLibraryCommand { get; }
    public RelayCommand ScanLibrariesCommand { get; }
    public RelayCommand StartTaskCommand { get; }
    public RelayCommand StopTaskCommand { get; }
    public RelayCommand LoadLogCommand { get; }
    public RelayCommand FilterLogCommand { get; }
    public RelayCommand SaveProfileNameCommand { get; }
    public RelayCommand MoveSectionUpCommand { get; }
    public RelayCommand MoveSectionDownCommand { get; }
    public RelayCommand RefreshHomeLibrariesCommand { get; }

    // ------------------------------------------------------------ loaders

    public async Task LoadSectionAsync(string key)
    {
        ServerError = string.Empty;
        // The active Emby user/server preference scope may have changed during
        // account switching; re-expose the current local objects.
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(General));
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(HomeScreen));
        OnPropertyChanged(nameof(PlaybackPrefs));
        OnPropertyChanged(nameof(SubtitlePrefs));
        OnPropertyChanged(nameof(NotificationPrefs));
        OnPropertyChanged(nameof(KeyboardPrefs));
        OnPropertyChanged(nameof(Players));
        OnPropertyChanged(nameof(Performance));
        OnPropertyChanged(nameof(RememberCredentials));
        OnPropertyChanged(nameof(StartMaximized));
        RaisePlaybackProxyChanges();
        RaisePerformanceProxyChanges();
        RaiseHomeArtworkProxyChanges();
        RaiseLibraryDensityProxyChanges();
        SectionOrder.Clear();
        foreach (var section in _main.Settings.Current.HomeScreen.SectionOrder ?? new List<string>())
            SectionOrder.Add(section);
        try
        {
            switch (key)
            {
                case SettingsSections.RemoteControls:
                    if (!IsRecordingRemoteBinding && !HasRemoteBindingChanges) ReloadRemoteBindings();
                    break;
                case SettingsSections.Profile: await LoadProfileAsync(); break;
                case SettingsSections.HomeScreen: await LoadHomeLibraryOptionsAsync(); break;
                case SettingsSections.Dashboard: await LoadDashboardAsync(); break;
                case SettingsSections.ServerGeneral:
                case SettingsSections.Network:
                case SettingsSections.Transcoding:
                case SettingsSections.Database:
                    await LoadConfigurationAsync(); break;
                case SettingsSections.Users: await LoadUsersAsync(); break;
                case SettingsSections.Library: await LoadLibrariesAsync(); break;
                case SettingsSections.Tasks: await LoadTasksAsync(); break;
                case SettingsSections.Logs: await LoadLogFilesAsync(); break;
                case SettingsSections.Conversions: await LoadConversionsAsync(); break;
                case SettingsSections.LiveTv: await LoadLiveTvAsync(); break;
                case SettingsSections.Premiere: await LoadPremiereAsync(); break;
                case SettingsSections.UsersApp: Users.Refresh(); break;
                case SettingsSections.RemoteApp: _main.Remote.Refresh(); break;
                case SettingsSections.ServerInfo: _main.Server.Refresh(); break;
                case SettingsSections.DiagnosticsApp: _main.Diagnostics.RefreshCommand.Execute(null); break;
                case SettingsSections.Storage: await _main.Storage.OnActivatedAsync(); break;
            }
        }
        catch (Exception ex)
        {
            ServerError = "This section could not be loaded: " + ex.Message;
            _main.Logger.Warning("Settings", ServerError);
        }
    }

    private void Report(ApiResultBase result, string success)
    {
        if (result.Success) { ServerStatus = success; ServerError = string.Empty; }
        else
        {
            ServerError = result.Message;
            ServerStatus = string.Empty;
            if (NotificationPrefs.ServerStatusNotifications)
                _main.ShowToast("Emby server: " + result.Message);
        }
    }

    private async Task LoadDashboardAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            ServerDashboard = await admin.GetDashboardAsync();
            ServerStatus = "Dashboard refreshed " + DateTime.Now.ToString("HH:mm:ss");
            ServerActivity.Clear();
            var activity = await admin.GetActivityLogAsync(40);
            if (activity.Success && activity.Value is not null)
                foreach (var entry in activity.Value) ServerActivity.Add(new ActivityRow(entry));
        }
        finally { IsServerLoading = false; }
    }

    private async Task LoadConfigurationAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var config = await admin.GetConfigurationAsync();
            if (!config.Success || config.Value is null) { ServerError = config.Message; return; }
            ServerConfiguration = config.Value;
            ServerNameEdit = config.Value.ServerName ?? string.Empty;
            ServerStatus = "Configuration loaded from the server.";
        }
        finally { IsServerLoading = false; }
    }

    private async Task SaveServerNameAsync()
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.SaveServerNameAsync(ServerNameEdit);
            Report(result, "Server name saved to Emby.");
            if (result.Success) await LoadConfigurationAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task LoadUsersAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetUsersAsync();
            ServerUsers.Clear();
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            foreach (var user in result.Value)
                ServerUsers.Add(new ServerUserRow(user, admin.GetUserImageUrl(user)));
            ServerStatus = $"{ServerUsers.Count} user(s) loaded.";
        }
        finally { IsServerLoading = false; }
    }

    private async Task AddUserAsync()
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.CreateUserAsync(NewUserName, NewUserPassword);
            Report(result, $"User '{result.Value?.Name}' created.");
            if (result.Success) { NewUserName = string.Empty; NewUserPassword = string.Empty; await LoadUsersAsync(); }
        }
        finally { IsServerBusy = false; }
    }

    private async Task DeleteUserAsync(ServerUserRow row)
    {
        var admin = Admin;
        if (admin is null) return;
        var confirm = System.Windows.MessageBox.Show(
            $"Delete the Emby user '{row.Name}'? This cannot be undone.",
            "Confirm user deletion", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.DeleteUserAsync(row.Id);
            Report(result, $"User '{row.Name}' deleted.");
            await LoadUsersAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task ToggleAdminAsync(ServerUserRow row)
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.SetUserAdministratorAsync(row.Id, !row.IsAdmin);
            Report(result, $"Permissions updated for '{row.Name}'.");
            await LoadUsersAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task LoadProfileAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetActiveUserAsync();
            ProfileRows.Clear();
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            var user = result.Value;
            ProfileImageUrl = admin.GetUserImageUrl(user, 160);
            ProfileNameEdit = user.Name ?? string.Empty;
            ProfileSummary = $"{(user.Policy?.IsAdministrator == true ? "Administrator" : "User")} · {(user.HasPassword == true ? "password protected" : "no password")}";
            ProfileRows.Add(new("Username", user.Name ?? "—"));
            ProfileRows.Add(new("User ID", user.Id ?? "—"));
            ProfileRows.Add(new("Server", user.ServerName ?? _main.Connection.ServerInfo?.ServerName ?? "—"));
            ProfileRows.Add(new("Server ID", user.ServerId ?? _main.Connection.ServerId ?? "—"));
            ProfileRows.Add(new("Last login", user.LastLoginDate is { } login ? PresentationFormat.DateTime(login.LocalDateTime) : "Not reported"));
            ProfileRows.Add(new("Last activity", user.LastActivityDate is { } activity ? PresentationFormat.DateTime(activity.LocalDateTime) : "Not reported"));
            ProfileRows.Add(new("Administrator", (user.Policy?.IsAdministrator == true).ToString()));
            ProfileRows.Add(new("Media playback", (user.Policy?.EnableMediaPlayback == true).ToString()));
            ProfileRows.Add(new("Live TV access", (user.Policy?.EnableLiveTvAccess == true).ToString()));
            ProfileRows.Add(new("Content deletion", (user.Policy?.EnableContentDeletion == true).ToString()));
            OnPropertyChanged(nameof(ProfileImageUrl));
            OnPropertyChanged(nameof(ProfileSummary));
        }
        finally { IsServerLoading = false; }
    }

    private async Task SaveProfileNameAsync()
    {
        var admin = Admin;
        var userId = _main.Connection.Api?.UserId;
        if (admin is null || string.IsNullOrWhiteSpace(userId)) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.SaveUserNameAsync(userId, ProfileNameEdit);
            Report(result, "Account name saved.");
            if (result.Success)
            {
                await _main.Connection.SelectUserAsync(userId);
                await LoadProfileAsync();
            }
        }
        finally { IsServerBusy = false; }
    }

    private async Task LoadLibrariesAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetLibrariesAsync();
            ServerLibraries.Clear();
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            foreach (var folder in result.Value) ServerLibraries.Add(new ServerLibraryRow(folder));
            ServerStatus = $"{ServerLibraries.Count} server library(ies).";
        }
        finally { IsServerLoading = false; }
    }

    private async Task AddLibraryAsync()
    {
        var admin = Admin;
        if (admin is null) return;
        var paths = NewLibraryPath.Split(new[] { ';', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IsServerBusy = true;
        try
        {
            var result = await admin.AddLibraryAsync(
                NewLibraryName, NewLibraryType, paths, NewLibraryMetadataLanguage);
            Report(result, $"Library '{NewLibraryName}' created on the server.");
            if (result.Success) { NewLibraryName = string.Empty; NewLibraryPath = string.Empty; await LoadLibrariesAsync(); }
        }
        finally { IsServerBusy = false; }
    }

    private async Task RemoveLibraryAsync(ServerLibraryRow row)
    {
        var admin = Admin;
        if (admin is null) return;
        var confirm = System.Windows.MessageBox.Show(
            $"Remove the library '{row.Name}' from the server? Media files are not deleted, but the library and its metadata are.",
            "Confirm library removal", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;
        IsServerBusy = true;
        try
        {
            var result = await admin.RemoveLibraryAsync(row.Name);
            Report(result, $"Library '{row.Name}' removed.");
            await LoadLibrariesAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task ScanLibrariesAsync()
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerBusy = true;
        try
        {
            // Full refresh workflow: real POST Library/Refresh, scan task
            // progress polling, completion detection and storage reload.
            await _main.Storage.RefreshLibraryAsync();
            ServerStatus = _main.Storage.ScanStatusText;
            ServerError = _main.Storage.HasError ? _main.Storage.ErrorText : string.Empty;
            await LoadLibrariesAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task LoadTasksAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetTasksAsync();
            ServerTasks.Clear();
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            foreach (var task in result.Value.OrderBy(t => t.Category).ThenBy(t => t.Name))
                ServerTasks.Add(new ServerTaskRow(task));
            ServerStatus = $"{ServerTasks.Count} scheduled task(s).";
        }
        finally { IsServerLoading = false; }
    }

    private async Task RunTaskAsync(ServerTaskRow row, bool start)
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerBusy = true;
        try
        {
            var result = start ? await admin.StartTaskAsync(row.Id) : await admin.StopTaskAsync(row.Id);
            Report(result, $"Task '{row.Name}' {(start ? "started" : "stopped")}.");
            await LoadTasksAsync();
        }
        finally { IsServerBusy = false; }
    }

    private async Task LoadLogFilesAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetLogFilesAsync();
            ServerLogs.Clear();
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            foreach (var log in result.Value.OrderByDescending(l => l.DateModified)) ServerLogs.Add(new ServerLogRow(log));
            ServerStatus = $"{ServerLogs.Count} log file(s). Select one to read it.";
            if (ServerLogs.Count > 0 && SelectedLogName is null) await LoadLogAsync(ServerLogs[0]);
        }
        finally { IsServerLoading = false; }
    }

    private async Task LoadLogAsync(ServerLogRow row)
    {
        var admin = Admin;
        if (admin is null) return;
        IsServerLoading = true;
        try
        {
            var result = await admin.GetLogLinesAsync(row.Name);
            if (!result.Success || result.Value is null) { ServerError = result.Message; return; }
            SelectedLogName = row.Name;
            _logLines = result.Value;
            ApplyLogFilter();
            ServerStatus = $"{row.Name} · {result.Value.Count} lines.";
        }
        finally { IsServerLoading = false; }
    }

    private List<string> _logLines = new();

    private void ApplyLogFilter()
    {
        var filter = LogFilter?.Trim() ?? string.Empty;
        var lines = string.IsNullOrWhiteSpace(filter)
            ? _logLines
            : _logLines.Where(l => l.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        // Never surface credentials that a server log might contain.
        LogText = string.Join(Environment.NewLine, lines.Select(AppLogger.Redact));
    }

    private async Task LoadConversionsAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var result = await admin.GetSyncJobsAsync();
            if (!result.Success) { ServerError = result.Message; return; }
            ConversionsText = result.Value is { Count: > 0 }
                ? string.Join(Environment.NewLine, result.Value.Select(j =>
                    $"{j.Id} · {j.Status} · {j.Progress}%"))
                : "No conversion jobs on this server.";
        }
        finally { IsServerLoading = false; }
    }

    private string _conversionsText = "Open this section to load conversion jobs.";
    public string ConversionsText { get => _conversionsText; private set => Set(ref _conversionsText, value); }

    private async Task LoadLiveTvAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        IsServerLoading = true;
        try
        {
            var info = await admin.GetLiveTvInfoAsync();
            var tuners = await admin.GetTunerHostsAsync();
            LiveTvText = info.Success && info.Value is not null
                ? $"Live TV enabled: {info.Value.IsEnabled}. {(info.Value.EnabledUsers?.Count ?? 0)} enabled user(s). " +
                  $"Tuners: {tuners.Value?.Count ?? 0}."
                : "Live TV information is not available: " + info.Message;
        }
        finally { IsServerLoading = false; }
    }

    private string _liveTvText = "Open this section to query Live TV.";
    public string LiveTvText { get => _liveTvText; private set => Set(ref _liveTvText, value); }

    private async Task LoadPremiereAsync()
    {
        var admin = Admin;
        if (admin is null) { ServerError = "Connect to a server first."; return; }
        var dashboard = await admin.GetDashboardAsync();
        PremiereText =
            "The Emby API used by this client does not expose a verified Emby Premiere subscription record. " +
            "Nothing is assumed here." + Environment.NewLine + Environment.NewLine +
            $"Server: {dashboard.ServerName} · Emby {dashboard.Version}" + Environment.NewLine +
            $"Hardware acceleration may require Premiere: {_main.Connection.ServerInfo?.HardwareAccelerationRequiresPremiere}";
    }

    private string _premiereText = "Open this section to query Premiere information.";
    public string PremiereText { get => _premiereText; private set => Set(ref _premiereText, value); }
}
