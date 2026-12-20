using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Players;

/// <summary>Launch-only adapter for any user-configured executable.</summary>
public sealed class CustomPlayerAdapter : ProcessPlayerBase
{
    private readonly PlayerSettings _settings;
    public override PlayerKind Kind => PlayerKind.Custom;
    public override bool CanControl => false;
    public override bool CanSeek => false;

    public CustomPlayerAdapter(PlayerSettings settings) => _settings = settings;

    public override Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default)
    {
        var template = _settings.CustomArguments
            .Replace("{path}", media)
            .Replace("{url}", media)
            .Replace("{start}", (startTicks / 10_000_000L).ToString());
        var args = SplitArguments(template);
        return Task.FromResult(Launch(_settings.CustomExecutable, args));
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
