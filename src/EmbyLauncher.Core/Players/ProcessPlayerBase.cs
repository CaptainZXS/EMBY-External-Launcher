using System.Diagnostics;

namespace EmbyLauncher.Core.Players;

/// <summary>Shared process lifecycle for players launched by this application.</summary>
public abstract class ProcessPlayerBase : IPlayerAdapter
{
    protected Process? Process;
    protected readonly object ProcessLock = new();

    public abstract PlayerKind Kind { get; }
    public virtual bool CanControl => true;
    public virtual bool CanSeek => true;

    public event EventHandler? Exited;

    public bool IsRunning
    {
        get
        {
            lock (ProcessLock)
            {
                try { return Process is not null && !Process.HasExited; }
                catch { return false; }
            }
        }
    }

    public abstract Task<bool> PlayAsync(string media, long startTicks, CancellationToken ct = default);
    public abstract Task<bool> PauseAsync(CancellationToken ct = default);
    public abstract Task<bool> UnpauseAsync(CancellationToken ct = default);
    public abstract Task<bool> StopAsync(CancellationToken ct = default);
    public abstract Task<bool> SeekAsync(long ticks, CancellationToken ct = default);
    public abstract Task<bool> SetVolumeAsync(int level, CancellationToken ct = default);
    public abstract Task<bool> VolumeUpAsync(CancellationToken ct = default);
    public abstract Task<bool> VolumeDownAsync(CancellationToken ct = default);
    public abstract Task<bool> ToggleMuteAsync(CancellationToken ct = default);
    public abstract Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default);

    protected bool Launch(string executable, IEnumerable<string> arguments)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            throw new FileNotFoundException("The player executable was not found.", executable);

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };
        foreach (var arg in arguments)
            if (!string.IsNullOrWhiteSpace(arg))
                psi.ArgumentList.Add(arg);

        lock (ProcessLock)
        {
            Process?.Dispose();
            Process = Process.Start(psi);
            if (Process is null) return false;
            try
            {
                Process.EnableRaisingEvents = true;
                Process.Exited += (_, _) => Exited?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
                // Some players exit before events can be attached; polling covers it.
            }
        }
        return true;
    }

    protected void CloseMainWindow()
    {
        Process? process;
        lock (ProcessLock) process = Process;
        try
        {
            if (process is not null && !process.HasExited)
                process.CloseMainWindow();
        }
        catch
        {
            // ignored; status polling detects termination
        }
    }

    protected PlayerStatus StoppedStatus() => new() { State = PlayerState.Stopped };

    /// <summary>Releases the process handle when a player session is discarded.</summary>
    public virtual void Dispose()
    {
        lock (ProcessLock)
        {
            if (Process is not null)
            {
                try
                {
                    Process.EnableRaisingEvents = false;
                    if (!Process.HasExited) Process.CloseMainWindow();
                }
                catch { /* best effort */ }
                Process.Dispose();
                Process = null;
            }
        }
    }

    /// <summary>Splits a command-line template into arguments, honouring quotes.</summary>
    protected static List<string> SplitArguments(string template)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(template)) return result;
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        foreach (var ch in template)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }
}
