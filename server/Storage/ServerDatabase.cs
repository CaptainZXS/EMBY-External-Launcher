using System.Globalization;
using System.Text.Json;
using EmbyLauncher.Server.Models;
using Microsoft.Data.Sqlite;

namespace EmbyLauncher.Server.Storage;

/// <summary>
/// Portable, versioned SQLite store. The SQL statement set and schema version
/// match Android's ServerDatabase.kt so both implementations stay compatible.
/// </summary>
public sealed class ServerDatabase : IDisposable
{
    public const int SchemaVersion = 2;
    private readonly string _connectionString;
    private readonly object _writeLock = new();

    public string DatabasePath { get; }

    public ServerDatabase(string databasePath)
    {
        DatabasePath = databasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
        Migrate();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private void Migrate()
    {
        lock (_writeLock)
        {
            using var db = Open();
            using (var create = db.CreateCommand())
            {
                create.CommandText = @"CREATE TABLE IF NOT EXISTS schema_version (
    version INTEGER PRIMARY KEY,
    applied_at TEXT NOT NULL
);";
                create.ExecuteNonQuery();
            }

            long current;
            using (var version = db.CreateCommand())
            {
                version.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_version;";
                current = Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            if (current > SchemaVersion)
                throw new InvalidOperationException(
                    $"Server database schema v{current} is newer than supported v{SchemaVersion}.");
            if (current == SchemaVersion) return;

            using var tx = db.BeginTransaction();
            for (var v = (int)current + 1; v <= SchemaVersion; v++)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = MigrationSql(v);
                cmd.ExecuteNonQuery();
                using var insert = db.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = "INSERT INTO schema_version(version, applied_at) VALUES($v, $at);";
                insert.Parameters.AddWithValue("$v", v);
                insert.Parameters.AddWithValue("$at", UtcNow());
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private static string MigrationSql(int version) => version switch
    {
        1 => @"CREATE TABLE IF NOT EXISTS server_state (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS users (
    id TEXT PRIMARY KEY,
    username TEXT NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,
    is_admin INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS auth_tokens (
    token_hash TEXT PRIMARY KEY,
    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS registered_folders (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    reference TEXT NOT NULL,
    kind TEXT NOT NULL,
    permission_granted INTEGER NOT NULL DEFAULT 1,
    available INTEGER NOT NULL DEFAULT 1,
    added_at TEXT NOT NULL,
    last_checked_at TEXT
);
CREATE TABLE IF NOT EXISTS libraries (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    type TEXT NOT NULL,
    created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS library_folders (
    library_id TEXT NOT NULL REFERENCES libraries(id) ON DELETE CASCADE,
    folder_id TEXT NOT NULL REFERENCES registered_folders(id) ON DELETE CASCADE,
    PRIMARY KEY (library_id, folder_id)
);
CREATE TABLE IF NOT EXISTS media_items (
    id TEXT PRIMARY KEY,
    library_id TEXT NOT NULL REFERENCES libraries(id) ON DELETE CASCADE,
    folder_id TEXT NOT NULL REFERENCES registered_folders(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    original_file_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    file_reference TEXT NOT NULL,
    file_size INTEGER NOT NULL,
    media_type TEXT NOT NULL,
    container TEXT,
    duration_seconds REAL,
    width INTEGER,
    height INTEGER,
    frame_rate REAL,
    video_codec TEXT,
    audio_codec TEXT,
    bitrate INTEGER,
    audio_tracks_json TEXT,
    subtitle_tracks_json TEXT,
    date_modified TEXT,
    series_name TEXT,
    season_number INTEGER,
    episode_number INTEGER,
    artist TEXT,
    album TEXT,
    track_number INTEGER,
    metadata_provider TEXT NOT NULL DEFAULT 'none',
    metadata_updated_at TEXT,
    scan_signature TEXT NOT NULL,
    unavailable INTEGER NOT NULL DEFAULT 0,
    indexed_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_media_library ON media_items(library_id);
CREATE INDEX IF NOT EXISTS idx_media_signature ON media_items(scan_signature);
CREATE TABLE IF NOT EXISTS artwork (
    id TEXT PRIMARY KEY,
    item_id TEXT NOT NULL REFERENCES media_items(id) ON DELETE CASCADE,
    variant TEXT NOT NULL,
    file_path TEXT NOT NULL,
    width INTEGER,
    height INTEGER,
    bytes INTEGER,
    source_position_seconds REAL,
    generated_at TEXT NOT NULL,
    UNIQUE (item_id, variant)
);
CREATE TABLE IF NOT EXISTS scans (
    id TEXT PRIMARY KEY,
    library_id TEXT NOT NULL,
    status TEXT NOT NULL,
    current_library TEXT NOT NULL DEFAULT '',
    files_discovered INTEGER NOT NULL DEFAULT 0,
    files_processed INTEGER NOT NULL DEFAULT 0,
    files_remaining INTEGER NOT NULL DEFAULT 0,
    errors INTEGER NOT NULL DEFAULT 0,
    error_details_json TEXT NOT NULL DEFAULT '[]',
    started_at TEXT NOT NULL,
    finished_at TEXT
);
CREATE TABLE IF NOT EXISTS artwork_jobs (
    id TEXT PRIMARY KEY,
    scope TEXT NOT NULL,
    target_id TEXT NOT NULL,
    status TEXT NOT NULL,
    total INTEGER NOT NULL DEFAULT 0,
    processed INTEGER NOT NULL DEFAULT 0,
    succeeded INTEGER NOT NULL DEFAULT 0,
    failed INTEGER NOT NULL DEFAULT 0,
    errors_json TEXT NOT NULL DEFAULT '[]',
    started_at TEXT NOT NULL,
    finished_at TEXT
);",
            2 => @"CREATE TABLE IF NOT EXISTS user_item_data (
    user_id TEXT NOT NULL,
    item_id TEXT NOT NULL,
    played INTEGER NOT NULL DEFAULT 0,
    favorite INTEGER NOT NULL DEFAULT 0,
    position_seconds REAL NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (user_id, item_id)
);
CREATE INDEX IF NOT EXISTS idx_user_item_data_item ON user_item_data(item_id);",
        _ => throw new InvalidOperationException("Unknown migration " + version)
    };

    public static string UtcNow() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------- server state

    public void SetState(string key, string value)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO server_state(key, value) VALUES($k, $v)
ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetState(string key)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM server_state WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    // ------------------------------------------------------------------- users

    public UserDto? CreateAdmin(string username, string passwordHash)
    {
        var user = new UserDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Username = username,
            IsAdmin = true,
            CreatedAt = UtcNow()
        };
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO users(id, username, password_hash, is_admin, created_at)
VALUES($id, $u, $p, 1, $at);";
            cmd.Parameters.AddWithValue("$id", user.Id);
            cmd.Parameters.AddWithValue("$u", username);
            cmd.Parameters.AddWithValue("$p", passwordHash);
            cmd.Parameters.AddWithValue("$at", user.CreatedAt);
            cmd.ExecuteNonQuery();
        }
        return user;
    }

    public UserDto? FindUser(string username)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, username, password_hash, is_admin, created_at FROM users WHERE username = $u COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$u", username);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new UserDto
        {
            Id = reader.GetString(0),
            Username = reader.GetString(1),
            IsAdmin = reader.GetInt32(3) != 0,
            CreatedAt = reader.GetString(4)
        };
    }

    public string? GetPasswordHash(string username)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT password_hash FROM users WHERE username = $u COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$u", username);
        return cmd.ExecuteScalar() as string;
    }

    public UserDto? FindUserById(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, username, is_admin, created_at FROM users WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new UserDto
        {
            Id = reader.GetString(0),
            Username = reader.GetString(1),
            IsAdmin = reader.GetInt32(2) != 0,
            CreatedAt = reader.GetString(3)
        };
    }

    public int CountUsers()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM users;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Issues an in-process-only admin token for the integrated control panel.</summary>
    public string IssueLocalAdminToken(string tokenHash, DateTime expiresAt)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM users WHERE is_admin = 1 ORDER BY created_at LIMIT 1;";
        var adminId = cmd.ExecuteScalar() as string
            ?? throw new InvalidOperationException("No administrator account exists.");
        AddToken(tokenHash, adminId, expiresAt);
        return adminId;
    }

    // ------------------------------------------------------------------ tokens

    public void AddToken(string tokenHash, string userId, DateTime expiresAt)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO auth_tokens(token_hash, user_id, created_at, expires_at) VALUES($h, $u, $at, $ex);";
            cmd.Parameters.AddWithValue("$h", tokenHash);
            cmd.Parameters.AddWithValue("$u", userId);
            cmd.Parameters.AddWithValue("$at", UtcNow());
            cmd.Parameters.AddWithValue("$ex", expiresAt.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public UserDto? ValidateToken(string tokenHash)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT u.id, u.username, u.is_admin, u.created_at
FROM auth_tokens t JOIN users u ON u.id = t.user_id
WHERE t.token_hash = $h AND t.expires_at > $now;";
        cmd.Parameters.AddWithValue("$h", tokenHash);
        cmd.Parameters.AddWithValue("$now", UtcNow());
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new UserDto
        {
            Id = reader.GetString(0),
            Username = reader.GetString(1),
            IsAdmin = reader.GetInt32(2) != 0,
            CreatedAt = reader.GetString(3)
        };
    }

    public void RevokeToken(string tokenHash)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM auth_tokens WHERE token_hash = $h;";
            cmd.Parameters.AddWithValue("$h", tokenHash);
            cmd.ExecuteNonQuery();
        }
    }

    // ----------------------------------------------------------------- folders

    public List<RegisteredFolderDto> GetFolders()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT id, name, reference, kind, permission_granted, available, added_at, last_checked_at
