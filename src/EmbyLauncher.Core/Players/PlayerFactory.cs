using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

public static class PlayerFactory
{
    public static IPlayerAdapter Create(PreferredPlayer kind, PlayerSettings settings) => kind switch
    {
        PreferredPlayer.MpcHc => new MpcHcAdapter(settings),
        PreferredPlayer.Vlc => new VlcAdapter(settings),
        PreferredPlayer.Mpv => new MpvAdapter(settings),
        PreferredPlayer.Custom => new CustomPlayerAdapter(settings),
        _ => new MpcHcAdapter(settings)
    };

    public static IPlayerAdapter Create(PlayerKind kind, PlayerSettings settings) => kind switch
    {
        PlayerKind.MpcHc => new MpcHcAdapter(settings),
        PlayerKind.Vlc => new VlcAdapter(settings),
        PlayerKind.Mpv => new MpvAdapter(settings),
        _ => new CustomPlayerAdapter(settings)
    };

    /// <summary>Best-effort detection of installed players; manual override always wins.</summary>
    public static string? DetectExecutable(PlayerKind kind)
    {
        var candidates = kind switch
        {
            PlayerKind.MpcHc => new[]
            {
                @"C:\Program Files\MPC-HC\mpc-hc.exe",
                @"C:\Program Files (x86)\MPC-HC\mpc-hc.exe",
                @"C:\Program Files\MPC-HC 2\mpc-hc.exe",
                @"C:\Program Files\MPC-HC 2.0.0\mpc-hc.exe"
            },
            PlayerKind.Vlc => new[]
            {
                @"C:\Program Files\VideoLAN\VLC\vlc.exe",
                @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe"
            },
            PlayerKind.Mpv => new[]
            {
                @"C:\Program Files\mpv\mpv.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mpv", "mpv.exe")
            },
            _ => Array.Empty<string>()
        };

        var found = candidates.FirstOrDefault(File.Exists);
        if (found is not null) return found;

        var exeName = kind switch
        {
            PlayerKind.MpcHc => "mpc-hc.exe",
            PlayerKind.Vlc => "vlc.exe",
            PlayerKind.Mpv => "mpv.exe",
            _ => string.Empty
        };
        if (string.IsNullOrWhiteSpace(exeName)) return null;

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            try
            {
                var full = Path.Combine(directory.Trim('"'), exeName);
                if (File.Exists(full)) return full;
            }
            catch { /* ignore malformed PATH entries */ }
        }
        return null;
    }

    public static string DisplayName(PlayerKind kind) => kind switch
    {
        PlayerKind.MpcHc => "MPC-HC (web interface)",
        PlayerKind.Vlc => "VLC (HTTP interface)",
        PlayerKind.Mpv => "mpv (JSON IPC)",
        _ => "Custom player"
    };
}
