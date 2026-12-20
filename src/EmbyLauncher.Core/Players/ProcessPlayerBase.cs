using System.Diagnostics;

namespace EmbyLauncher.Core.Players;

/// <summary>Shared process lifecycle for players launched by this application.</summary>
public abstract class ProcessPlayerBase : IPlayerAdapter
{
    protected Process? Process;
    protected readonly object ProcessLock = new();
    private int _suppressExit;

    public abstract PlayerKind Kind { get; }
    public virtual bool CanControl => true;
    public virtual bool CanSeek => true;
    public virtual bool SupportsInstanceReuse => false;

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
    public abstract Task<bool> SetMutedAsync(bool muted, CancellationToken ct = default);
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
            var process = Process.Start(psi);
            Process = process;
            if (process is null) return false;
            try
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) =>
                {
                    // A process we replaced intentionally must not be reported as
                    // the current external session exiting.
                    lock (ProcessLock)
                    {
                        if (!ReferenceEquals(Process, process)) return;
                        if (Volatile.Read(ref _suppressExit) > 0) return;
                    }
                    Exited?.Invoke(this, EventArgs.Empty);
                };
            }
            catch
            {
                // Some players exit before events can be attached; polling covers it.
            }
        }
        return true;
    }

    /// <summary>
    /// Default content swap for external players without an in-place load
    /// command: stop the running process (waiting briefly, then terminating if
    /// it ignores the close request) and launch a fresh instance for the new
    /// media. VLC and mpv override this to keep the existing window.
    /// </summary>
    public virtual async Task<bool> ReplaceAsync(string media, long startTicks, CancellationToken ct = default)
    {
        if (IsRunning)
        {
            Interlocked.Increment(ref _suppressExit);
            try
            {
                try { await StopAsync(ct).ConfigureAwait(false); }
                catch { /* terminate below */ }
                await WaitForProcessExitAsync(TimeSpan.FromMilliseconds(1200)).ConfigureAwait(false);
                TerminateIfRunning();
            }
            finally { Interlocked.Decrement(ref _suppressExit); }
        }
        return await PlayAsync(media, startTicks, ct).ConfigureAwait(false);
    }

    protected async Task WaitForProcessExitAsync(TimeSpan timeout)
    {
        Process? process;
        lock (ProcessLock) process = Process;
        if (process is null) return;
        try
        {
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(timeout);
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch { /* already exited or timed out */ }
    }

    protected void TerminateIfRunning()
    {
        Process? process;
        lock (ProcessLock) process = Process;
        try
        {
            if (process is not null && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(1000);
            }
        }
        catch { /* best effort */ }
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
