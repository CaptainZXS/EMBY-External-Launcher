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
    Custom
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
    NotAuthorized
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
    public string? ConnectServerId { get; set; }
    public string? ConnectUserId { get; set; }
    public string? ConnectUserName { get; set; }
    public string? LocalAddress { get; set; }
    public string? RemoteAddress { get; set; }

    // ---- connection state / preferences ----
    public string DeviceId { get; set; } = "E2EL-" + Environment.MachineName;
    public bool AllowInsecureHttp { get; set; }
    public bool IsDefault { get; set; }
    public bool RememberCredentials { get; set; } = true;
    public PreferredPlayer? PreferredPlayer { get; set; }
    public DateTime? LastConnected { get; set; }
    public DateTime? LastAttempt { get; set; }
    public ConnectionStatus LastStatus { get; set; } = ConnectionStatus.Unknown;
    public string? LastStatusMessage { get; set; }
}

public sealed class PathMapping
{
    public string ServerPrefix { get; set; } = string.Empty;
    public string ClientPrefix { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class PlayerSettings
{
    public PreferredPlayer DefaultPlayer { get; set; } = PreferredPlayer.Automatic;

    public string MpcHcExecutable { get; set; } = string.Empty;
    public string MpcHcArguments { get; set; } = "/play /fullscreen /start {s} /close";
    public int MpcHcWebPort { get; set; } = 13579;
    public int MpcHcWebTimeoutMs { get; set; } = 2000;

    public string VlcExecutable { get; set; } = string.Empty;
    public string VlcArguments { get; set; } = "--no-qt-privacy-ask --no-qt-updates-notif";
    public int VlcHttpPort { get; set; } = 8080;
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
    public string Version { get; set; } = "1";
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

public sealed class GeneralSettings
{
    public string Language { get; set; } = "en-US";
    public ThemeMode Theme { get; set; } = ThemeMode.Dark;
    public string DefaultLandingPage { get; set; } = "Home";
    public string DateFormat { get; set; } = "yyyy-MM-dd";
    public string TimeFormat { get; set; } = "HH:mm";
    public bool ShowItemCounts { get; set; } = true;
    public bool ConfirmBeforeExit { get; set; } = false;
}

public sealed class DisplaySettings
{
    public double PosterWidth { get; set; } = 164;
    public int GridDensity { get; set; } = 1; // 1 = comfortable, 2 = dense
    public bool ShowMetadata { get; set; } = true;
    public bool AnimationsEnabled { get; set; } = true;
    public bool ListViewByDefault { get; set; } = false;
}

public sealed class HomeScreenSettings
{
    public bool ShowLibraries { get; set; } = true;
    public bool ShowContinueWatching { get; set; } = true;
    public bool ShowRecentlyAdded { get; set; } = true;
    public bool ShowFavorites { get; set; } = true;
    public bool ShowRecommended { get; set; } = false;
    public int ItemLimit { get; set; } = 12;
    public string DefaultSort { get; set; } = "DateCreated";
    public List<string> SectionOrder { get; set; } = new() { "Libraries", "ContinueWatching", "RecentlyAdded", "Favorites", "Recommended" };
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
}
