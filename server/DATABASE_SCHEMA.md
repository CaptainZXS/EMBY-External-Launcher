# Standalone Media Server — Portable Database Schema (v1)

Both implementations use a **portable SQLite v3** database with the exact same
logical schema, column names, types and `schema_version` migration strategy.
Database files are NOT copied between Windows and Android; the portable schema
allows either implementation to read/write compatible records and lets a future
sync/import feature exchange data safely.

- Windows default location: `<data root>/server/server.db` (with `server.json`
  config and `artwork/` in `<data root>/server/`).
- Android default location: `<app.filesDir>/server/server.db` (with `server.json`
  config and `artwork/` in `<app.filesDir>/server/`).
- Journal mode: WAL where supported; foreign keys ON where supported.
- `schema_version`: `(version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL)`.
  Current version = **2**; migrations are additive and idempotent.

```sql
CREATE TABLE IF NOT EXISTS schema_version (
    version INTEGER PRIMARY KEY,
    applied_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS server_state (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);
-- keys: serverId, serverName, initializedAt, apiVersion, localNetworkOnly, port

CREATE TABLE IF NOT EXISTS users (
    id TEXT PRIMARY KEY,
    username TEXT NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,      -- pbkdf2_sha256$iterations$saltB64$hashB64
    is_admin INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS auth_tokens (
    token_hash TEXT PRIMARY KEY,      -- sha256(token) hex/base64; plaintext never stored
    user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS registered_folders (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    reference TEXT NOT NULL,          -- absolute path (windows) or SAF tree URI (android)
    kind TEXT NOT NULL,               -- 'path' | 'saf'
    permission_granted INTEGER NOT NULL DEFAULT 1,
    available INTEGER NOT NULL DEFAULT 1,
    added_at TEXT NOT NULL,
    last_checked_at TEXT
);

CREATE TABLE IF NOT EXISTS libraries (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    type TEXT NOT NULL,               -- 'movies' | 'tvshows' | 'music' | 'othervideos'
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
    file_path TEXT NOT NULL,          -- relative path within folder or SAF document ID/URI
    file_reference TEXT NOT NULL,     -- full path or SAF document URI; server-internal
    file_size INTEGER NOT NULL,
    media_type TEXT NOT NULL,         -- 'video' | 'audio'
    container TEXT,
    duration_seconds REAL,
    width INTEGER,
    height INTEGER,
    frame_rate REAL,
    video_codec TEXT,
    audio_codec TEXT,
    bitrate INTEGER,
    audio_tracks_json TEXT,           -- JSON array; body is extensible for future providers
    subtitle_tracks_json TEXT,        -- JSON array
    date_modified TEXT,
    series_name TEXT,
    season_number INTEGER,
    episode_number INTEGER,
    artist TEXT,
    album TEXT,
    track_number INTEGER,
    metadata_provider TEXT NOT NULL DEFAULT 'none', -- 'local' | 'none' | future provider id
    metadata_updated_at TEXT,
    scan_signature TEXT NOT NULL,     -- path|size|lastModifiedUtcTicks
    unavailable INTEGER NOT NULL DEFAULT 0,
    indexed_at TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_media_library ON media_items(library_id);
CREATE INDEX IF NOT EXISTS idx_media_signature ON media_items(scan_signature);

CREATE TABLE IF NOT EXISTS artwork (
    id TEXT PRIMARY KEY,
    item_id TEXT NOT NULL REFERENCES media_items(id) ON DELETE CASCADE,
    variant TEXT NOT NULL,            -- 'landscape' | 'portrait'
    file_path TEXT NOT NULL,          -- relative to server artwork directory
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
    scope TEXT NOT NULL,              -- 'item' | 'library'
    target_id TEXT NOT NULL,
    status TEXT NOT NULL,
    total INTEGER NOT NULL DEFAULT 0,
    processed INTEGER NOT NULL DEFAULT 0,
    succeeded INTEGER NOT NULL DEFAULT 0,
    failed INTEGER NOT NULL DEFAULT 0,
    errors_json TEXT NOT NULL DEFAULT '[]',
    started_at TEXT NOT NULL,
    finished_at TEXT
);
```

## Migration policy

1. On startup, `CREATE TABLE IF NOT EXISTS schema_version`, then read `MAX(version)`.
2. Apply migrations sequentially for every version greater than the stored one
   inside a transaction; never drop or recreate existing tables.
3. Insert the applied version into `schema_version` after each migration.
4. Unknown future schema versions are refused with an explicit error instead of
   silently creating a second incompatible database.

## Extensibility for external metadata providers

`media_items` stores raw locally-extracted technical fields plus
`metadata_provider` and `metadata_updated_at`. A future provider (TMDB, MusicBrainz,
etc.) can add rows in a separate `external_metadata` table keyed by `item_id` and
`provider` without changing the core streaming/scanning tables. Track/stream details
are JSON arrays so new fields can be added without a schema break.

## Migration v2 (Android client integration)

`sql
CREATE TABLE IF NOT EXISTS user_item_data (
    user_id TEXT NOT NULL,
    item_id TEXT NOT NULL,
    played INTEGER NOT NULL DEFAULT 0,
    favorite INTEGER NOT NULL DEFAULT 0,
    position_seconds REAL NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (user_id, item_id)
);
CREATE INDEX IF NOT EXISTS idx_user_item_data_item ON user_item_data(item_id);
`

Stores per-user playback position, played and favorite state. It feeds Emby-compatible
UserData, Continue Watching (/Users/{id}/Items/Resume) and favorites filtering, and is
updated by POST /Sessions/Playing*, FavoriteItems and PlayedItems.