# Standalone Media Server — Unified API Contract (v1)

This document is the single contract implemented by BOTH the Windows (.NET 8 / WPF)
and Android (Kotlin / Jetpack Compose) standalone media servers. Identical copies are
kept at `<Windows root>/server/API_CONTRACT.md` and `<Android root>/server/API_CONTRACT.md`.

## 1. Versioning and transport

- Canonical namespace: `/api/v1`.
- API version is reported by `apiVersion` = `"1.0"` in every server info payload.
- Transport: HTTP/1.1 on a configurable port (default `8098`; Android default `8098`).
- Default bind is all interfaces (`0.0.0.0`) for LAN access, with a **LAN-only client
  filter**: requests from source IPs outside RFC1918 / loopback / link-local are
  rejected with `403 NETWORK_RESTRICTED`. Public internet exposure is never automatic.
- All request/response bodies are UTF-8 JSON with camelCase field names.
- Dates are ISO-8601 UTC strings (`2026-12-27T12:00:00Z`).
- Durations, positions and timestamps in seconds are JSON numbers (double).
- Nullable fields are always present as `null` when unknown; **no metadata value is
  ever invented when extraction fails**.
- Authentication: `Authorization: Bearer <token>` on all endpoints except
  `GET /api/v1/system/info/public`, `POST /api/v1/setup/initialize`,
  `POST /api/v1/auth/login`, and browser static assets. For media elements
  (`<video>`, `<img>`), `?token=<token>` is accepted as an equivalent credential.
- Token is 32 cryptographically random bytes encoded base64url; only its SHA-256
  hash is stored in the server database.

### Consistent error response

Every non-2xx JSON response uses:

```json
{ "code": "UNAUTHORIZED", "message": "A valid bearer token is required." }
```

| HTTP | Code | Meaning |
|---|---|---|
| 400 | `BAD_REQUEST` | Malformed JSON, invalid field values |
| 401 | `UNAUTHORIZED` | Missing/invalid/expired token |
| 403 | `FORBIDDEN` | Authenticated user lacks permission / `NETWORK_RESTRICTED` |
| 404 | `NOT_FOUND` | Unknown resource |
| 409 | `CONFLICT` | Server already initialized, duplicate name, etc. |
| 410 | `MEDIA_UNAVAILABLE` | Registered folder/missing file is inaccessible |
| 413 | `PAYLOAD_TOO_LARGE` | Request body too large |
| 416 | `RANGE_NOT_SATISFIABLE` | Invalid byte range |
| 500 | `INTERNAL_ERROR` | Unexpected server error |

## 2. Data models (shared JSON field names)

### ServerInfo

```json
{
  "serverId": "uuid",
  "serverName": "Living Room",
  "apiVersion": "1.0",
  "version": "1.0.0",
  "platform": "windows" | "android",
  "initialized": true,
  "localNetworkOnly": true,
  "port": 8098,
  "lanAddresses": ["http://192.168.1.10:8098"]
}
```

### User

```json
{ "id": "uuid", "username": "admin", "isAdmin": true, "createdAt": "..." }
```

### RegisteredFolder

```json
{
  "id": "uuid",
  "name": "Movies",
  "reference": "D:\\Media\\Movies" | "content://com.android.externalstorage.documents/tree/primary%3AMovies",
  "kind": "path" | "saf",
  "permissionGranted": true,
  "available": true,
  "addedAt": "...",
  "lastCheckedAt": "..."
}
```

`reference` is the original path or SAF tree URI. **Media files are never copied
into server storage.** `available` is refreshed during scans and on folder access.

### Library

```json
{
  "id": "uuid",
  "name": "Movies",
  "type": "movies" | "tvshows" | "music" | "othervideos",
  "folderIds": ["uuid"],
  "createdAt": "..."
}
```

### MediaItem

```json
{
  "id": "uuid",
  "libraryId": "uuid",
  "folderId": "uuid",
  "title": "Film Name",
  "originalFileName": "Film.Name.2024.1080p.mkv",
  "filePath": "relative/or/opaque reference within registered folder",
  "fileReference": "full path or SAF document URI (never exposed as arbitrary API input)",
  "fileSize": 123456789,
  "mediaType": "video" | "audio",
  "container": "mkv",
  "durationSeconds": 600.0,
  "width": 1920,
  "height": 1080,
  "frameRate": 23.976,
  "videoCodec": "h264",
  "audioCodec": "aac",
  "bitrate": 4500000,
  "audioTracks": [ { "codec": "aac", "language": "eng", "channels": 6, "title": "..." } ],
  "subtitleTracks": [ { "codec": "srt", "language": "eng", "title": "..." } ],
  "dateModified": "2026-01-01T10:00:00Z",
  "seriesName": null,
  "seasonNumber": null,
  "episodeNumber": null,
  "artist": null,
  "album": null,
  "trackNumber": null,
  "artworkLandscape": false,
  "artworkPortrait": false,
  "artworkSourcePositionSeconds": null,
  "metadataProvider": "local" | "none",
  "metadataUpdatedAt": "...",
  "scanSignature": "path|size|lastModifiedUtcTicks",
  "unavailable": false
}
```

