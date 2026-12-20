namespace EmbyLauncher.Core.Players;

public enum PlayerKind { MpcHc, Vlc, Mpv, Custom }

public enum PlayerState { None, Playing, Paused, Stopped }

public sealed class PlayerStatus
{
    public PlayerState State { get; set; } = PlayerState.None;
    public long PositionTicks { get; set; }
    public long DurationTicks { get; set; }
    public int VolumeLevel { get; set; } = 100;
    public bool Muted { get; set; }
}

public interface IPlayerAdapter : IDisposable
{
    PlayerKind Kind { get; }
    bool CanControl { get; }
    bool CanSeek { get; }
    bool IsRunning { get; }

    event EventHandler? Exited;

    Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default);
    Task<bool> PauseAsync(CancellationToken ct = default);
    Task<bool> UnpauseAsync(CancellationToken ct = default);
    Task<bool> StopAsync(CancellationToken ct = default);
    Task<bool> SeekAsync(long ticks, CancellationToken ct = default);
    Task<bool> SetVolumeAsync(int level, CancellationToken ct = default);
    Task<bool> VolumeUpAsync(CancellationToken ct = default);
    Task<bool> VolumeDownAsync(CancellationToken ct = default);
    Task<bool> ToggleMuteAsync(CancellationToken ct = default);
    Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default);
}
