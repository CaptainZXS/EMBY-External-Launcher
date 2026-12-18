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

public sealed class ServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New server";
    /// <summary>Full base URL: scheme://host:port with optional path prefix (e.g. /emby).</summary>
    public string Url { get; set; } = string.Empty;
    public AuthMethod AuthMethod { get; set; } = AuthMethod.UserPassword;
    public string? Username { get; set; }
    public string? UserId { get; set; }
    public string DeviceId { get; set; } = "E2EL-" + Environment.MachineName;
    public bool AllowInsecureHttp { get; set; }
    public DateTime? LastConnected { get; set; }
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
}

/// <summary>Credentials kept in a separate DPAPI-encrypted store, keyed by profile id.</summary>
public sealed class CredentialBundle
{
    public string ProfileId { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public string? Password { get; set; }
    public string? AccessToken { get; set; }
}
