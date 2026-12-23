using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Players;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.Core.Remote;

/// <summary>
/// Reads and validates external-player configuration for Media Remote. PotPlayer
/// is exposed as the recommended/default player; enabling the external player
/// requires the selected player's executable to be configured or detected on
/// this Windows PC, and maps to <see cref="PlaybackPreferences.UseInternalVideoPlayer"/>.
/// </summary>
public sealed class RemotePlayerSettingsService
{
    private static readonly PlayerKind[] Order =
    {
        PlayerKind.PotPlayer, PlayerKind.Vlc, PlayerKind.Mpv, PlayerKind.MpcHc, PlayerKind.Custom
    };

    private readonly SettingsManager _settings;
    private readonly AppLogger _logger;
    private readonly Func<PlayerKind, string?> _detect;

    public RemotePlayerSettingsService(SettingsManager settings, AppLogger logger,
        Func<PlayerKind, string?>? detect = null)
    {
        _settings = settings;
        _logger = logger;
        _detect = detect ?? (kind => PlayerFactory.DetectExecutable(kind));
    }

    public RemotePlayerConfiguration GetConfiguration()
    {
        var players = _settings.Current.Players;
        var selectedKind = ResolveSelectedKind(players.DefaultPlayer);
        var options = new List<RemotePlayerOption>();
        foreach (var kind in Order)
        {
            var configured = ConfiguredPath(players, kind);
            var detected = _detect(kind) ?? string.Empty;
            var configuredExists = !string.IsNullOrWhiteSpace(configured) && SafeFileExists(configured);
            var detectedExists = !string.IsNullOrWhiteSpace(detected) && SafeFileExists(detected);
            var available = configuredExists || detectedExists;
            options.Add(new RemotePlayerOption
            {
                Id = kind.ToString(),
                Name = DisplayName(kind),
                Recommended = kind == PlayerKind.PotPlayer,
                Installed = available,
                Available = available,
                Selected = kind == selectedKind,
                SupportsInstanceReuse = kind is PlayerKind.PotPlayer or PlayerKind.Vlc or PlayerKind.Mpv,
                Executable = configured,
                DetectedExecutable = detected,
                DownloadUrl = kind == PlayerKind.PotPlayer ? PlayerFactory.PotPlayerDownloadUrl : null,
                Note = NoteFor(kind)
            });
        }

        var selectedOption = options.FirstOrDefault(o => o.Id == selectedKind.ToString());
        var enabled = !_settings.Current.Playback.UseInternalVideoPlayer;
        var message = string.Empty;
        if (selectedOption is not null && !selectedOption.Available)
            message = MissingPlayerMessage(selectedKind);

        return new RemotePlayerConfiguration
        {
            Enabled = enabled,
            PreferredPlayer = selectedKind.ToString(),
            RecommendedPlayer = PlayerKind.PotPlayer.ToString(),
            RecommendedDownloadUrl = PlayerFactory.PotPlayerDownloadUrl,
            CanEnable = selectedOption?.Available == true,
            Message = message,
            Players = options
        };
    }

    public RemoteCommandResult Apply(RemotePlayerSettingsUpdate? update)
    {
        if (update is null)
            return RemoteCommandResult.Fail("BAD_REQUEST", "Player settings are required.");

        var players = _settings.Current.Players;
        var newPreferred = players.DefaultPlayer;
        if (update.PreferredPlayer is { } preferredText)
        {
            if (!TryParsePreferred(preferredText, out newPreferred))
                return RemoteCommandResult.Fail("BAD_REQUEST", "Unknown external player.");
        }

        // Work on candidate values first so a rejected update never persists
        // partial changes to settings.json.
        var candidatePaths = new Dictionary<PlayerKind, string>
        {
            [PlayerKind.PotPlayer] = update.PotPlayerExecutable is null ? players.PotPlayerExecutable : update.PotPlayerExecutable.Trim(),
            [PlayerKind.Vlc] = update.VlcExecutable is null ? players.VlcExecutable : update.VlcExecutable.Trim(),
            [PlayerKind.Mpv] = update.MpvExecutable is null ? players.MpvExecutable : update.MpvExecutable.Trim(),
            [PlayerKind.MpcHc] = update.MpcHcExecutable is null ? players.MpcHcExecutable : update.MpcHcExecutable.Trim(),
            [PlayerKind.Custom] = update.CustomExecutable is null ? players.CustomExecutable : update.CustomExecutable.Trim()
        };
        foreach (var pair in candidatePaths)
        {
            if (pair.Value.Length == 0) continue;
            if (pair.Value.Length > 520 || !SafeFileExists(pair.Value))
                return RemoteCommandResult.Fail("PLAYER_PATH_INVALID",
                    $"No player executable was found at '{pair.Value}'. Enter the full path to the player executable.");
        }

        var desiredEnabled = update.Enabled ?? !_settings.Current.Playback.UseInternalVideoPlayer;
        var selectedKind = ResolveSelectedKind(newPreferred, candidatePaths);
        if (desiredEnabled)
        {
            var configured = candidatePaths[selectedKind];
            if (string.IsNullOrWhiteSpace(configured) || !SafeFileExists(configured))
            {
                var detected = _detect(selectedKind);
                if (!string.IsNullOrWhiteSpace(detected) && SafeFileExists(detected))
                {
                    candidatePaths[selectedKind] = detected!;
                }
                else
                {
                    if (selectedKind == PlayerKind.PotPlayer)
                    {
                        return RemoteCommandResult.Fail("PLAYER_NOT_INSTALLED",
                            "PotPlayer was not found on this PC. Install PotPlayer from https://potplayer.tv/ " +
                            "or enter its executable path before enabling the external player.");
                    }
                    return RemoteCommandResult.Fail("PLAYER_NOT_INSTALLED",
                        $"{DisplayName(selectedKind)} was not found on this PC. Install it or enter its executable path " +
                        "before enabling the external player.");
                }
            }
        }

        var changed = false;
        if (players.DefaultPlayer != newPreferred)
        {
            players.DefaultPlayer = newPreferred;
            changed = true;
        }
        if (update.PotPlayerArguments is { } potArgs && players.PotPlayerArguments != potArgs.Trim())
        {
            players.PotPlayerArguments = potArgs.Trim();
            changed = true;
        }
        foreach (var pair in candidatePaths)
        {
            if (ConfiguredPath(players, pair.Key) == pair.Value) continue;
            switch (pair.Key)
            {
                case PlayerKind.PotPlayer: players.PotPlayerExecutable = pair.Value; break;
                case PlayerKind.Vlc: players.VlcExecutable = pair.Value; break;
                case PlayerKind.Mpv: players.MpvExecutable = pair.Value; break;
                case PlayerKind.MpcHc: players.MpcHcExecutable = pair.Value; break;
                case PlayerKind.Custom: players.CustomExecutable = pair.Value; break;
            }
            changed = true;
        }
        if (_settings.Current.Playback.UseInternalVideoPlayer == desiredEnabled)
        {
            _settings.Current.Playback.UseInternalVideoPlayer = !desiredEnabled;
            changed = true;
        }
        if (changed)
        {
            var save = _settings.Save();
            if (!save.Success)
            {
                _logger.Warning("Remote", "Could not persist external player settings: " + save.Error);
                return RemoteCommandResult.Fail("STORAGE_ERROR",
                    "The player settings could not be saved: " + (save.Error ?? "storage error"));
            }
            _logger.Info("Remote",
                $"External player settings updated ({(desiredEnabled ? "enabled" : "disabled")}, {selectedKind}).");
        }
        return RemoteCommandResult.Success();
    }

