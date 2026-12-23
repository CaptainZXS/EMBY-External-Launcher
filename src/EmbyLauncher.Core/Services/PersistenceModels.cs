using System.Text.Json.Serialization;

namespace EmbyLauncher.Core.Services;

public class PersistenceResult
{
    public bool Success { get; init; }
    public string? Error { get; init; }
    public string? Path { get; init; }

    public static PersistenceResult Ok(string? path = null) => new() { Success = true, Path = path };
    public static PersistenceResult Fail(string error, string? path = null) => new() { Success = false, Error = error, Path = path };
}

public sealed class SettingsSaveResult : PersistenceResult
{
    public bool BackupUpdated { get; init; }
    public bool SecretsUpdated { get; init; }
    public DateTime CompletedUtc { get; init; } = DateTime.UtcNow;
}

public sealed class CredentialOperationResult : PersistenceResult
{
    public string? ProfileId { get; init; }
}

public enum PlaybackReportKind
{
    Start,
    Progress,
    Stop
}

public enum PlaybackReportStatus
{
    Pending,
    Sending,
    Acknowledged,
    RetryRequired,
    PermanentFailure,
    Superseded
}

public sealed class PendingPlaybackReport
{
    public long Id { get; set; }
    public string ProfileId { get; set; } = string.Empty;
    public string? ServerId { get; set; }
    public string? UserId { get; set; }
    public string ItemId { get; set; } = string.Empty;
    public string? MediaSourceId { get; set; }
    public string PlaySessionId { get; set; } = string.Empty;
    public PlaybackReportKind Kind { get; set; }
    public string? EventName { get; set; }
    public long PositionTicks { get; set; }
    public long? RunTimeTicks { get; set; }
    public int? PlayMethod { get; set; }
    public bool CanSeek { get; set; }
    public bool IsPaused { get; set; }
    public bool IsMuted { get; set; }
    public bool Failed { get; set; }
    public int? VolumeLevel { get; set; }
    public int? AudioStreamIndex { get; set; }
    public int? SubtitleStreamIndex { get; set; }
    public string Status { get; set; } = PlaybackReportStatus.Pending.ToString();
    public int AttemptCount { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? NextAttemptUtc { get; set; }
    public string? LastError { get; set; }
    public string DedupeKey { get; set; } = string.Empty;

    [JsonIgnore]
    public PlaybackReportStatus StatusValue =>
        Enum.TryParse<PlaybackReportStatus>(Status, true, out var parsed) ? parsed : PlaybackReportStatus.Pending;
}

public sealed class PersistenceState
{
    public DateTime? LastSuccessfulSettingsSaveUtc { get; set; }
    public DateTime? LastSuccessfulBackupUtc { get; set; }
    public DateTime? LastSuccessfulMigrationUtc { get; set; }
    public DateTime? LastSuccessfulEmbySyncUtc { get; set; }
    public string? LastStorageError { get; set; }
    public string? LastMigrationMessage { get; set; }
    public string? LastStorageFallbackReason { get; set; }
    public int? LastSettingsSchemaVersion { get; set; }
    public int? LastDatabaseSchemaVersion { get; set; }
    public List<string> RecentStorageErrors { get; set; } = new();
}

public sealed class PersistenceDiagnosticsSnapshot
{
    public string DataDirectory { get; init; } = string.Empty;
    public string StorageMode { get; init; } = string.Empty;
    public string StorageLayout { get; init; } = string.Empty;
    public int SettingsSchemaVersion { get; init; }
    public int DatabaseSchemaVersion { get; init; }
    public bool DatabaseAvailable { get; init; }
    public string DatabaseStatus { get; init; } = string.Empty;
    public DateTime? LastSuccessfulSettingsSaveUtc { get; init; }
    public DateTime? LastSuccessfulBackupUtc { get; init; }
    public DateTime? LastSuccessfulMigrationUtc { get; init; }
    public DateTime? LastSuccessfulEmbySyncUtc { get; init; }
    public int PendingPlaybackReports { get; init; }
    public long CacheSizeBytes { get; init; }
    public string StorageErrors { get; init; } = string.Empty;
    public string CredentialProtectionStatus { get; init; } = string.Empty;
    public bool SettingsLoadFailed { get; init; }
    public bool SecretsLoadFailed { get; init; }
    public string? LastMigrationMessage { get; init; }
}
