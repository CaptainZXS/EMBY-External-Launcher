using System.Text.Json.Serialization;

namespace EmbyLauncher.Core.Models;

public enum AuthMethod
{
    ApiKey,
    UserPassword,
    AccessToken
}

public enum PreferredPlayer
{
    Automatic,
    MpcHc,
    Vlc,
    Mpv,
    Custom,
    PotPlayer
}

public enum PlaybackMode
{
    Auto,
    DirectFile,
    HttpStream
}

/// <summary>
/// Lifecycle state of a saved connection. Authentication and reachability are
/// deliberately separate: an offline server is not an authentication failure.
/// </summary>
public enum ConnectionStatus
{
    Unknown,
    Disconnected,
    Connecting,
    Connected,
    AuthenticationRequired,
    InvalidCredentials,
    ServerUnreachable,
    ConnectionError,
    /// <summary>The address answered, but it did not identify as an Emby Server.</summary>
    NotEmbyServer,
    /// <summary>The HTTPS/TLS handshake or certificate validation failed.</summary>
    TlsError,
    /// <summary>The server refused the credential/user (403).</summary>
    NotAuthorized,
    /// <summary>The endpoint belongs to a different Emby server than the saved connection.</summary>
    ServerIdentityMismatch
}

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New server";
    /// <summary>Full base URL: scheme://host:port with optional path prefix (e.g. /emby).</summary>
    public string Url { get; set; } = string.Empty;
    public AuthMethod AuthMethod { get; set; } = AuthMethod.UserPassword;

    // ---- account identity (never secrets) ----
    public string? Username { get; set; }
    public string? UserId { get; set; }
    public string? UserDisplayName { get; set; }

    // ---- server identity, remembered across restarts ----
    public string? ServerId { get; set; }
    public string? ServerName { get; set; }
    public string? ServerVersion { get; set; }
    public int? LibraryCount { get; set; }

    // ---- Emby Connect linkage (non-secret identifiers/addresses) ----
    public bool IsEmbyConnect { get; set; }
    /// <summary>Identifies the saved profile that connects to this app's standalone local server.</summary>
    public bool IsLocalServer { get; set; }
    public string? ConnectServerId { get; set; }
    public string? ConnectUserId { get; set; }
    public string? ConnectUserName { get; set; }
    public string? LocalAddress { get; set; }
    public string? RemoteAddress { get; set; }

    // ---- connection state / preferences ----
    /// <summary>Stable per-profile Emby client device identity (unique per saved profile).</summary>
    public string DeviceId { get; set; } = "E2EL-" + Guid.NewGuid().ToString("N");
    public bool AllowInsecureHttp { get; set; }
    public bool IsDefault { get; set; }
    public bool RememberCredentials { get; set; } = true;
    public PreferredPlayer? PreferredPlayer { get; set; }
    public DateTime? LastConnected { get; set; }
    public DateTime? LastAttempt { get; set; }
    public ConnectionStatus LastStatus { get; set; } = ConnectionStatus.Unknown;
    public string? LastStatusMessage { get; set; }

    /// <summary>Runtime-only marker for a wizard/auth attempt not yet committed.</summary>
    [JsonIgnore]
    public bool IsPending { get; set; }
}

