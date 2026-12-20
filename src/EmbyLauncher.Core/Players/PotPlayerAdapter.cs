using System.Diagnostics;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

/// <summary>
/// PotPlayer (recommended external player). PotPlayer has no local HTTP/IPC
/// control interface; it is driven by its documented command line:
///   PotPlayerMini64.exe "content" [/switch]
/// /current plays the new content inside an existing instance and replaces the
/// current playback (single-window reuse); /seek starts at a position.
/// The official command line reference is shipped as CmdLine64.txt in the
/// PotPlayer installation folder; see https://potplayer.tv/ for downloads.
/// </summary>
public sealed class PotPlayerAdapter : ProcessPlayerBase
{
    public const string OfficialDownloadUrl = "https://potplayer.tv/";
    private const long TicksPerSecond = 10_000_000L;
    private readonly PlayerSettings _settings;

    public override PlayerKind Kind => PlayerKind.PotPlayer;
    public override bool CanControl => false;
    public override bool CanSeek => false;
    public override bool SupportsInstanceReuse => true;

    public PotPlayerAdapter(PlayerSettings settings) => _settings = settings;

    public override Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default)
    {
        var executable = ResolveExecutable();
        var args = BuildArguments(_settings, media, startTicks, reuseExisting: false);
        return Task.FromResult(Launch(executable, args));
    }

    public override async Task<bool> ReplaceAsync(string media, long startTicks, CancellationToken ct = default)
    {
        if (!IsRunning) return await PlayAsync(media, startTicks, ct).ConfigureAwait(false);
        string executable;
        try { executable = ResolveExecutable(); }
        catch { return await base.ReplaceAsync(media, startTicks, ct).ConfigureAwait(false); }

        // /current targets the existing PotPlayer instance and replaces its
        // current media, so the original tracked process stays alive and no
        // duplicate window is opened. The new launcher process hands the
        // request over and may exit immediately.
        var args = BuildArguments(_settings, media, startTicks, reuseExisting: true);
        if (LaunchHandoff(executable, args)) return true;
        return await base.ReplaceAsync(media, startTicks, ct).ConfigureAwait(false);
    }

    public static List<string> BuildArguments(PlayerSettings settings, string media, long startTicks, bool reuseExisting)
    {
        var template = settings.PotPlayerArguments ?? string.Empty;
        var mediaSeconds = (startTicks / TicksPerSecond).ToString();
        var hasMediaPlaceholder = template.Contains("{url}", StringComparison.OrdinalIgnoreCase) ||
                                  template.Contains("{path}", StringComparison.OrdinalIgnoreCase);
        var args = SplitArguments(template);
        for (var i = 0; i < args.Count; i++)
        {
            args[i] = args[i]
                .Replace("{url}", media, StringComparison.OrdinalIgnoreCase)
                .Replace("{path}", media, StringComparison.OrdinalIgnoreCase)
                .Replace("{start}", mediaSeconds, StringComparison.OrdinalIgnoreCase);
        }
        if (!hasMediaPlaceholder) args.Insert(0, media);

        // When reusing an existing PotPlayer instance, never force /new and
        // explicitly ask the running instance to play the new content.
        if (reuseExisting)
        {
            args.RemoveAll(a => string.Equals(a, "/new", StringComparison.OrdinalIgnoreCase));
            if (!args.Any(a => string.Equals(a, "/current", StringComparison.OrdinalIgnoreCase)))
                args.Add("/current");
        }
        if (startTicks > 5_000_000L &&
            !args.Any(a => a.StartsWith("/seek=", StringComparison.OrdinalIgnoreCase)) &&
            !template.Contains("{start}", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("/seek=" + mediaSeconds);
        }
        return args;
    }

    private string ResolveExecutable()
    {
        var configured = _settings.PotPlayerExecutable;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured)) return configured;
            throw new InvalidOperationException(
                $"PotPlayer was not found at '{configured}'. Install PotPlayer from {OfficialDownloadUrl} or update the executable path in External Player settings.");
        }
        var detected = PlayerFactory.DetectExecutable(PlayerKind.PotPlayer);
        if (!string.IsNullOrWhiteSpace(detected)) return detected!;
        throw new InvalidOperationException(
            $"PotPlayer was not found on this PC. Install PotPlayer from {OfficialDownloadUrl} and set its executable path in External Player settings.");
    }

    private static bool LaunchHandoff(string executable, IEnumerable<string> arguments)
    {
        try
        {
            if (!File.Exists(executable)) return false;
            var psi = new ProcessStartInfo { FileName = executable, UseShellExecute = false };
            foreach (var arg in arguments)
                if (!string.IsNullOrWhiteSpace(arg)) psi.ArgumentList.Add(arg);
            var process = Process.Start(psi);
            if (process is null) return false;
            // Not tracked: the handoff process forwards /current to the existing
            // window and may exit; the original player process remains tracked.
            try { process.Dispose(); } catch { /* ignore */ }
            return true;
        }
        catch { return false; }
    }

    public override Task<bool> PauseAsync(CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> UnpauseAsync(CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> StopAsync(CancellationToken ct = default)
    {
        CloseMainWindow();
        return Task.FromResult(true);
    }
    public override Task<bool> SeekAsync(long ticks, CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> SetVolumeAsync(int level, CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> VolumeUpAsync(CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> VolumeDownAsync(CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> ToggleMuteAsync(CancellationToken ct = default) => Task.FromResult(false);
    public override Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default) => Task.FromResult(false);
    public override Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(IsRunning
            ? new PlayerStatus { State = PlayerState.Playing }
            : StoppedStatus());
}