`fileReference` is server-internal; API consumers must only address media by `id`.

### ScanProgress

```json
{
  "scanId": "uuid",
  "libraryId": "uuid",
  "status": "queued" | "running" | "completed" | "completed_with_errors" | "failed",
  "currentLibrary": "Movies",
  "filesDiscovered": 42,
  "filesProcessed": 40,
  "filesRemaining": 2,
  "errors": 2,
  "errorDetails": ["..."],
  "completed": false,
  "startedAt": "...",
  "finishedAt": null
}
```

### ArtworkJob

```json
{
  "jobId": "uuid",
  "scope": "item" | "library",
  "targetId": "uuid",
  "status": "queued" | "running" | "completed" | "completed_with_errors" | "failed",
  "total": 10,
  "processed": 10,
  "succeeded": 9,
  "failed": 1,
  "errors": ["..."],
  "completed": true
}
```

### ArtworkRecord

```json
{
  "id": "uuid",
  "itemId": "uuid",
  "variant": "landscape" | "portrait",
  "filePath": "artwork/<uuid>_landscape.jpg",
  "width": 640,
  "height": 360,
  "bytes": 24100,
  "sourcePositionSeconds": 390.0,
  "generatedAt": "..."
}
```

## 3. Endpoints

### Public / setup / authentication

| Method | Path | Body / params | Response |
|---|---|---|---|
| GET | `/api/v1/system/info/public` | – | `ServerInfo` |
| POST | `/api/v1/setup/initialize` | `{serverName, username, password, confirmPassword, port?}` | `{token, user, server}`; `409 SERVER_ALREADY_INITIALIZED` if already initialized |
| POST | `/api/v1/auth/login` | `{username, password}` | `{token, user, server}` |
| POST | `/api/v1/auth/logout` | bearer | `204` (revokes presented token) |
| GET | `/api/v1/auth/me` | bearer | `User` |
| GET | `/api/v1/system/info` | bearer | `ServerInfo` |

Initialization validates: server name non-empty, username 3–64 chars
(`[A-Za-z0-9._-]`), password >= 8 chars, `password == confirmPassword`.
Creates the stable `serverId`, `server.json`, SQLite database, PBKDF2 admin account,
an initial session token, and starts listening.

### Folders (registered references, never copies)

| Method | Path | Body | Response |
|---|---|---|---|
| GET | `/api/v1/folders` | – | `{folders: [RegisteredFolder]}` |
| POST | `/api/v1/folders` | `{name, reference, kind}` | `201 RegisteredFolder` |
| DELETE | `/api/v1/folders/{id}` | – | `204` (removes folder references; indexed items remain flagged unavailable until next scan) |
| GET | `/api/v1/folders/{id}/availability` | – | `{id, available}` |

Android SAF folder registration takes `kind: "saf"` and a tree URI; the host calls
`takePersistableUriPermission` so access survives app/device restarts. Windows takes
`kind: "path"` and an absolute directory path.

### Libraries

| Method | Path | Body | Response |
|---|---|---|---|
| GET | `/api/v1/libraries` | – | `{libraries: [Library]}` |
| POST | `/api/v1/libraries` | `{name, type, folderIds[]}` | `201 Library` |
| GET | `/api/v1/libraries/{id}` | – | `Library` |
| PUT | `/api/v1/libraries/{id}` | `{name, type, folderIds[]}` | `Library` |
| DELETE | `/api/v1/libraries/{id}` | – | `204` |

### Scanning

| Method | Path | Body / params | Response |
|---|---|---|---|
| POST | `/api/v1/libraries/{id}/scan` | – | `202 {scanId}` (one active scan per library) |
| GET | `/api/v1/scans/{id}` | – | `ScanProgress` |
| GET | `/api/v1/scans` | – | `{scans: [ScanProgress]}` |

Scan steps: discover files in registered folders → skip unchanged via
`scanSignature` (path + size + last-modified) → extract technical metadata →
classify media type and TV/music hierarchy → insert/update `media_items` →
remove stale records for files no longer present → record per-file errors and
continue → update progress after each file. Missing folders mark their items
`unavailable = true` instead of deleting them.

### Media browsing

| Method | Path | Params | Response |
|---|---|---|---|
| GET | `/api/v1/items` | `libraryId?`, `type?`, `parentId?`, `search?`, `limit?`, `offset?` | `{items: [MediaItem], totalCount}` |
| GET | `/api/v1/libraries/{id}/items` | same except libraryId | `{items: [MediaItem], totalCount}` |
| GET | `/api/v1/items/{id}` | – | `MediaItem` |

### Manual artwork (never automatic on scan)