FROM registered_folders ORDER BY added_at;";
        using var reader = cmd.ExecuteReader();
        var list = new List<RegisteredFolderDto>();
        while (reader.Read()) list.Add(ReadFolder(reader));
        return list;
    }

    public RegisteredFolderDto? GetFolder(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT id, name, reference, kind, permission_granted, available, added_at, last_checked_at
FROM registered_folders WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadFolder(reader) : null;
    }

    private static RegisteredFolderDto ReadFolder(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Name = r.GetString(1),
        Reference = r.GetString(2),
        Kind = r.GetString(3),
        PermissionGranted = r.GetInt32(4) != 0,
        Available = r.GetInt32(5) != 0,
        AddedAt = r.GetString(6),
        LastCheckedAt = r.IsDBNull(7) ? null : r.GetString(7)
    };

    public RegisteredFolderDto AddFolder(string name, string reference, string kind)
    {
        var dto = new RegisteredFolderDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Reference = reference,
            Kind = kind,
            PermissionGranted = true,
            Available = true,
            AddedAt = UtcNow()
        };
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO registered_folders(id, name, reference, kind, permission_granted, available, added_at)
VALUES($id, $n, $r, $k, 1, 1, $at);";
            cmd.Parameters.AddWithValue("$id", dto.Id);
            cmd.Parameters.AddWithValue("$n", dto.Name);
            cmd.Parameters.AddWithValue("$r", dto.Reference);
            cmd.Parameters.AddWithValue("$k", dto.Kind);
            cmd.Parameters.AddWithValue("$at", dto.AddedAt);
            cmd.ExecuteNonQuery();
        }
        return dto;
    }

    public void DeleteFolder(string id)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM registered_folders WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetFolderAvailability(string id, bool available)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"UPDATE registered_folders SET available = $a, last_checked_at = $at WHERE id = $id;";
            cmd.Parameters.AddWithValue("$a", available ? 1 : 0);
            cmd.Parameters.AddWithValue("$at", UtcNow());
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------------- libraries

    public List<LibraryDto> GetLibraries()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT l.id, l.name, l.type, l.created_at, lf.folder_id
