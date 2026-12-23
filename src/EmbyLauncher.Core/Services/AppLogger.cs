using System.Collections.ObjectModel;
using System.Text;

namespace EmbyLauncher.Core.Services;

public enum LogLevel { Debug, Info, Warning, Error }

public sealed class LogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public LogLevel Level { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public override string ToString() => $"{Timestamp:HH:mm:ss} [{Level,-7}] {Category}: {Message}";
}

/// <summary>
/// Thread-safe ring-buffer logger with a rotating plain-text sink. Secrets are
/// redacted by the centralized sanitizer before an entry is stored or written.
/// </summary>
public sealed class AppLogger
{
    private readonly object _gate = new();
    private readonly string _logPath;
    private const int MaxEntries = 2000;
    public const long DefaultMaxLogBytes = 5 * 1024 * 1024;
    public const int DefaultRetainedLogFiles = 5;
    private readonly long _maxLogBytes;
    private readonly int _retainedLogFiles;

    public ObservableCollection<LogEntry> Entries { get; } = new();
    public event EventHandler? EntryAdded;

    /// <summary>Last failure writing to the log sink; diagnostics only, never a secret.</summary>
    public string? LastWriteError { get; private set; }
    public long CurrentLogSizeBytes
    {
        get
        {
            try { return File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0; }
            catch { return 0; }
        }
    }

    /// <summary>
    /// Optional UI synchronization context. When set, entries are added to
    /// <see cref="Entries"/> on the UI thread because WPF collection views do
    /// not accept changes from worker threads.
    /// </summary>
    public SynchronizationContext? UiContext { get; set; }

    public string LogPath => _logPath;
    public string LogDirectory => Path.GetDirectoryName(_logPath) ?? string.Empty;

    public AppLogger(string? logDirectory = null, long maxLogBytes = DefaultMaxLogBytes,
        int retainedLogFiles = DefaultRetainedLogFiles)
    {
        string dir;
        if (logDirectory is null)
        {
            var location = StorageLocationResolver.Resolve(persistLocator: false).Location;
            dir = location.LogsDirectory;
        }
        else
        {
            dir = logDirectory;
        }
        _maxLogBytes = Math.Max(64 * 1024, maxLogBytes);
        _retainedLogFiles = Math.Clamp(retainedLogFiles, 1, 20);
        Directory.CreateDirectory(dir);
        _logPath = Path.Combine(dir, "launcher.log");
        RotateIfNeeded(0);
        Info("App", $"Log started: {_logPath}");
    }

    public void Debug(string category, string message) => Add(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Add(LogLevel.Info, category, message);
    public void Warning(string category, string message) => Add(LogLevel.Warning, category, message);
    public void Error(string category, string message, Exception? ex = null) =>
        Add(LogLevel.Error, category, ex is null ? message : $"{message}: {ex}");

    public void Clear() => RunOnUi(() =>
    {
        lock (_gate) Entries.Clear();
        EntryAdded?.Invoke(this, EventArgs.Empty);
    });

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate) return Entries.ToArray();
    }

    private void Add(LogLevel level, string category, string message)
    {
        var entry = new LogEntry
        {
            Timestamp = DateTime.Now,
            Level = level,
            Category = category,
            Message = Redact(message)
        };

        lock (_gate)
        {
            try
            {
                var line = entry + Environment.NewLine;
                var bytes = Encoding.UTF8.GetBytes(line);
                RotateIfNeeded(bytes.Length);
                using var stream = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
                LastWriteError = null;
            }
            catch (Exception ex)
            {
                // Logging must never break the application, but keep a diagnostic
                // marker rather than silently pretending the sink is healthy.
                LastWriteError = ex.Message;
            }
        }

        RunOnUi(() =>
        {
            lock (_gate)
            {
                Entries.Insert(0, entry);
                if (Entries.Count > MaxEntries)
                    TrimEntries();
            }
            EntryAdded?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RotateIfNeeded(int incomingBytes)
    {
        try
        {
            if (!File.Exists(_logPath)) return;
            var length = new FileInfo(_logPath).Length;
            if (length + incomingBytes <= _maxLogBytes) return;

            for (var index = _retainedLogFiles - 1; index >= 1; index--)
            {
                var source = _logPath + "." + index;
                var destination = _logPath + "." + (index + 1);
                if (!File.Exists(source)) continue;
                if (index + 1 > _retainedLogFiles)
                {
                    try { File.Delete(source); } catch { /* best effort */ }
                }
                else
                {
                    try { File.Move(source, destination, overwrite: true); } catch { /* best effort */ }
                }
            }
            try { File.Move(_logPath, _logPath + ".1", overwrite: true); } catch { /* best effort */ }
        }
        catch (Exception ex)
        {
            LastWriteError = "Log rotation failed: " + ex.Message;
        }
    }

    private void RunOnUi(Action action)
    {
        var context = UiContext;
        if (context is not null && SynchronizationContext.Current != context)
            context.Post(_ => action(), null);
        else
            action();
    }

    private void TrimEntries()
    {
        while (Entries.Count > MaxEntries)
            Entries.RemoveAt(Entries.Count - 1);
    }

    public static string Redact(string text) => SensitiveDataSanitizer.Redact(text);
}
