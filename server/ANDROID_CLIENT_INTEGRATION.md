# Android Client Integration with Standalone Media Server

## API compatibility report (Android client → standalone server)

The Android application's complete media stack (`EmbyRepository`, `ShortsRepository`,
`PlaybackResolver`, `PlayerActivity`, `ArtworkStore`, `OfflineSyncEngine`) talks to one
server-agnostic Emby-compatible REST surface. The standalone server (Windows host and
Android host, schema v2) implements that surface so every screen works against either
an Emby server or a standalone server without per-screen integrations.

| Android capability | Endpoint(s) | Standalone server |
|---|---|---|
| Server probe / identity | `GET /System/Info/Public` | ✅ returns `ProductName: "Standalone Media Server"`, `ServerType: "standalone"`, `Platform` |
| UDP LAN discovery | UDP 7359 `who is EmbyServer?` | ✅ best-effort responder with `Address`, `Id`, `Name`, `ServerType` |
| Login / restore | `POST /Users/AuthenticateByName`, `GET /Users/{id}`, `POST /Sessions/Logout` | ✅ |
| Libraries | `GET /Users/{id}/Views` | ✅ real library list |
| Home (fallback sections) | `GET /Users/{id}/Items/Resume`, `/Items/Latest`, `/Shows/NextUp`, `/Items?Filters=IsFavorite` | ✅ Resume persisted, Latest by indexed time, NextUp empty, favorites persisted |
| Home (server-driven) | `GET /Users/{id}/HomeSections` | 404 → Android uses its documented fallback (no mock data) |
| Library browsing / Search | `GET /Users/{id}/Items` (`ParentId`, `Recursive`, `IncludeItemTypes`, `SearchTerm`, `SortBy`, `StartIndex`, `Limit`) | ✅ filtered & sorted |
| Media details | `GET /Users/{id}/Items/{id}` | ✅ full metadata, streams, UserData, artwork tags |
| TV hierarchy helpers | `/Shows/{id}/Seasons`, `/Episodes`, `/Items/{id}/Similar` | ✅ valid empty results; episode items remain browsable directly |
| Artwork | `GET /Items/{id}/Images/{type}` (`X-Emby-Token` or `api_key`) | ✅ server-generated JPEG (landscape/portrait) |
| Playback negotiation | `POST /Items/{id}/PlaybackInfo` | ✅ `MediaSources` with `Path` + `DirectStreamUrl` |
| Direct playback / seek | `GET /api/v1/items/{id}/stream`, `/Videos/{id}/stream.*`, `/Audio/{id}/universal` with Range + token | ✅ 200/206 Range, seek |
| Playback reporting | `POST /Sessions/Playing`, `/Progress`, `/Stopped` | ✅ persists position/played per user (Continue Watching, Played state) |
| Favorites / Played | `POST/DELETE /Users/{id}/FavoriteItems/{id}`, `/PlayedItems/{id}` | ✅ persisted in `user_item_data` |
| Library refresh | `POST /Library/Refresh` | ✅ starts background rescans |
| Filters metadata | `GET /Items/Filters`, `/Genres` | ✅ valid empty structures |
| WebSocket events | `/embywebsocket` | 404 NOT_IMPLEMENTED (v1); clients continue with polling/refresh |

No mock data or invented fields: unknown metadata remains absent and only stored values
are returned.

## Unified server connection architecture

- **Active server state:** `EmbyRepository` owns the single active session (`SessionState.Active`),
  profile, server identity and transport. All media screens read through this repository
  (or `ShortsRepository`/`LauncherRepository` derived from it); there is no second data path.
- **Adapters:** Emby servers and standalone servers share the request adapter
  (`EmbyHttpClient`/`EmbyRepository`) because the standalone server implements the documented
  Emby-compatible subset; server type is identified in preflight (`isStandalone`, `platform`)
  and persisted on `EmbyProfile` (`isLocalServer`, `isStandalone`).
- **Three connection paths** on the Android connection screen:
  1. **Create New Server** → integrated `ServerSetupFlow` (Introduction → Configuration →
     Initialization → Dashboard) hosted by `ServerForegroundService`.
  2. **Connect Standalone Server** → `StandaloneConnectScreen` with address input,
     automatic local discovery (loopback port 8098, UDP 7359 standalone replies), connection
     testing via `/System/Info/Public`, server identification, then shared sign-in and
     confirmation. Servers are remembered as profiles with encrypted tokens.
  3. **Emby Server** → existing discovery/manual address/Emby Connect workflow unchanged.
- **Switching servers:** `LauncherViewModel.switchToLocalServer()` / `switchToEmbyServer()`,
  Settings → Standalone Media Server buttons; `EmbyRepository.switchProfile()` invalidates
  home cache and revalidates; `LauncherRoot` keys the scaffold by `profileKey` so Home,
  Libraries, Shorts, Search, Details, playback and artwork all reload from the newly active
  server. Per-server caches are keyed by `serverId|userId` (`LauncherDatabase`,
  `ArtworkStore`, `ShortsIndexStore`) and requests carry `connectionEpoch` guards.

## Android hosting assessment

The Android hosted server is a native Kotlin implementation of the same contract and
schema (`server/src/main/kotlin/com/mediaremote/app/server/`), NOT the Windows .NET binary.
It runs in `ServerForegroundService` (`dataSync`) with SAF persisted folder permissions,
SQLite schema v2, MediaMetadataRetriever/MediaExtractor probing, MediaMetadataRetriever
artwork, seekable AssetFileDescriptor streaming, and now UDP 7359 discovery. It is limited
by Android background-execution rules (foreground service required while hosting) and
device codec/provider support. Connecting to Windows-hosted or other LAN standalone servers
is fully supported without hosting.

## Verification performed

- Windows standalone server acceptance harness: **53 passed / 0 failed** (real ffmpeg media,
  Emby-compatible endpoints, DirectStreamUrl Range, playback progress → Continue Watching,
  favorites, played, Latest, NextUp, Filters, Library refresh, UDP discovery, restarts).
- Android client protocol check against a live Windows-hosted standalone server: **23 passed /
  0 failed** (preflight identity, login, Views, HomeSections→fallback, library query shape,
  portrait/landscape metadata, artwork tags, search, Latest, NextUp, PlaybackInfo,
  DirectStreamUrl 206, playback start/progress/stop, Continue Watching, favorites, played,
  UDP discovery).
- Android JVM unit tests + lint + debug APK build: see final report.
- Not verified: interactive Android device/emulator UI (no device attached), ExoPlayer
  playback on-device, backgrounding/rotation/process-recreation on-device.