FROM libraries l LEFT JOIN library_folders lf ON lf.library_id = l.id ORDER BY l.created_at;";
        using var reader = cmd.ExecuteReader();
        var map = new Dictionary<string, LibraryDto>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var id = reader.GetString(0);
            if (!map.TryGetValue(id, out var lib))
            {
                lib = new LibraryDto
                {
                    Id = id, Name = reader.GetString(1), Type = reader.GetString(2), CreatedAt = reader.GetString(3)
                };
                map[id] = lib;
            }
            if (!reader.IsDBNull(4)) lib.FolderIds.Add(reader.GetString(4));
        }
        return map.Values.ToList();
    }

    public LibraryDto? GetLibrary(string id) => GetLibraries().FirstOrDefault(l => l.Id == id);

    public LibraryDto AddLibrary(string name, string type, List<string> folderIds)
    {
        var lib = new LibraryDto
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Type = type,
            FolderIds = folderIds.Distinct(StringComparer.Ordinal).ToList(),
            CreatedAt = UtcNow()
        };
        lock (_writeLock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO libraries(id, name, type, created_at) VALUES($id, $n, $t, $at);";
                cmd.Parameters.AddWithValue("$id", lib.Id);
                cmd.Parameters.AddWithValue("$n", name);
                cmd.Parameters.AddWithValue("$t", type);
                cmd.Parameters.AddWithValue("$at", lib.CreatedAt);
                cmd.ExecuteNonQuery();
            }
            foreach (var fid in lib.FolderIds)
                InsertLibraryFolder(db, tx, lib.Id, fid);
            tx.Commit();
        }
        return lib;
    }

    public LibraryDto? UpdateLibrary(string id, string name, string type, List<string> folderIds)
    {
        if (GetLibrary(id) is null) return null;
        lock (_writeLock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE libraries SET name = $n, type = $t WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$n", name);
                cmd.Parameters.AddWithValue("$t", type);
                cmd.ExecuteNonQuery();
            }
            using (var del = db.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM library_folders WHERE library_id = $id;";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }
            foreach (var fid in folderIds.Distinct(StringComparer.Ordinal))
                InsertLibraryFolder(db, tx, id, fid);
            tx.Commit();
        }
        return GetLibrary(id);
    }

    private static void InsertLibraryFolder(SqliteConnection db, SqliteTransaction tx, string libraryId, string folderId)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO library_folders(library_id, folder_id) VALUES($l, $f);";
        cmd.Parameters.AddWithValue("$l", libraryId);
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.ExecuteNonQuery();
    }

    public bool DeleteLibrary(string id)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM libraries WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    // ------------------------------------------------------------- media items

    public MediaItemDto? GetMediaItem(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT m.*,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'landscape') AS has_land,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'portrait') AS has_port,
            (SELECT source_position_seconds FROM artwork a WHERE a.item_id = m.id LIMIT 1) AS art_pos
