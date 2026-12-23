using System.Globalization;
using Microsoft.Data.Sqlite;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// SQLite store for structured launcher persistence (currently the playback
/// report outbox). Connections are short-lived; WAL and busy-timeout provide
/// safe concurrent access between playback components and multiple instances.
/// </summary>
public sealed class PersistenceDatabase
{
    public const int CurrentSchemaVersion = 1;
    public const int PendingPlaybackReportSchemaVersion = 1;

    private readonly string _databasePath;
    private readonly AppLogger _logger;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool _initialized;
    private bool _available;

    public int SchemaVersion { get; private set; }
    public int PlaybackQueueSchemaVersion { get; private set; }
    public bool IsAvailable
    {
        get { EnsureInitialized(); return _available; }
    }
    public string StatusText { get; private set; } = "Not initialized";
    public string? LastError { get; private set; }

    public PersistenceDatabase(string databasePath, AppLogger logger)
    {
        _databasePath = databasePath;
        _logger = logger;
    }

    public void EnsureInitialized()
    {
        if (_initialized) return;
        _initGate.Wait();
        try
        {
            if (_initialized) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
                using var connection = OpenConnection();
                using (var pragma = connection.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
                    pragma.ExecuteNonQuery();
                }

                using var versionCommand = connection.CreateCommand();
                versionCommand.CommandText = "PRAGMA user_version;";
                var existingVersion = Convert.ToInt32(versionCommand.ExecuteScalar() ?? 0,
                    CultureInfo.InvariantCulture);
                if (existingVersion > CurrentSchemaVersion)
                {
                    _available = false;
                    SchemaVersion = existingVersion;
                    PlaybackQueueSchemaVersion = existingVersion;
                    StatusText = $"Unsupported database schema v{existingVersion} (application supports v{CurrentSchemaVersion}).";
                    LastError = StatusText;
                    _logger.Warning("Database", StatusText);
                    _initialized = true;
                    return;
                }

                if (existingVersion == 0)
                {
                    CreateSchema(connection);
                    existingVersion = CurrentSchemaVersion;
                }
                else if (existingVersion < CurrentSchemaVersion)
                {
                    MigrateSchema(connection, existingVersion);
                    existingVersion = CurrentSchemaVersion;
                }

                using (var setVersion = connection.CreateCommand())
                {
                    setVersion.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
                    setVersion.ExecuteNonQuery();
                }

                // Any report left in SENDING was interrupted by a previous
                // process termination. Make it eligible for retry immediately.
                using (var recover = connection.CreateCommand())
                {
                    recover.CommandText = @"UPDATE pending_playback_reports
                        SET status = @retry, updated_utc = @now
                        WHERE status = @sending;";
                    recover.Parameters.AddWithValue("@retry", PlaybackReportStatus.RetryRequired.ToString());
                    recover.Parameters.AddWithValue("@sending", PlaybackReportStatus.Sending.ToString());
                    recover.Parameters.AddWithValue("@now", ToDb(DateTime.UtcNow));
                    recover.ExecuteNonQuery();
                }

                SchemaVersion = CurrentSchemaVersion;
                PlaybackQueueSchemaVersion = PendingPlaybackReportSchemaVersion;
                _available = true;
                StatusText = $"Available (schema v{SchemaVersion})";
                LastError = null;
            }
            catch (Exception ex)
            {
                _available = false;
                LastError = ex.Message;
                StatusText = "Unavailable: " + ex.Message;
                _logger.Warning("Database", "SQLite database unavailable: " + ex.Message);
            }
            finally
            {
                _initialized = true;
            }
        }
        finally
        {
            _initGate.Release();
        }
    }

    private void CreateSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS pending_playback_reports (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id TEXT NOT NULL,
                server_id TEXT NULL,
                user_id TEXT NULL,
                item_id TEXT NOT NULL,
                media_source_id TEXT NULL,
                play_session_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                event_name TEXT NULL,
                position_ticks INTEGER NOT NULL,
                runtime_ticks INTEGER NULL,
                play_method INTEGER NULL,
                can_seek INTEGER NOT NULL DEFAULT 0,
                is_paused INTEGER NOT NULL DEFAULT 0,
                is_muted INTEGER NOT NULL DEFAULT 0,
                failed INTEGER NOT NULL DEFAULT 0,
                volume_level INTEGER NULL,
                audio_stream_index INTEGER NULL,
                subtitle_stream_index INTEGER NULL,
                status TEXT NOT NULL,
                attempt_count INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                next_attempt_utc TEXT NULL,
                last_error TEXT NULL,
                dedupe_key TEXT NOT NULL,
                UNIQUE(profile_id, play_session_id, dedupe_key)
            );
            CREATE INDEX IF NOT EXISTS ix_pending_playback_status
                ON pending_playback_reports(status, profile_id, next_attempt_utc);
            CREATE INDEX IF NOT EXISTS ix_pending_playback_session
                ON pending_playback_reports(profile_id, play_session_id);
            """;
        command.ExecuteNonQuery();
    }

    private static void MigrateSchema(SqliteConnection connection, int fromVersion)
    {
        // Schema v1 is the initial outbox schema. Future migrations are applied
        // in order here and in a transaction.
        using var transaction = connection.BeginTransaction();
        try
        {
            if (fromVersion < 1)
            {
                using var ensure = connection.CreateCommand();
                ensure.Transaction = transaction;
                ensure.CommandText = """
                    CREATE TABLE IF NOT EXISTS pending_playback_reports (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        profile_id TEXT NOT NULL,
                        server_id TEXT NULL,
                        user_id TEXT NULL,
                        item_id TEXT NOT NULL,
                        media_source_id TEXT NULL,
                        play_session_id TEXT NOT NULL,
                        kind TEXT NOT NULL,
                        event_name TEXT NULL,
                        position_ticks INTEGER NOT NULL,
                        runtime_ticks INTEGER NULL,
                        play_method INTEGER NULL,
                        can_seek INTEGER NOT NULL DEFAULT 0,
                        is_paused INTEGER NOT NULL DEFAULT 0,
                        is_muted INTEGER NOT NULL DEFAULT 0,
                        failed INTEGER NOT NULL DEFAULT 0,
                        volume_level INTEGER NULL,
                        audio_stream_index INTEGER NULL,
                        subtitle_stream_index INTEGER NULL,
                        status TEXT NOT NULL,
                        attempt_count INTEGER NOT NULL DEFAULT 0,
                        created_utc TEXT NOT NULL,
                        updated_utc TEXT NOT NULL,
                        next_attempt_utc TEXT NULL,
                        last_error TEXT NULL,
                        dedupe_key TEXT NOT NULL,
                        UNIQUE(profile_id, play_session_id, dedupe_key)
                    );
                    """;
                ensure.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    internal SqliteConnection OpenConnection()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5,
            Pooling = true
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    internal static string ToDb(DateTime value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    internal static DateTime FromDb(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToUniversalTime()
            : DateTime.MinValue;
}

/// <summary>
/// Transactional durable queue for Emby playback reports. Queue rows contain
/// no credentials or tokens; the active API client supplies authentication.
/// Stop and progress rows are deduplicated per playback session and are only
/// marked Acknowledged after the server call succeeds.
/// </summary>
public sealed class PlaybackReportQueue
{
    private const string ProgressDedupe = "progress";
    private const string StopDedupe = "stop";
    private const string StartDedupe = "start";
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    private readonly PersistenceDatabase _database;
    private readonly AppLogger _logger;

    public PersistenceDatabase Database => _database;

    public PlaybackReportQueue(PersistenceDatabase database, AppLogger logger)
    {
        _database = database;
        _logger = logger;
    }

    private SqliteConnection? TryOpen()
    {
        _database.EnsureInitialized();
        if (!_database.IsAvailable) return null;
        return _database.OpenConnection();
    }

    public async Task<PersistenceResult> EnqueueAsync(PendingPlaybackReport report, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(report.PlaySessionId) || string.IsNullOrWhiteSpace(report.ItemId))
            return PersistenceResult.Fail("Playback report is missing required identifiers.");

        report.DedupeKey = report.Kind switch
        {
            PlaybackReportKind.Start => StartDedupe,
            PlaybackReportKind.Progress => ProgressDedupe,
            _ => StopDedupe
        };
        report.UpdatedUtc = DateTime.UtcNow;
        if (report.CreatedUtc == default) report.CreatedUtc = report.UpdatedUtc;
        report.Status = PlaybackReportStatus.Pending.ToString();
        report.AttemptCount = 0;
        report.NextAttemptUtc = null;
        report.LastError = null;

        await WriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = TryOpen();
            if (connection is null)
                return PersistenceResult.Fail("Playback queue database is unavailable.", _database.LastError);
            using var transaction = connection.BeginTransaction();
            try
            {
                if (report.Kind == PlaybackReportKind.Progress &&
                    HasStopRow(connection, transaction, report.ProfileId, report.PlaySessionId))
                {
                    transaction.Commit();
                    return PersistenceResult.Ok("superseded-by-stop");
                }

                if (report.Kind == PlaybackReportKind.Stop)
                {
                    // A stop carries the final position; older queued progress
                    // for this session must never be sent after it.
                    using var removeProgress = connection.CreateCommand();
                    removeProgress.Transaction = transaction;
                    removeProgress.CommandText = """
                        DELETE FROM pending_playback_reports
                        WHERE profile_id = @profile AND play_session_id = @session
                          AND kind = @progress AND status <> @ack;
                        """;
                    removeProgress.Parameters.AddWithValue("@profile", report.ProfileId);
                    removeProgress.Parameters.AddWithValue("@session", report.PlaySessionId);
                    removeProgress.Parameters.AddWithValue("@progress", PlaybackReportKind.Progress.ToString());
                    removeProgress.Parameters.AddWithValue("@ack", PlaybackReportStatus.Acknowledged.ToString());
                    removeProgress.ExecuteNonQuery();
                }

                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO pending_playback_reports (
                        profile_id, server_id, user_id, item_id, media_source_id, play_session_id,
                        kind, event_name, position_ticks, runtime_ticks, play_method, can_seek,
                        is_paused, is_muted, failed, volume_level, audio_stream_index,
                        subtitle_stream_index, status, attempt_count, created_utc, updated_utc,
                        next_attempt_utc, last_error, dedupe_key)
                    VALUES (
                        @profile, @server, @user, @item, @media_source, @session,
                        @kind, @event, @position, @runtime, @play_method, @can_seek,
                        @paused, @muted, @failed, @volume, @audio, @subtitle,
                        @status, 0, @created, @updated, NULL, NULL, @dedupe)
                    ON CONFLICT(profile_id, play_session_id, dedupe_key) DO UPDATE SET
                        server_id = excluded.server_id,
                        user_id = excluded.user_id,
                        item_id = excluded.item_id,
                        media_source_id = excluded.media_source_id,
                        kind = excluded.kind,
                        event_name = excluded.event_name,
                        position_ticks = excluded.position_ticks,
                        runtime_ticks = excluded.runtime_ticks,
                        play_method = excluded.play_method,
                        can_seek = excluded.can_seek,
                        is_paused = excluded.is_paused,
                        is_muted = excluded.is_muted,
                        failed = excluded.failed,
                        volume_level = excluded.volume_level,
                        audio_stream_index = excluded.audio_stream_index,
                        subtitle_stream_index = excluded.subtitle_stream_index,
                        status = excluded.status,
                        attempt_count = 0,
                        updated_utc = excluded.updated_utc,
                        next_attempt_utc = NULL,
                        last_error = NULL;
                    SELECT last_insert_rowid();
                    """;
                BindReport(command, report);
                var id = Convert.ToInt64(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
                transaction.Commit();
                if (id == 0)
                {
                    using var idCommand = connection.CreateCommand();
                    idCommand.CommandText = """
                        SELECT id FROM pending_playback_reports
                        WHERE profile_id = @profile AND play_session_id = @session AND dedupe_key = @dedupe;
                        """;
                    idCommand.Parameters.AddWithValue("@profile", report.ProfileId);
                    idCommand.Parameters.AddWithValue("@session", report.PlaySessionId);
                    idCommand.Parameters.AddWithValue("@dedupe", report.DedupeKey);
                    id = Convert.ToInt64(idCommand.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
                }
                report.Id = id;
                return PersistenceResult.Ok(id.ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                transaction.Rollback();
                throw;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("PlaybackQueue", "Could not persist playback report: " + ex.Message);
            return PersistenceResult.Fail(ex.Message);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private static bool HasStopRow(SqliteConnection connection, SqliteTransaction transaction,
        string profileId, string session)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(1) FROM pending_playback_reports
            WHERE profile_id = @profile AND play_session_id = @session AND kind = @stop
              AND status IN (@pending, @retry, @sending);
            """;
        command.Parameters.AddWithValue("@profile", profileId);
        command.Parameters.AddWithValue("@session", session);
        command.Parameters.AddWithValue("@stop", PlaybackReportKind.Stop.ToString());
        command.Parameters.AddWithValue("@pending", PlaybackReportStatus.Pending.ToString());
        command.Parameters.AddWithValue("@retry", PlaybackReportStatus.RetryRequired.ToString());
        command.Parameters.AddWithValue("@sending", PlaybackReportStatus.Sending.ToString());
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0;
    }

    private static void BindReport(SqliteCommand command, PendingPlaybackReport report)
    {
        command.Parameters.AddWithValue("@profile", report.ProfileId ?? string.Empty);
        command.Parameters.AddWithValue("@server", (object?)report.ServerId ?? DBNull.Value);
        command.Parameters.AddWithValue("@user", (object?)report.UserId ?? DBNull.Value);
        command.Parameters.AddWithValue("@item", report.ItemId);
        command.Parameters.AddWithValue("@media_source", (object?)report.MediaSourceId ?? DBNull.Value);
        command.Parameters.AddWithValue("@session", report.PlaySessionId);
        command.Parameters.AddWithValue("@kind", report.Kind.ToString());
        command.Parameters.AddWithValue("@event", (object?)report.EventName ?? DBNull.Value);
        command.Parameters.AddWithValue("@position", report.PositionTicks);
        command.Parameters.AddWithValue("@runtime", (object?)report.RunTimeTicks ?? DBNull.Value);
        command.Parameters.AddWithValue("@play_method", (object?)report.PlayMethod ?? DBNull.Value);
        command.Parameters.AddWithValue("@can_seek", report.CanSeek ? 1 : 0);
        command.Parameters.AddWithValue("@paused", report.IsPaused ? 1 : 0);
        command.Parameters.AddWithValue("@muted", report.IsMuted ? 1 : 0);
        command.Parameters.AddWithValue("@failed", report.Failed ? 1 : 0);
        command.Parameters.AddWithValue("@volume", (object?)report.VolumeLevel ?? DBNull.Value);
        command.Parameters.AddWithValue("@audio", (object?)report.AudioStreamIndex ?? DBNull.Value);
        command.Parameters.AddWithValue("@subtitle", (object?)report.SubtitleStreamIndex ?? DBNull.Value);
        command.Parameters.AddWithValue("@status", report.Status);
        command.Parameters.AddWithValue("@created", PersistenceDatabase.ToDb(report.CreatedUtc));
        command.Parameters.AddWithValue("@updated", PersistenceDatabase.ToDb(report.UpdatedUtc));
        command.Parameters.AddWithValue("@dedupe", report.DedupeKey);
    }

    public async Task<IReadOnlyList<PendingPlaybackReport>> GetPendingAsync(string profileId,
        bool dueOnly = false, bool includeOtherProfiles = false, CancellationToken ct = default)
    {
        await WriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = TryOpen();
            if (connection is null) return Array.Empty<PendingPlaybackReport>();
            using var command = connection.CreateCommand();
            var now = PersistenceDatabase.ToDb(DateTime.UtcNow);
            command.CommandText = $"""
                SELECT id, profile_id, server_id, user_id, item_id, media_source_id, play_session_id,
                       kind, event_name, position_ticks, runtime_ticks, play_method, can_seek,
                       is_paused, is_muted, failed, volume_level, audio_stream_index,
                       subtitle_stream_index, status, attempt_count, created_utc, updated_utc,
                       next_attempt_utc, last_error, dedupe_key
                FROM pending_playback_reports
                WHERE status IN (@pending, @retry, @sending)
                  {(includeOtherProfiles ? string.Empty : "AND profile_id = @profile")}
                  {(dueOnly ? "AND (next_attempt_utc IS NULL OR next_attempt_utc <= @now)" : string.Empty)}
                ORDER BY CASE kind WHEN 'Start' THEN 0 WHEN 'Progress' THEN 1 ELSE 2 END, id;
                """;
            command.Parameters.AddWithValue("@pending", PlaybackReportStatus.Pending.ToString());
            command.Parameters.AddWithValue("@retry", PlaybackReportStatus.RetryRequired.ToString());
            command.Parameters.AddWithValue("@sending", PlaybackReportStatus.Sending.ToString());
            command.Parameters.AddWithValue("@profile", profileId ?? string.Empty);
            command.Parameters.AddWithValue("@now", now);
            var list = new List<PendingPlaybackReport>();
            using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                list.Add(ReadReport(reader));
            return list;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("PlaybackQueue", "Could not read pending playback reports: " + ex.Message);
            return Array.Empty<PendingPlaybackReport>();
        }
        finally
        {
            WriteGate.Release();
        }
    }

    public PendingPlaybackReport? GetReport(long id)
    {
        using var connection = TryOpen();
        if (connection is null) return null;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, profile_id, server_id, user_id, item_id, media_source_id, play_session_id,
                   kind, event_name, position_ticks, runtime_ticks, play_method, can_seek,
                   is_paused, is_muted, failed, volume_level, audio_stream_index,
                   subtitle_stream_index, status, attempt_count, created_utc, updated_utc,
                   next_attempt_utc, last_error, dedupe_key
            FROM pending_playback_reports WHERE id = @id;
            """;
        command.Parameters.AddWithValue("@id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadReport(reader) : null;
    }

    public IReadOnlyList<PendingPlaybackReport> GetReportsForSession(string profileId, string playSessionId)
    {
        using var connection = TryOpen();
        if (connection is null) return Array.Empty<PendingPlaybackReport>();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, profile_id, server_id, user_id, item_id, media_source_id, play_session_id,
                   kind, event_name, position_ticks, runtime_ticks, play_method, can_seek,
                   is_paused, is_muted, failed, volume_level, audio_stream_index,
                   subtitle_stream_index, status, attempt_count, created_utc, updated_utc,
                   next_attempt_utc, last_error, dedupe_key
            FROM pending_playback_reports
            WHERE profile_id = @profile AND play_session_id = @session ORDER BY id;
            """;
        command.Parameters.AddWithValue("@profile", profileId);
        command.Parameters.AddWithValue("@session", playSessionId);
        var list = new List<PendingPlaybackReport>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) list.Add(ReadReport(reader));
        return list;
    }

    public int GetPendingCount()
    {
        using var connection = TryOpen();
        if (connection is null) return 0;
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(1) FROM pending_playback_reports WHERE status IN ('Pending','RetryRequired','Sending');";
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    public async Task<PersistenceResult> MarkSendingAsync(long id, CancellationToken ct = default)
    {
        return await UpdateAsync("""
            UPDATE pending_playback_reports
            SET status = @status, attempt_count = attempt_count + 1, updated_utc = @now
            WHERE id = @id AND status IN (@pending, @retry, @sending);
            """, command =>
        {
            command.Parameters.AddWithValue("@status", PlaybackReportStatus.Sending.ToString());
            command.Parameters.AddWithValue("@pending", PlaybackReportStatus.Pending.ToString());
            command.Parameters.AddWithValue("@retry", PlaybackReportStatus.RetryRequired.ToString());
            command.Parameters.AddWithValue("@sending", PlaybackReportStatus.Sending.ToString());
            command.Parameters.AddWithValue("@now", PersistenceDatabase.ToDb(DateTime.UtcNow));
            command.Parameters.AddWithValue("@id", id);
        }, ct).ConfigureAwait(false);
    }

    public async Task<PersistenceResult> MarkAcknowledgedAsync(long id, CancellationToken ct = default)
    {
        return await UpdateAsync("""
            UPDATE pending_playback_reports
            SET status = @status, updated_utc = @now, next_attempt_utc = NULL, last_error = NULL
            WHERE id = @id;
            """, command =>
        {
            command.Parameters.AddWithValue("@status", PlaybackReportStatus.Acknowledged.ToString());
            command.Parameters.AddWithValue("@now", PersistenceDatabase.ToDb(DateTime.UtcNow));
            command.Parameters.AddWithValue("@id", id);
        }, ct).ConfigureAwait(false);
    }

    public async Task<PersistenceResult> MarkRetryAsync(long id, string error, DateTime nextAttemptUtc,
        CancellationToken ct = default)
    {
        return await UpdateAsync("""
            UPDATE pending_playback_reports
            SET status = @status, updated_utc = @now, next_attempt_utc = @next, last_error = @error
            WHERE id = @id;
            """, command =>
        {
            command.Parameters.AddWithValue("@status", PlaybackReportStatus.RetryRequired.ToString());
            command.Parameters.AddWithValue("@now", PersistenceDatabase.ToDb(DateTime.UtcNow));
            command.Parameters.AddWithValue("@next", PersistenceDatabase.ToDb(nextAttemptUtc));
            command.Parameters.AddWithValue("@error", Truncate(SensitiveDataSanitizer.Redact(error), 500));
            command.Parameters.AddWithValue("@id", id);
        }, ct).ConfigureAwait(false);
    }

    public async Task<PersistenceResult> MarkPermanentFailureAsync(long id, string error, CancellationToken ct = default)
    {
        return await UpdateAsync("""
            UPDATE pending_playback_reports
            SET status = @status, updated_utc = @now, next_attempt_utc = NULL, last_error = @error
            WHERE id = @id;
            """, command =>
        {
            command.Parameters.AddWithValue("@status", PlaybackReportStatus.PermanentFailure.ToString());
            command.Parameters.AddWithValue("@now", PersistenceDatabase.ToDb(DateTime.UtcNow));
            command.Parameters.AddWithValue("@error", Truncate(SensitiveDataSanitizer.Redact(error), 500));
            command.Parameters.AddWithValue("@id", id);
        }, ct).ConfigureAwait(false);
    }

    public async Task<PersistenceResult> MarkSupersededAsync(long id, string reason, CancellationToken ct = default)
    {
        return await UpdateAsync("""
            UPDATE pending_playback_reports
            SET status = @status, updated_utc = @now, next_attempt_utc = NULL, last_error = @error
            WHERE id = @id;
            """, command =>
        {
            command.Parameters.AddWithValue("@status", PlaybackReportStatus.Superseded.ToString());
            command.Parameters.AddWithValue("@now", PersistenceDatabase.ToDb(DateTime.UtcNow));
            command.Parameters.AddWithValue("@error", Truncate(SensitiveDataSanitizer.Redact(reason), 500));
            command.Parameters.AddWithValue("@id", id);
        }, ct).ConfigureAwait(false);
    }

    public int PruneAcknowledged(TimeSpan olderThan)
    {
        using var connection = TryOpen();
        if (connection is null) return 0;
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM pending_playback_reports
            WHERE status IN ('Acknowledged','PermanentFailure','Superseded') AND updated_utc < @cutoff;
            """;
        command.Parameters.AddWithValue("@cutoff", PersistenceDatabase.ToDb(DateTime.UtcNow - olderThan));
        return command.ExecuteNonQuery();
    }

    private async Task<PersistenceResult> UpdateAsync(string sql, Action<SqliteCommand> bind,
        CancellationToken ct)
    {
        await WriteGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var connection = TryOpen();
            if (connection is null)
                return PersistenceResult.Fail("Playback queue database is unavailable.", _database.LastError);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            bind(command);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return PersistenceResult.Ok();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("PlaybackQueue", "Could not update playback report: " + ex.Message);
            return PersistenceResult.Fail(ex.Message);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private static PendingPlaybackReport ReadReport(SqliteDataReader reader)
    {
        var kindText = reader.GetString(7);
        if (!Enum.TryParse<PlaybackReportKind>(kindText, true, out var kind))
            kind = PlaybackReportKind.Progress;
        return new PendingPlaybackReport
        {
            Id = reader.GetInt64(0),
            ProfileId = reader.GetString(1),
            ServerId = reader.IsDBNull(2) ? null : reader.GetString(2),
            UserId = reader.IsDBNull(3) ? null : reader.GetString(3),
            ItemId = reader.GetString(4),
            MediaSourceId = reader.IsDBNull(5) ? null : reader.GetString(5),
            PlaySessionId = reader.GetString(6),
            Kind = kind,
            EventName = reader.IsDBNull(8) ? null : reader.GetString(8),
            PositionTicks = reader.GetInt64(9),
            RunTimeTicks = reader.IsDBNull(10) ? null : reader.GetInt64(10),
            PlayMethod = reader.IsDBNull(11) ? null : reader.GetInt32(11),
            CanSeek = reader.GetInt32(12) != 0,
            IsPaused = reader.GetInt32(13) != 0,
            IsMuted = reader.GetInt32(14) != 0,
            Failed = reader.GetInt32(15) != 0,
            VolumeLevel = reader.IsDBNull(16) ? null : reader.GetInt32(16),
            AudioStreamIndex = reader.IsDBNull(17) ? null : reader.GetInt32(17),
            SubtitleStreamIndex = reader.IsDBNull(18) ? null : reader.GetInt32(18),
            Status = reader.GetString(19),
            AttemptCount = reader.GetInt32(20),
            CreatedUtc = PersistenceDatabase.FromDb(reader.GetString(21)),
            UpdatedUtc = PersistenceDatabase.FromDb(reader.GetString(22)),
            NextAttemptUtc = reader.IsDBNull(23) ? null : PersistenceDatabase.FromDb(reader.GetString(23)),
            LastError = reader.IsDBNull(24) ? null : reader.GetString(24),
            DedupeKey = reader.GetString(25)
        };
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