| Method | Path | Body | Response |
|---|---|---|---|
| POST | `/api/v1/items/{id}/artwork` | `{variant?: "landscape" \| "portrait"}` (absent = both) | `202 ArtworkJob` |
| POST | `/api/v1/libraries/{id}/artwork` | `{variant?: ...}` | `202 ArtworkJob` |
| GET | `/api/v1/artwork/jobs/{jobId}` | – | `ArtworkJob` |
| GET | `/api/v1/items/{id}/artwork` | `variant=landscape\|portrait`, `token?` | `image/jpeg` bytes (or `404 ARTWORK_NOT_FOUND`) |

For video-derived artwork: read duration, select frame at **65% of timeline**
(within the required 60–70% window, clamped to `[0, duration - 0.1]`), generate
landscape (640×360 max) and portrait (360×540 max) variants, resize/compress
JPEG to **<= 50 KB (51200 bytes)** where practical, store image files under the
server's private `artwork/` directory and metadata in the `artwork` table. Original
media is never modified. Extraction failure is reported in the job errors while the
media item and previous artwork are retained.

### Direct-play streaming

| Method | Path | Headers / params | Response |
|---|---|---|---|
| GET (HEAD) | `/api/v1/items/{id}/stream` | `Range: bytes=start-end`, `token?` | `200` or `206 Partial Content`, `Content-Type`, `Accept-Ranges: bytes`, `Content-Length`, `Content-Range`, `Content-Disposition: inline`, `X-Content-Type-Options: nosniff` |

Security: item id must resolve to an indexed `media_items` row belonging to an
existing library and an available registered folder; arbitrary filesystem paths
are never accepted. `410 MEDIA_UNAVAILABLE` for a missing or inaccessible source,
`416 RANGE_NOT_SATISFIABLE` for an invalid range. Multiple concurrent clients are
served on independent connections with independent file descriptors/streams. No
transcoding in v1 (foundation for future Direct Play / transcoding remains).

### Browser interface

| Method | Path | Response |
|---|---|---|
| GET | `/` or `/web/` | `text/html; charset=utf-8` |
| GET | `/web/app.js`, `/web/app.css` | static JS/CSS |

The browser UI uses only `/api/v1` endpoints with the same credentials, stores
the token in `sessionStorage`, and supports login, server info, library listing,
library details, media browsing, item details, artwork display and video playback.

### Emby-compatible client adapter (for existing Windows/Android launcher clients)

To let the existing launcher clients sign into and browse a standalone server
without maintaining a second incompatible client API, both servers also implement
this documented compatibility subset. It is a **thin translation layer over the
same database and `/api/v1` service methods** — never a separate database or auth.

| Method | Path | Notes |
|---|---|---|
| GET | `/System/Info/Public` | `{Id: serverId, ServerName, Version, ...}` |
| GET | `/System/Info` | authenticated; same identity |
| GET | `/System/Users` | `{Items: [UserDto]}` |
| POST | `/Users/AuthenticateByName` | `{Username, Pw}` → `{User: {Id, Name, ...}, AccessToken, ServerId}`; accepts `X-Emby-Token`, `X-Emby-Authorization`, or `Authorization: Bearer` |
| GET | `/Users/{userId}` | user DTO |
| GET | `/Users/{userId}/Views` | libraries mapped to Emby `CollectionType` (`movies`, `tvshows`, `music`, `other`) |
| GET | `/Users/{userId}/Items` | `ParentId`, `Recursive`, `IncludeItemTypes`, `StartIndex`, `Limit`, `SearchTerm` → `{Items: [...], TotalRecordCount}` |
| GET | `/Users/{userId}/Items/{itemId}` | item DTO |
| POST | `/Items/{itemId}/PlaybackInfo` | `{MediaSources: [{Id, Path: "/api/v1/items/{id}/stream", Protocol: "Http", ...}]}` |
| GET | `/Items/{itemId}/Images/Primary`, `/Items/{itemId}/Images/Thumb` | returns generated artwork JPEG (or `404` if not generated) |
| POST | `/Sessions/Playing`, `/Sessions/Playing/Progress`, `/Sessions/Playing/Stopped`, `/Library/Refresh` | `204` no-op (v1 does not implement playback reporting or scheduled refresh) |

## 4. Authentication and account model

- Single initial administrator account created during `/api/v1/setup/initialize`.
- Password storage: `pbkdf2_sha256$<iterations>$<base64 salt 16 bytes>$<base64 hash 32 bytes>`,
  210,000 iterations on both platforms, never plaintext.
- Verification uses constant-time byte comparison.
- Login returns a fresh opaque bearer token; server stores only `sha256(token)`,
  creation time, and expiry (default 90 days) in `auth_tokens`.
- Logout deletes the token hash row.
- All `/api/v1` operations except public info/setup/login require a valid,
  unexpired token; admin is required for configuration endpoints.

## 5. Compatibility rules

- JSON field names, enum values, error codes and endpoint paths are identical on
  Windows and Android.
- SQLite schema is identical (section 6 of `DATABASE_SCHEMA.md`) with a
  `schema_version` table; the schema is not a copied binary DB file across OSes.
- `serverId` is a UUID generated once at initialization and persisted in
  `server.json` and the `server_state` table.