FROM media_items m WHERE m.id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadMediaItem(reader) : null;
    }

    public List<MediaItemDto> GetMediaItems(string? libraryId = null, string? mediaType = null,
        string? parentId = null, string? search = null, int limit = 500, int offset = 0)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        var where = new List<string>();
        if (!string.IsNullOrWhiteSpace(libraryId))
        {
            where.Add("m.library_id = $lib");
            cmd.Parameters.AddWithValue("$lib", libraryId);
        }
        if (!string.IsNullOrWhiteSpace(mediaType))
        {
            where.Add("m.media_type = $type");
            cmd.Parameters.AddWithValue("$type", mediaType);
        }
        if (!string.IsNullOrWhiteSpace(parentId))
        {
            where.Add("(m.series_name = $parent OR m.artist = $parent OR m.album = $parent)");
            cmd.Parameters.AddWithValue("$parent", parentId);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            where.Add("(m.title LIKE $q OR m.original_file_name LIKE $q OR COALESCE(m.series_name,'') LIKE $q OR COALESCE(m.artist,'') LIKE $q)");
            cmd.Parameters.AddWithValue("$q", "%" + search + "%");
        }
        var clause = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : string.Empty;
        cmd.CommandText = @"SELECT m.*,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'landscape') AS has_land,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'portrait') AS has_port,
            (SELECT source_position_seconds FROM artwork a WHERE a.item_id = m.id LIMIT 1) AS art_pos
FROM media_items m" + clause + " ORDER BY m.title COLLATE NOCASE LIMIT $lim OFFSET $off;";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 5000));
        cmd.Parameters.AddWithValue("$off", Math.Max(0, offset));
        using var reader = cmd.ExecuteReader();
        var list = new List<MediaItemDto>();
        while (reader.Read()) list.Add(ReadMediaItem(reader));
        return list;
    }

    public List<MediaItemDto> GetLatestMediaItems(string? libraryId, int limit)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT m.*,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'landscape') AS has_land,
            (SELECT COUNT(*) FROM artwork a WHERE a.item_id = m.id AND a.variant = 'portrait') AS has_port,
            (SELECT source_position_seconds FROM artwork a WHERE a.item_id = m.id LIMIT 1) AS art_pos
FROM media_items m" + (libraryId is null ? string.Empty : " WHERE m.library_id = $lib") +
            " ORDER BY m.indexed_at DESC LIMIT $lim;";
        if (libraryId is not null) cmd.Parameters.AddWithValue("$lib", libraryId);
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));
        using var reader = cmd.ExecuteReader();
        var list = new List<MediaItemDto>();
        while (reader.Read()) list.Add(ReadMediaItem(reader));
        return list;
    }

    public List<(MediaItemDto Item, UserItemDataDto Data)> GetResumeItems(string userId, string? mediaType, int limit)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT m.id FROM user_item_data d JOIN media_items m ON m.id = d.item_id