    private PlayerKind ResolveSelectedKind(PreferredPlayer preferred,
        IDictionary<PlayerKind, string>? pathOverrides = null)
    {
        if (preferred != PreferredPlayer.Automatic)
        {
            return preferred switch
            {
                PreferredPlayer.MpcHc => PlayerKind.MpcHc,
                PreferredPlayer.Vlc => PlayerKind.Vlc,
                PreferredPlayer.Mpv => PlayerKind.Mpv,
                PreferredPlayer.Custom => PlayerKind.Custom,
                _ => PlayerKind.PotPlayer
            };
        }

        var players = _settings.Current.Players;
        bool Available(PlayerKind kind)
        {
            var configured = pathOverrides is not null && pathOverrides.TryGetValue(kind, out var over)
                ? over
                : ConfiguredPath(players, kind);
            if (!string.IsNullOrWhiteSpace(configured) && SafeFileExists(configured)) return true;
            var detected = _detect(kind);
            return !string.IsNullOrWhiteSpace(detected) && SafeFileExists(detected);
        }
        foreach (var kind in Order)
            if (Available(kind)) return kind;
        return PlayerKind.PotPlayer;
    }

    private static bool TryParsePreferred(string? text, out PreferredPlayer preferred)
    {
        preferred = PreferredPlayer.PotPlayer;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (Enum.TryParse<PreferredPlayer>(text.Trim(), true, out var parsed) &&
            Enum.IsDefined(parsed))
        {
            preferred = parsed;
            return true;
        }
        return false;
    }

    private static string ConfiguredPath(PlayerSettings players, PlayerKind kind) => kind switch
    {
        PlayerKind.MpcHc => players.MpcHcExecutable,
        PlayerKind.Vlc => players.VlcExecutable,
        PlayerKind.Mpv => players.MpvExecutable,
        PlayerKind.PotPlayer => players.PotPlayerExecutable,
        _ => players.CustomExecutable
    };

    private static string DisplayName(PlayerKind kind) => kind switch
    {
        PlayerKind.PotPlayer => "PotPlayer",
        PlayerKind.Vlc => "VLC",
        PlayerKind.Mpv => "mpv",
        PlayerKind.MpcHc => "MPC-HC",
        _ => "Custom player"
    };

    private static string NoteFor(PlayerKind kind) => kind switch
    {
        PlayerKind.PotPlayer => "Recommended. Reuses the running PotPlayer window (/current) and replaces the current media.",
        PlayerKind.Vlc => "Reuses the running VLC window through its HTTP interface.",
        PlayerKind.Mpv => "Reuses the running mpv instance through JSON IPC.",
        PlayerKind.MpcHc => "MPC-HC is relaunched with the new item (no in-place window reuse).",
        _ => "Launch-only custom executable; relaunched with the configured arguments."
    };

    private static string MissingPlayerMessage(PlayerKind kind) => kind == PlayerKind.PotPlayer
        ? "PotPlayer is not installed on this PC. Install PotPlayer from https://potplayer.tv/ or enter its executable path before enabling the external player."
        : $"{DisplayName(kind)} was not found on this PC. Install it or enter its executable path before enabling the external player.";

    private static bool SafeFileExists(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && File.Exists(path); }
        catch { return false; }
    }
}
