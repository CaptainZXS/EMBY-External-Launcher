namespace EmbyLauncher.Core.Players;

public enum PlayerKind { MpcHc, Vlc, Mpv, PotPlayer, Custom }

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
    /// <summary>True when the adapter can load new media into the existing player instance.</summary>
    bool SupportsInstanceReuse { get; }

    event EventHandler? Exited;

    Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default);
    /// <summary>
    /// Switch the content played by this adapter (next/previous item). Adapters
    /// with a control interface load the new media into the running player;
    /// launch-only adapters close the old process and start a fresh instance.
    /// </summary>
    Task<bool> ReplaceAsync(string media, long startTicks, CancellationToken ct = default);
    Task<bool> PauseAsync(CancellationToken ct = default);
    Task<bool> UnpauseAsync(CancellationToken ct = default);
    Task<bool> StopAsync(CancellationToken ct = default);
    Task<bool> SeekAsync(long ticks, CancellationToken ct = default);
    Task<bool> SetVolumeAsync(int level, CancellationToken ct = default);
    Task<bool> VolumeUpAsync(CancellationToken ct = default);
    Task<bool> VolumeDownAsync(CancellationToken ct = default);
    Task<bool> ToggleMuteAsync(CancellationToken ct = default);
    /// <summary>Set the mute state explicitly (used to keep the adapter in sync with the session).</summary>
    Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default);
    Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default);
}