WHERE d.user_id = $u AND d.position_seconds > 1 AND d.played = 0" +
            (mediaType is null ? string.Empty : " AND m.media_type = $t") +
            " ORDER BY d.updated_at DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$u", userId);
        if (mediaType is not null) cmd.Parameters.AddWithValue("$t", mediaType);
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 100));
        var ids = new List<string>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) ids.Add(reader.GetString(0));
        var result = new List<(MediaItemDto, UserItemDataDto)>();
        foreach (var id in ids)
        {
            var item = GetMediaItem(id);
            if (item is not null) result.Add((item, GetUserItemData(userId, id)));
        }
        return result;
    }

    public int CountMediaItems(string? libraryId = null)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = libraryId is null
            ? "SELECT COUNT(*) FROM media_items;"
            : "SELECT COUNT(*) FROM media_items WHERE library_id = $lib;";
        if (libraryId is not null) cmd.Parameters.AddWithValue("$lib", libraryId);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static MediaItemDto ReadMediaItem(SqliteDataReader r)
    {
        var item = new MediaItemDto
        {
            Id = r.GetString(r.GetOrdinal("id")),
            LibraryId = r.GetString(r.GetOrdinal("library_id")),
            FolderId = r.GetString(r.GetOrdinal("folder_id")),
            Title = r.GetString(r.GetOrdinal("title")),
            OriginalFileName = r.GetString(r.GetOrdinal("original_file_name")),
            FilePath = r.GetString(r.GetOrdinal("file_path")),
            FileReference = r.GetString(r.GetOrdinal("file_reference")),
            FileSize = r.GetInt64(r.GetOrdinal("file_size")),
            MediaType = r.GetString(r.GetOrdinal("media_type")),
            Container = NullString(r, "container"),
            DurationSeconds = NullDouble(r, "duration_seconds"),
            Width = NullInt(r, "width"),
            Height = NullInt(r, "height"),
            FrameRate = NullDouble(r, "frame_rate"),
            VideoCodec = NullString(r, "video_codec"),
            AudioCodec = NullString(r, "audio_codec"),
            Bitrate = NullLong(r, "bitrate"),
            AudioTracks = ParseTracks(NullString(r, "audio_tracks_json")),
            SubtitleTracks = ParseTracks(NullString(r, "subtitle_tracks_json")),
            DateModified = NullString(r, "date_modified"),
            SeriesName = NullString(r, "series_name"),
            SeasonNumber = NullInt(r, "season_number"),
            EpisodeNumber = NullInt(r, "episode_number"),
            Artist = NullString(r, "artist"),
            Album = NullString(r, "album"),
            TrackNumber = NullInt(r, "track_number"),
            MetadataProvider = r.GetString(r.GetOrdinal("metadata_provider")),
            MetadataUpdatedAt = NullString(r, "metadata_updated_at"),
            ScanSignature = r.GetString(r.GetOrdinal("scan_signature")),
            Unavailable = r.GetInt32(r.GetOrdinal("unavailable")) != 0,
            ArtworkLandscape = r.GetInt32(r.GetOrdinal("has_land")) > 0,
            ArtworkPortrait = r.GetInt32(r.GetOrdinal("has_port")) > 0,
            ArtworkSourcePositionSeconds = NullDouble(r, "art_pos")
        };
        return item;
    }

    private static List<TrackDto>? ParseTracks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return ServerJson.Deserialize<List<TrackDto>>(json); }
        catch { return null; }
    }

    private static string? NullString(SqliteDataReader r, string name)
    {
        var i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }
    private static int? NullInt(SqliteDataReader r, string name)
    {
        var i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : r.GetInt32(i);
    }
    private static long? NullLong(SqliteDataReader r, string name)
    {
        var i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : r.GetInt64(i);
    }
    private static double? NullDouble(SqliteDataReader r, string name)
    {
        var i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : r.GetDouble(i);
    }

    /// <summary>Upserts a scanned media item; existing artwork and id survive unchanged files.</summary>
    public void UpsertMediaItem(MediaItemDto item)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO media_items(
    id, library_id, folder_id, title, original_file_name, file_path, file_reference, file_size,
    media_type, container, duration_seconds, width, height, frame_rate, video_codec, audio_codec,
    bitrate, audio_tracks_json, subtitle_tracks_json, date_modified, series_name, season_number,
    episode_number, artist, album, track_number, metadata_provider, metadata_updated_at,
    scan_signature, unavailable, indexed_at)
VALUES($id,$lib,$fid,$title,$orig,$path,$ref,$size,$mtype,$container,$dur,$w,$h,$fps,$vcodec,$acodec,
    $bitrate,$atracks,$stracks,$mod,$series,$season,$ep,$artist,$album,$track,$provider,$mupd,$sig,0,$idx)