public sealed class PathMapping
{
    public string ServerPrefix { get; set; } = string.Empty;
    public string ClientPrefix { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class PlayerSettings
{
    /// <summary>PotPlayer is the recommended/preferred external player.</summary>
    public PreferredPlayer DefaultPlayer { get; set; } = PreferredPlayer.PotPlayer;

    /// <summary>PotPlayer (recommended). Manual override for automatic detection.</summary>
    public string PotPlayerExecutable { get; set; } = string.Empty;
    /// <summary>Optional launch template; {url}/{path} = media, {start} = resume seconds.</summary>
    public string PotPlayerArguments { get; set; } = string.Empty;

    public string MpcHcExecutable { get; set; } = string.Empty;
    public string MpcHcArguments { get; set; } = "/play /fullscreen /start {s} /close";
    public int MpcHcWebPort { get; set; } = 13579;
    public int MpcHcWebTimeoutMs { get; set; } = 2000;

    public string VlcExecutable { get; set; } = string.Empty;
    public string VlcArguments { get; set; } = "--no-qt-privacy-ask --no-qt-updates-notif";
    public int VlcHttpPort { get; set; } = 8080;
    /// <summary>Runtime value loaded from the DPAPI credential store; never serialized to settings.json.</summary>
    [JsonIgnore]
    public string VlcHttpPassword { get; set; } = string.Empty;

    public string MpvExecutable { get; set; } = string.Empty;
    public string MpvArguments { get; set; } = "--force-window=yes";
    public string MpvIpcPipe { get; set; } = @"\\.\pipe\emby-launcher-mpv";

    public string CustomExecutable { get; set; } = string.Empty;
    public string CustomArguments { get; set; } = "{path}";

    public PlaybackMode PlaybackMode { get; set; } = PlaybackMode.Auto;
    public bool MonitorPlayback { get; set; } = true;
}

public sealed class AppSettings
{
    public const int CurrentSettingsSchemaVersion = 4;

    /// <summary>Local configuration schema version. Distinct from app and database versions.</summary>
    public string Version { get; set; } = CurrentSettingsSchemaVersion.ToString();
    public string? ActiveProfileId { get; set; }
    public List<ServerProfile> Profiles { get; set; } = new();
    public PlayerSettings Players { get; set; } = new();
    public List<PathMapping> PathMappings { get; set; } = new();
    public int ProgressIntervalSeconds { get; set; } = 10;
    public int ReconnectIntervalSeconds { get; set; } = 10;
    public int HttpTimeoutSeconds { get; set; } = 20;
    public bool RememberCredentials { get; set; } = true;
    public bool MinimizeToTray { get; set; } = false;
    public PerformanceSettings Performance { get; set; } = new();

    // ---- local application preferences (persisted in settings.json) ----
    public GeneralSettings General { get; set; } = new();
    public DisplaySettings Display { get; set; } = new();
    public HomeScreenSettings HomeScreen { get; set; } = new();
    public PlaybackPreferences Playback { get; set; } = new();
    public SubtitlePreferences Subtitles { get; set; } = new();
    public NotificationPreferences Notifications { get; set; } = new();
    public KeyboardSettings Keyboard { get; set; } = new();
    public RemoteSettings Remote { get; set; } = new();
    public PictureInPictureSettings PictureInPicture { get; set; } = new();
    public WindowSettings Window { get; set; } = new();

    // Local, per-Emby-user and per-server personalization scopes. Global
    // settings remain in the sections above; these dictionaries prevent one
    // account's home/playback/subtitle preferences from leaking into another.
    public Dictionary<string, UserPreferenceScope> UserPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ServerPreferenceScope> ServerPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LastActiveUserScopeKey { get; set; }
    public string? LastActiveServerScopeKey { get; set; }
}

public sealed class WindowSettings
{
    public bool IsMaximized { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
}

/// <summary>Personalization data owned by one Emby server/user identity.</summary>
public sealed class UserPreferenceScope
{
    public HomeScreenSettings HomeScreen { get; set; } = new();
    public PlaybackPreferences Playback { get; set; } = new();
    public SubtitlePreferences Subtitles { get; set; } = new();
    public StoragePagePreferences Storage { get; set; } = new();
    public LibraryBrowsingPreferences Library { get; set; } = new();
}

/// <summary>
/// Persisted Library browsing preferences (filters, server sort and the
/// Sequential / Random / Date Edited playback order). Scoped to one Emby
/// user/server so the selected ordering and filters survive navigation and
/// application restarts.
/// </summary>
public sealed class LibraryBrowsingPreferences
{
    public string FilterType { get; set; } = "All";
    public string PlayedFilter { get; set; } = "All";
    public string Genre { get; set; } = string.Empty;
    public string Year { get; set; } = string.Empty;
    public string SortBy { get; set; } = "DateCreated";
    public string SortOrder { get; set; } = "Ascending";
    /// <summary>"Sequential" (original order), "Random" or "Date Edited".</summary>
    public string PlaybackSort { get; set; } = "Sequential";
}

/// <summary>
/// Persisted Storage page preferences (filters, sorting and expansion),
/// scoped to one Emby user and server. Storage data itself is a derived cache
/// under the metadata cache directory and is never authoritative.
/// </summary>
public sealed class StoragePagePreferences
{
    public string Resolution { get; set; } = "All";
    public string MediaType { get; set; } = "All";
    public string LibraryId { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public string MinSizeMb { get; set; } = string.Empty;
    public string MaxSizeMb { get; set; } = string.Empty;
    public string MinRuntimeMinutes { get; set; } = string.Empty;
    public string MaxRuntimeMinutes { get; set; } = string.Empty;
    public string SearchText { get; set; } = string.Empty;
    public string SortBy { get; set; } = "Size";
    public bool SortDescending { get; set; } = true;
    public List<string> ExpandedFolders { get; set; } = new();
}

/// <summary>Personalization data owned by one Emby server identity.</summary>
public sealed class ServerPreferenceScope
{
    public List<PathMapping> PathMappings { get; set; } = new();
}

/// <summary>Persisted settings for the in-process Emby Remote LAN server.</summary>
public sealed class RemoteSettings
{
    /// <summary>When true the remote server starts automatically with the launcher.</summary>
    public bool Enabled { get; set; } = false;
    public int Port { get; set; } = 8765;
    /// <summary>Safe default: loopback only until the user explicitly enables LAN access.</summary>
    public string BindAddress { get; set; } = "127.0.0.1";
    public bool LanAccessEnabled { get; set; } = false;
    /// <summary>LAN access requires TLS; loopback remains available for local clients.</summary>
    public bool UseTls { get; set; } = true;
    public bool AllowLegacyPinAuth { get; set; } = true;
    /// <summary>Per-install pairing secret loaded from DPAPI; never serialized to settings.json.</summary>
    [JsonIgnore]
    public string Pin { get; set; } = string.Empty;
    /// <summary>Stable non-secret service instance id used for LAN discovery dedupe.</summary>
    public string InstanceId { get; set; } = Guid.NewGuid().ToString("N");
    public bool DiscoveryEnabled { get; set; } = true;

    // Logical remote action id -> canonical key gesture (for example "Ctrl+Shift+F").
    // An empty string explicitly unbinds that action. Missing entries use the
    // defaults from RemoteCommands.
    public Dictionary<string, string> KeyBindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Tunables for large libraries. Every value is persisted and applied.</summary>
public sealed class PerformanceSettings
{
    public int HomeCacheSeconds { get; set; } = 30;
    public int LibraryPageSize { get; set; } = 60;
    public int ConcurrentImageRequests { get; set; } = 6;
    public int PosterRequestWidth { get; set; } = 300;
    public int BackdropRequestWidth { get; set; } = 1280;
    public bool BackgroundRefresh { get; set; } = true;
    public int ImageCacheLimitMb { get; set; } = 512;
}

public enum ThemeMode { Dark, Light, System }

/// <summary>Picture-in-Picture topmost ("pin") behavior.</summary>
public enum PipPinMode
{
    /// <summary>Keep the PiP window above other windows at all times.</summary>
    Always,
    /// <summary>Never force the PiP window above other windows.</summary>
    Never,
    /// <summary>Stay above other windows while playing; release when paused or stopped.</summary>
    WhilePlaying
}

public sealed class PictureInPictureSettings
{
    public PipPinMode PinMode { get; set; } = PipPinMode.Always;
}

public sealed class GeneralSettings
{
    public string Language { get; set; } = "en-US";
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string DefaultLandingPage { get; set; } = "Home";
    public string DateFormat { get; set; } = "yyyy-MM-dd";
    public string TimeFormat { get; set; } = "HH:mm";
    public bool ShowItemCounts { get; set; } = true;
    public bool ConfirmBeforeExit { get; set; } = false;
    /// <summary>Preferred state of the navigation sidebar (true = icon-only).</summary>
    public bool SidebarCollapsed { get; set; } = false;
    /// <summary>Device name of the monitor last used in fullscreen, when available.</summary>
    public string? PreferredMonitorDevice { get; set; }
}

public sealed class DisplaySettings
{
    public double PosterWidth { get; set; } = 164;
    public int GridDensity { get; set; } = 1; // 1 = comfortable, 2 = dense
    public bool ShowMetadata { get; set; } = true;
    public bool AnimationsEnabled { get; set; } = true;
    public bool ListViewByDefault { get; set; } = false;

    // Homepage artwork sizing. Presets update HomeArtworkWidth; the slider can
    // fine-tune it. Both are applied immediately by the dashboard.
    public string HomeArtworkSize { get; set; } = "Medium";
    public double HomeArtworkWidth { get; set; } = 220;

    // One-time local layout revision used to migrate the old compact artwork
    // sizes to the content-first defaults (0 = legacy settings).
    public int LayoutRevision { get; set; } = 0;

    // Library artwork density (1 = one large 16:9 artwork per row;
    // 10 = dense multi-column grid). The Library page derives tile width,
    // height, columns and visible rows from this value and the viewport.
    // 0 means the setting has not been saved yet, so the legacy artwork-size
    // fields below are migrated to an equivalent density once.
    public double LibraryDensity { get; set; } = 0;

    // Legacy Library artwork-size fields. Kept only so existing settings.json
    // files migrate cleanly; runtime layout uses LibraryDensity exclusively.
    public string LibraryArtworkSize { get; set; } = "Medium";
    public double LibraryArtworkWidth { get; set; } = 256;

    public const double LibraryDensityMinimum = 1;
    public const double LibraryDensityMaximum = 10;
    // Content-first default: larger 16:9 artwork tiles while still adapting
    // the number of columns to the available window width.
    public const double DefaultLibraryDensity = 5;

    /// <summary>
    /// Returns the persisted Library density, migrating the older fixed-width /
    /// preset artwork setting when no density has been stored yet.
    /// </summary>
    public double ResolveLibraryDensity()
    {
        if (LibraryDensity > 0)
            return Math.Clamp(LibraryDensity, LibraryDensityMinimum, LibraryDensityMaximum);

        var preset = LibraryArtworkSize?.Trim().ToLowerInvariant();
        var migrated = preset switch
        {
            "small" => 7d,
            "medium" => DefaultLibraryDensity,
            "large" => 4d,
            "extralarge" => 3d,
            _ => LibraryArtworkWidth switch
            {
                >= 420 => 2d,
                >= 360 => 3d,
                >= 288 => 4d,
                >= 240 => 5d,
                >= 208 => 6d,
                >= 184 => 7d,
                >= 160 => 9d,
                _ => DefaultLibraryDensity
            }
        };
        return Math.Clamp(migrated, LibraryDensityMinimum, LibraryDensityMaximum);
    }
}

public sealed class HomeScreenSettings
{
    public bool ShowLibraries { get; set; } = true;
    public bool ShowContinueWatching { get; set; } = true;
    public bool ShowNextUp { get; set; } = true;
    public bool ShowRecentlyAdded { get; set; } = true;
    public bool ShowFavorites { get; set; } = true;
    public bool ShowRecommended { get; set; } = false;
    public int ItemLimit { get; set; } = 12;
    public string DefaultSort { get; set; } = "DateCreated";
    public List<string> SectionOrder { get; set; } = new() { "Libraries", "ContinueWatching", "NextUp", "RecentlyAdded", "Favorites", "Recommended" };
    public List<string> HiddenLibraryIds { get; set; } = new();
}

public enum RepeatMode { None, One, All }

public sealed class PlaybackPreferences
{
    /// <summary>Use the in-app LibVLC engine for video instead of an external process.</summary>
    public bool UseInternalVideoPlayer { get; set; } = true;
    /// <summary>Use the in-app LibVLC engine for music.</summary>
    public bool UseInternalAudioPlayer { get; set; } = true;
    public float DefaultVolume { get; set; } = 0.8f;
    public bool Shuffle { get; set; }
    public RepeatMode Repeat { get; set; } = RepeatMode.None;
    public bool ContinueAudioWhileNavigating { get; set; } = true;
    public bool ShowMiniPlayer { get; set; } = true;
    /// <summary>Hardware decoding where supported by the playback engine.</summary>
    public bool HardwareAcceleration { get; set; } = true;
    /// <summary>Preferred audio/subtitle language codes (ISO 639-2/3 where possible).</summary>
    public string InternalAudioLanguage { get; set; } = "auto";
    public string InternalSubtitleLanguage { get; set; } = "auto";
    public bool ShowPlayerControlsInfo { get; set; } = true;

    public bool ResumePlayback { get; set; } = true;
    public bool RememberPosition { get; set; } = true;
    public bool ConfirmBeforePlay { get; set; } = false;
    public bool SyncProgress { get; set; } = true;
    /// <summary>Preserve the current playback percentage when switching videos (Timeline Sync).</summary>
    public bool TimelineSync { get; set; } = true;
    /// <summary>Mouse-wheel over the video switches to the previous/next video.</summary>
    public bool WheelNavigationEnabled { get; set; } = true;
    /// <summary>"UpPrevious" (wheel up = previous, wheel down = next) or "UpNext".</summary>
    public string WheelDirection { get; set; } = "UpPrevious";
    /// <summary>Number of wheel notches required before switching videos (1-5).</summary>
    public int WheelSensitivity { get; set; } = 1;
    /// <summary>Configurable keyboard video navigation inside the internal player.</summary>
    public bool PlayerKeyboardNavigationEnabled { get; set; } = true;
    /// <summary>Key gesture that opens the previous video (for example "Ctrl+Left").</summary>
    public string PreviousVideoShortcut { get; set; } = "Ctrl+Left";
    /// <summary>Key gesture that opens the next video (for example "Ctrl+Right").</summary>
    public string NextVideoShortcut { get; set; } = "Ctrl+Right";
    public string PreferredQuality { get; set; } = "Auto";
    public bool PreferDirectPlay { get; set; } = true;
    public string AudioLanguage { get; set; } = "auto";
    public string SubtitleLanguage { get; set; } = "auto";
}

public sealed class SubtitlePreferences
{
    public string Language { get; set; } = "auto";
    public int FontSize { get; set; } = 18;
    public string FontFamily { get; set; } = "Segoe UI";
    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Background { get; set; } = "#80000000";
    public string Position { get; set; } = "Bottom";
    public bool PreferForced { get; set; } = false;
    public string SourcePreference { get; set; } = "Embedded";
}

public sealed class NotificationPreferences
{
    public bool ConnectionNotifications { get; set; } = true;
    public bool PlaybackNotifications { get; set; } = true;
    public bool ServerStatusNotifications { get; set; } = true;
    public bool DesktopNotifications { get; set; } = false;
}

public sealed class KeyboardShortcut
{
    public string Action { get; set; } = string.Empty;
    public string Gesture { get; set; } = string.Empty;
}

public sealed class KeyboardSettings
{
    public List<KeyboardShortcut> Shortcuts { get; set; } = new()
    {
        new() { Action = "Play / Pause", Gesture = "Space" },
        new() { Action = "Focus search", Gesture = "Ctrl+F" },
        new() { Action = "Go home", Gesture = "Ctrl+H" },
        new() { Action = "Go to libraries", Gesture = "Ctrl+L" },
        new() { Action = "Open settings", Gesture = "Ctrl+," },
        new() { Action = "Back", Gesture = "Alt+Left" }
    };
    public bool RemoteControlEnabled { get; set; } = true;
}

/// <summary>Credentials kept in a separate DPAPI-encrypted store, keyed by profile id.</summary>
public sealed class CredentialBundle
{
    public string ProfileId { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public string? Password { get; set; }
    public string? AccessToken { get; set; }

    // ---- Emby Connect linkage (secrets; stored only in the DPAPI bundle) ----
    public string? ConnectAccessToken { get; set; }
    public string? ConnectUserId { get; set; }
    public string? ConnectExchangeToken { get; set; }
    public string? ConnectServerId { get; set; }
    public string? ConnectUserName { get; set; }

    // ---- application/remote launcher secrets (stored only in DPAPI) ----
    public string? VlcHttpPassword { get; set; }
    public string? RemotePin { get; set; }
}
