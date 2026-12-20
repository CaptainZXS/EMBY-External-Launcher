using EmbyLauncher.Core.Models;
using Microsoft.Win32;

namespace EmbyLauncher.Core.Players;

public static class PlayerFactory
{
    public const PreferredPlayer RecommendedPreferredPlayer = PreferredPlayer.PotPlayer;
    public const string PotPlayerDownloadUrl = "https://potplayer.tv/";

    public static IPlayerAdapter Create(PreferredPlayer kind, PlayerSettings settings) => kind switch
    {
        PreferredPlayer.MpcHc => new MpcHcAdapter(settings),
        PreferredPlayer.Vlc => new VlcAdapter(settings),
        PreferredPlayer.Mpv => new MpvAdapter(settings),
        PreferredPlayer.PotPlayer => new PotPlayerAdapter(settings),
        PreferredPlayer.Custom => new CustomPlayerAdapter(settings),
        _ => new PotPlayerAdapter(settings)
    };

    public static IPlayerAdapter Create(PlayerKind kind, PlayerSettings settings) => kind switch
    {
        PlayerKind.MpcHc => new MpcHcAdapter(settings),
        PlayerKind.Vlc => new VlcAdapter(settings),
        PlayerKind.Mpv => new MpvAdapter(settings),
        PlayerKind.PotPlayer => new PotPlayerAdapter(settings),
        _ => new CustomPlayerAdapter(settings)
    };

    /// <summary>Best-effort detection of installed players; manual override always wins.</summary>
    public static string? DetectExecutable(PlayerKind kind, IEnumerable<string>? additionalCandidates = null)
    {
        var candidates = new List<string>();
        if (additionalCandidates is not null)
            candidates.AddRange(additionalCandidates.Where(c => !string.IsNullOrWhiteSpace(c)));
        candidates.AddRange(DefaultCandidates(kind));
        if (kind == PlayerKind.PotPlayer)
            candidates.AddRange(DetectPotPlayerRegistry());

        var found = candidates.Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(SafeFileExists);
        if (found is not null) return found;

        var exeNames = kind switch
        {
            PlayerKind.MpcHc => new[] { "mpc-hc.exe" },
            PlayerKind.Vlc => new[] { "vlc.exe" },
            PlayerKind.Mpv => new[] { "mpv.exe" },
            PlayerKind.PotPlayer => new[] { "PotPlayerMini64.exe", "PotPlayerMini.exe" },
            _ => Array.Empty<string>()
        };
        if (exeNames.Length == 0) return null;

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'))
        {
            if (string.IsNullOrWhiteSpace(directory)) continue;
            foreach (var exeName in exeNames)
            {
                try
                {
                    var full = Path.Combine(directory.Trim('"'), exeName);
                    if (File.Exists(full)) return full;
                }
                catch { /* ignore malformed PATH entries */ }
            }
        }
        return null;
    }

    private static IEnumerable<string> DefaultCandidates(PlayerKind kind)
    {
        switch (kind)
        {
            case PlayerKind.MpcHc:
                return new[]
                {
                    @"C:\Program Files\MPC-HC\mpc-hc.exe",
                    @"C:\Program Files (x86)\MPC-HC\mpc-hc.exe",
                    @"C:\Program Files\MPC-HC 2\mpc-hc.exe",
                    @"C:\Program Files\MPC-HC 2.0.0\mpc-hc.exe"
                };
            case PlayerKind.Vlc:
                return new[]
                {
                    @"C:\Program Files\VideoLAN\VLC\vlc.exe",
                    @"C:\Program Files (x86)\VideoLAN\VLC\vlc.exe"
                };
            case PlayerKind.Mpv:
                return new[]
                {
                    @"C:\Program Files\mpv\mpv.exe",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mpv", "mpv.exe")
                };
            case PlayerKind.PotPlayer:
                return PotPlayerCandidates();
            default:
                return Array.Empty<string>();
        }
    }

    /// <summary>Common PotPlayer install locations (64-bit and 32-bit).</summary>
    public static IEnumerable<string> PotPlayerCandidates()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("ProgramW6432"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)))
        {
            foreach (var relative in new[]
                     {
                         @"DAUM\PotPlayer",
                         @"PotPlayer",
                         @"Programs\DAUM\PotPlayer"
                     })
            {
                foreach (var exe in new[] { "PotPlayerMini64.exe", "PotPlayerMini.exe" })
                {
                    var path = Path.Combine(root!, relative, exe);
                    if (seen.Add(path)) yield return path;
                }
            }
        }
    }

    private static IEnumerable<string> DetectPotPlayerRegistry()
    {
        var results = new List<string>();
        var subKeys = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini64.exe",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini64.exe",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini.exe",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini.exe"
        };
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var subKey in subKeys)
            {
                try
                {
                    using var key = hive.OpenSubKey(subKey);
                    if (key?.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                    {
                        var cleaned = value.Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(cleaned)) results.Add(cleaned);
                    }
                }
                catch { /* registry is best effort */ }
            }
        }
        return results;
    }

    private static bool SafeFileExists(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path); }
        catch { return false; }
    }

    public static string DisplayName(PlayerKind kind) => kind switch
    {
        PlayerKind.MpcHc => "MPC-HC (web interface)",
        PlayerKind.Vlc => "VLC (HTTP interface)",
        PlayerKind.Mpv => "mpv (JSON IPC)",
        PlayerKind.PotPlayer => "PotPlayer (recommended)",
        _ => "Custom player"
    };
}