ON CONFLICT(id) DO UPDATE SET
    library_id=excluded.library_id, folder_id=excluded.folder_id, title=excluded.title,
    original_file_name=excluded.original_file_name, file_path=excluded.file_path,
    file_reference=excluded.file_reference, file_size=excluded.file_size, media_type=excluded.media_type,
    container=excluded.container, duration_seconds=excluded.duration_seconds, width=excluded.width,
    height=excluded.height, frame_rate=excluded.frame_rate, video_codec=excluded.video_codec,
    audio_codec=excluded.audio_codec, bitrate=excluded.bitrate, audio_tracks_json=excluded.audio_tracks_json,
    subtitle_tracks_json=excluded.subtitle_tracks_json, date_modified=excluded.date_modified,
    series_name=excluded.series_name, season_number=excluded.season_number,
    episode_number=excluded.episode_number, artist=excluded.artist, album=excluded.album,
    track_number=excluded.track_number, metadata_provider=excluded.metadata_provider,
    metadata_updated_at=excluded.metadata_updated_at, scan_signature=excluded.scan_signature,
    unavailable=0, indexed_at=excluded.indexed_at;";
            AddItemParameters(cmd, item);
            cmd.ExecuteNonQuery();
        }
    }

    private static void AddItemParameters(SqliteCommand cmd, MediaItemDto item)
    {
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$lib", item.LibraryId);
        cmd.Parameters.AddWithValue("$fid", item.FolderId);
        cmd.Parameters.AddWithValue("$title", item.Title);
        cmd.Parameters.AddWithValue("$orig", item.OriginalFileName);
        cmd.Parameters.AddWithValue("$path", item.FilePath);
        cmd.Parameters.AddWithValue("$ref", item.FileReference);
        cmd.Parameters.AddWithValue("$size", item.FileSize);
        cmd.Parameters.AddWithValue("$mtype", item.MediaType);
        cmd.Parameters.AddWithValue("$container", (object?)item.Container ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", (object?)item.DurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$w", (object?)item.Width ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$h", (object?)item.Height ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fps", (object?)item.FrameRate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$vcodec", (object?)item.VideoCodec ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$acodec", (object?)item.AudioCodec ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bitrate", (object?)item.Bitrate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$atracks", (object?)(item.AudioTracks is null ? null : ServerJson.Serialize(item.AudioTracks)) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stracks", (object?)(item.SubtitleTracks is null ? null : ServerJson.Serialize(item.SubtitleTracks)) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$mod", (object?)item.DateModified ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$series", (object?)item.SeriesName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$season", (object?)item.SeasonNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ep", (object?)item.EpisodeNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$artist", (object?)item.Artist ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$album", (object?)item.Album ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$track", (object?)item.TrackNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$provider", item.MetadataProvider);
        cmd.Parameters.AddWithValue("$mupd", (object?)item.MetadataUpdatedAt ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sig", item.ScanSignature);
        cmd.Parameters.AddWithValue("$idx", UtcNow());
    }

    public HashSet<string> GetSignaturesForLibrary(string libraryId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT scan_signature FROM media_items WHERE library_id = $lib;";
        cmd.Parameters.AddWithValue("$lib", libraryId);
        using var reader = cmd.ExecuteReader();
        var set = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read()) set.Add(reader.GetString(0));
        return set;
    }

    public void MarkLibraryItemsMissing(string libraryId, HashSet<string> seenSignatures)
    {
        var existing = GetSignaturesForLibrary(libraryId);
        var missing = existing.Except(seenSignatures, StringComparer.Ordinal).ToList();
        if (missing.Count == 0) return;
        lock (_writeLock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            foreach (var sig in missing)
            {
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE media_items SET unavailable = 1 WHERE library_id = $lib AND scan_signature = $sig;";
                cmd.Parameters.AddWithValue("$lib", libraryId);
                cmd.Parameters.AddWithValue("$sig", sig);
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void MarkFolderItemsUnavailable(string folderId, bool unavailable)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "UPDATE media_items SET unavailable = $u WHERE folder_id = $fid;";
            cmd.Parameters.AddWithValue("$u", unavailable ? 1 : 0);
            cmd.Parameters.AddWithValue("$fid", folderId);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------- user item data

    public UserItemDataDto GetUserItemData(string userId, string itemId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT item_id, played, favorite, position_seconds, updated_at
FROM user_item_data WHERE user_id = $u AND item_id = $i;";
        cmd.Parameters.AddWithValue("$u", userId);
        cmd.Parameters.AddWithValue("$i", itemId);
        using var reader = cmd.ExecuteReader();
        if (reader.Read()) return ReadUserItemData(reader);
        return new UserItemDataDto { ItemId = itemId };
    }

    public Dictionary<string, UserItemDataDto> GetUserItemDataMap(string userId)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT item_id, played, favorite, position_seconds, updated_at
FROM user_item_data WHERE user_id = $u;";
        cmd.Parameters.AddWithValue("$u", userId);
        using var reader = cmd.ExecuteReader();
        var map = new Dictionary<string, UserItemDataDto>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var data = ReadUserItemData(reader);
            map[data.ItemId] = data;
        }
        return map;
    }

    private static UserItemDataDto ReadUserItemData(SqliteDataReader r) => new()
    {
        ItemId = r.GetString(0),
        Played = r.GetInt32(1) != 0,
        Favorite = r.GetInt32(2) != 0,
        PositionSeconds = r.GetDouble(3),
        UpdatedAt = r.GetString(4)
    };

    /// <summary>Upserts playback position and/or played/favorite flags for a user's item.</summary>
    public UserItemDataDto UpsertUserItemData(string userId, string itemId, double? positionSeconds = null,
        bool? played = null, bool? favorite = null)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            var current = new UserItemDataDto { ItemId = itemId };
            using (var read = db.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT played, favorite, position_seconds FROM user_item_data WHERE user_id = $u AND item_id = $i;";
                read.Parameters.AddWithValue("$u", userId);
                read.Parameters.AddWithValue("$i", itemId);
                using var reader = read.ExecuteReader();
                if (reader.Read())
                {
                    current.Played = reader.GetInt32(0) != 0;
                    current.Favorite = reader.GetInt32(1) != 0;
                    current.PositionSeconds = reader.GetDouble(2);
                }
            }
            if (positionSeconds.HasValue) current.PositionSeconds = Math.Max(0, positionSeconds.Value);
            if (played.HasValue) current.Played = played.Value;
            if (favorite.HasValue) current.Favorite = favorite.Value;
            if (played == true) current.PositionSeconds = 0;
            current.UpdatedAt = UtcNow();
            using (var write = db.CreateCommand())
            {
                write.Transaction = tx;
                write.CommandText = @"INSERT INTO user_item_data(user_id, item_id, played, favorite, position_seconds, updated_at)
VALUES($u, $i, $p, $f, $pos, $at)
ON CONFLICT(user_id, item_id) DO UPDATE SET played = excluded.played, favorite = excluded.favorite,
    position_seconds = excluded.position_seconds, updated_at = excluded.updated_at;";
                write.Parameters.AddWithValue("$u", userId);
                write.Parameters.AddWithValue("$i", itemId);
                write.Parameters.AddWithValue("$p", current.Played ? 1 : 0);
                write.Parameters.AddWithValue("$f", current.Favorite ? 1 : 0);
                write.Parameters.AddWithValue("$pos", current.PositionSeconds);
                write.Parameters.AddWithValue("$at", current.UpdatedAt);
                write.ExecuteNonQuery();
            }
            tx.Commit();
            return current;
        }
    }

    // ---------------------------------------------------------------- artwork

    public ArtworkRecordDto? GetArtwork(string itemId, string variant)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = @"SELECT id, item_id, variant, file_path, width, height, bytes,
    source_position_seconds, generated_at FROM artwork WHERE item_id = $id AND variant = $v;";
        cmd.Parameters.AddWithValue("$id", itemId);
        cmd.Parameters.AddWithValue("$v", variant);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new ArtworkRecordDto
        {
            Id = reader.GetString(0),
            ItemId = reader.GetString(1),
            Variant = reader.GetString(2),
            FilePath = reader.GetString(3),
            Width = reader.IsDBNull(4) ? null : reader.GetInt32(4),
            Height = reader.IsDBNull(5) ? null : reader.GetInt32(5),
            Bytes = reader.IsDBNull(6) ? null : reader.GetInt64(6),
            SourcePositionSeconds = reader.IsDBNull(7) ? null : reader.GetDouble(7),
            GeneratedAt = reader.GetString(8)
        };
    }

    public void UpsertArtwork(ArtworkRecordDto record)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO artwork(id, item_id, variant, file_path, width, height, bytes,
    source_position_seconds, generated_at) VALUES($id,$item,$v,$path,$w,$h,$b,$pos,$at)
