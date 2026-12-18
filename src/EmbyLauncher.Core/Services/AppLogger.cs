using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;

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
/// Thread-safe ring-buffer logger with a plain-text sink. Secrets are redacted
/// before an entry is stored or written to disk.
/// </summary>
public sealed class AppLogger
{
    private readonly object _gate = new();
    private readonly string _logPath;
    private const int MaxEntries = 2000;

    public ObservableCollection<LogEntry> Entries { get; } = new();
    public event EventHandler? EntryAdded;

    /// <summary>
    /// Optional UI synchronization context. When set, entries are added to
    /// <see cref="Entries"/> on the UI thread because WPF collection views do
    /// not accept changes from worker threads.
    /// </summary>
    public SynchronizationContext? UiContext { get; set; }

    /// <summary>Full path of the plain-text log file written by this logger.</summary>
    public string LogPath => _logPath;

    /// <summary>Directory containing the log file.</summary>
    public string LogDirectory => Path.GetDirectoryName(_logPath) ?? string.Empty;

    public AppLogger(string? logDirectory = null)
    {
        var dir = logDirectory ?? ResolveLogDirectory();
        Directory.CreateDirectory(dir);
        _logPath = Path.Combine(dir, "launcher.log");
        Info("App", $"Log started: {_logPath}");
    }

    /// <summary>
    /// Development builds keep logs next to the executable (artifacts\debug\logs)
    /// so they are easy to find. An explicit EMBY_LAUNCHER_LOG_DIR wins, and a
    /// read-only install location falls back to LocalAppData.
    /// </summary>
    private static string ResolveLogDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("EMBY_LAUNCHER_LOG_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir) && TryPrepareDirectory(overrideDir))
            return overrideDir;

        var portable = Path.Combine(AppContext.BaseDirectory, "logs");
        if (TryPrepareDirectory(portable))
            return portable;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Emby External Launcher", "logs");
    }

    private static bool TryPrepareDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-probe");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Debug(string category, string message) => Add(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Add(LogLevel.Info, category, message);
    public void Warning(string category, string message) => Add(LogLevel.Warning, category, message);
    public void Error(string category, string message, Exception? ex = null) =>
        // ex.ToString() keeps the exception type, message, inner exceptions and
        // the complete stack trace; Redact() scrubs credentials before writing.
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
                File.AppendAllText(_logPath, entry + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Logging must never break the application.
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

    /// <summary>
    /// Runs a collection update on the UI thread when a context is available;
    /// otherwise (tests, console hosts) it runs inline.
    /// </summary>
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

    private static readonly Regex TokenPattern = new(
        @"(?i)(api_key=|X-Emby-Token[=:\s]+|""?AccessToken""?\s*[:=]\s*""?)([A-Za-z0-9]{20,})",
        RegexOptions.Compiled);

    private static readonly Regex SecretFieldPattern = new(
        @"(?i)(""(Pw|Password|ApiKey|AccessToken)""\s*:\s*"")[^""]*("")",
        RegexOptions.Compiled);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = TokenPattern.Replace(text, m => $"{m.Groups[1].Value}<redacted>");
        result = SecretFieldPattern.Replace(result, m => $"{m.Groups[1].Value}<redacted>{m.Groups[3].Value}");
        return result;
    }
}