ON CONFLICT(item_id, variant) DO UPDATE SET
    file_path=excluded.file_path, width=excluded.width, height=excluded.height, bytes=excluded.bytes,
    source_position_seconds=excluded.source_position_seconds, generated_at=excluded.generated_at;";
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$item", record.ItemId);
            cmd.Parameters.AddWithValue("$v", record.Variant);
            cmd.Parameters.AddWithValue("$path", record.FilePath);
            cmd.Parameters.AddWithValue("$w", (object?)record.Width ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$h", (object?)record.Height ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$b", (object?)record.Bytes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$pos", (object?)record.SourcePositionSeconds ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$at", record.GeneratedAt);
            cmd.ExecuteNonQuery();
        }
    }

    // ----------------------------------------------------------- scans / jobs

    public void UpsertScan(ScanProgressDto scan)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO scans(id, library_id, status, current_library, files_discovered,
    files_processed, files_remaining, errors, error_details_json, started_at, finished_at)
VALUES($id,$lib,$status,$cur,$disc,$proc,$rem,$err,$details,$start,$fin)
ON CONFLICT(id) DO UPDATE SET
    status=excluded.status, current_library=excluded.current_library,
    files_discovered=excluded.files_discovered, files_processed=excluded.files_processed,
    files_remaining=excluded.files_remaining, errors=excluded.errors,
    error_details_json=excluded.error_details_json, finished_at=excluded.finished_at;";
            cmd.Parameters.AddWithValue("$id", scan.ScanId);
            cmd.Parameters.AddWithValue("$lib", scan.LibraryId);
            cmd.Parameters.AddWithValue("$status", scan.Status);
            cmd.Parameters.AddWithValue("$cur", scan.CurrentLibrary);
            cmd.Parameters.AddWithValue("$disc", scan.FilesDiscovered);
            cmd.Parameters.AddWithValue("$proc", scan.FilesProcessed);
            cmd.Parameters.AddWithValue("$rem", scan.FilesRemaining);
            cmd.Parameters.AddWithValue("$err", scan.Errors);
            cmd.Parameters.AddWithValue("$details", ServerJson.Serialize(scan.ErrorDetails));
            cmd.Parameters.AddWithValue("$start", scan.StartedAt);
            cmd.Parameters.AddWithValue("$fin", (object?)scan.FinishedAt ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public ScanProgressDto? GetScan(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM scans WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadScan(reader) : null;
    }

    public List<ScanProgressDto> GetScans()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM scans ORDER BY started_at DESC LIMIT 50;";
        using var reader = cmd.ExecuteReader();
        var list = new List<ScanProgressDto>();
        while (reader.Read()) list.Add(ReadScan(reader));
        return list;
    }

    private static ScanProgressDto ReadScan(SqliteDataReader r)
    {
        var errors = r.GetString(r.GetOrdinal("error_details_json"));
        List<string> details;
        try { details = ServerJson.Deserialize<List<string>>(errors) ?? new(); }
        catch { details = new(); }
        var status = r.GetString(r.GetOrdinal("status"));
        return new ScanProgressDto
        {
            ScanId = r.GetString(r.GetOrdinal("id")),
            LibraryId = r.GetString(r.GetOrdinal("library_id")),
            Status = status,
            CurrentLibrary = r.GetString(r.GetOrdinal("current_library")),
            FilesDiscovered = r.GetInt32(r.GetOrdinal("files_discovered")),
            FilesProcessed = r.GetInt32(r.GetOrdinal("files_processed")),
            FilesRemaining = r.GetInt32(r.GetOrdinal("files_remaining")),
            Errors = r.GetInt32(r.GetOrdinal("errors")),
            ErrorDetails = details,
            Completed = status is "completed" or "completed_with_errors" or "failed",
            StartedAt = r.GetString(r.GetOrdinal("started_at")),
            FinishedAt = NullString(r, "finished_at")
        };
    }

    public void UpsertArtworkJob(ArtworkJobDto job)
    {
        lock (_writeLock)
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = @"INSERT INTO artwork_jobs(id, scope, target_id, status, total, processed,
    succeeded, failed, errors_json, started_at, finished_at)
VALUES($id,$scope,$target,$status,$total,$proc,$ok,$fail,$err,$start,$fin)
ON CONFLICT(id) DO UPDATE SET status=excluded.status, processed=excluded.processed,
    succeeded=excluded.succeeded, failed=excluded.failed, errors_json=excluded.errors_json,
    finished_at=excluded.finished_at;";
            cmd.Parameters.AddWithValue("$id", job.JobId);
            cmd.Parameters.AddWithValue("$scope", job.Scope);
            cmd.Parameters.AddWithValue("$target", job.TargetId);
            cmd.Parameters.AddWithValue("$status", job.Status);
            cmd.Parameters.AddWithValue("$total", job.Total);
            cmd.Parameters.AddWithValue("$proc", job.Processed);
            cmd.Parameters.AddWithValue("$ok", job.Succeeded);
            cmd.Parameters.AddWithValue("$fail", job.Failed);
            cmd.Parameters.AddWithValue("$err", ServerJson.Serialize(job.Errors));
            cmd.Parameters.AddWithValue("$start", UtcNow());
            cmd.Parameters.AddWithValue("$fin", (object?)(job.Completed ? UtcNow() : null) ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public ArtworkJobDto? GetArtworkJob(string id)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM artwork_jobs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        List<string> errors;
        try { errors = ServerJson.Deserialize<List<string>>(reader.GetString(reader.GetOrdinal("errors_json"))) ?? new(); }
        catch { errors = new(); }
        var status = reader.GetString(reader.GetOrdinal("status"));
        return new ArtworkJobDto
        {
            JobId = reader.GetString(reader.GetOrdinal("id")),
            Scope = reader.GetString(reader.GetOrdinal("scope")),
            TargetId = reader.GetString(reader.GetOrdinal("target_id")),
            Status = status,
            Total = reader.GetInt32(reader.GetOrdinal("total")),
            Processed = reader.GetInt32(reader.GetOrdinal("processed")),
            Succeeded = reader.GetInt32(reader.GetOrdinal("succeeded")),
            Failed = reader.GetInt32(reader.GetOrdinal("failed")),
            Errors = errors,
            Completed = status is "completed" or "completed_with_errors" or "failed"
        };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
