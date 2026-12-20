# Backend — Caching and Storage

See also `../08-Performance-and-Caching.md` (performance view) and
`../Pages/Connections/Connection-Persistence.md` (credentials). Evidence: `[SRC-WEB]`
`apploader.js` (`caches.open("embyappinfo")`), `apiclient.js` (`_userViewsPromise`, `getUser`
cache flag, `RandomSeed`, `StandardWidths` image URLs), `credentials.js` (`servercredentials3`),
`modules/common/appsettings.js` (downloaded), `modules/common/usersettings/usersettings.js`
(downloaded; 218 bytes re-export), `[SRC-ELEC]` `main.js` (`userData`, `windowstate.json`,
`getWindowStateDataPath`), `[SRC-WIN]` `ApplicationPaths`/`ApplicationHost`/`Program.cs`
(`device.txt`, logs, config, `data/electron`), `[RUNTIME]` runtime userdata contents; current
launcher `SettingsManager`, `ImageCache`, `AppLogger`, `PerformanceSettings`.

## 1. Storage locations — reference

| Store | Location | Contents / behavior |
| --- | --- | --- |
| Web app credentials | Browser local storage key `servercredentials3` (Chromium userData) | servers array incl. tokens/user ids/addresses/users/WOL as above — **plaintext** |
| Web app settings (`appSettings`) | Web local storage (per app/origin; Electron userData) | `mpv-*` keys, `cec-hdmiport`, `lastappinfopresent5`, TV home/focus prefs, UI/display prefs; `appsettings.js` read/write |
| User settings (server-side) | Emby Server `usersettings/{userId}` (≥ 4.9.0.23) or legacy DisplayPreferences | theme/show display, audio/subtitle/playback user prefs, home sections config |
| Service worker caches | Chromium Cache Storage (Electron userData) | cache `embyappinfo`, `sw-precache-v3-emby-https://tv.emby.media/`; app shell/resources; gated by service worker install (observed stall under Electron 8.5.2) |
| HTTP/browser caches | Chromium `Cache`, `Code Cache`, `GPUCache` in Electron userData | static assets/code; observed folders in `userdata/` listing |
| Electron userData | `<program data>/data/electron` passed as first arg to electron.exe; observed contains `blob_storage`, `Cache`, `Code Cache`, `databases`, `Dictionaries`, `GPUCache`, `Local Storage`, `Service Worker`, `Cookies`, `Preferences`, `Network Persistent State`, `QuotaManager` | profile data as a normal Electron app |
| Window state | `<userData>/windowstate.json` | `{ x,y,width,height,state }`; written at close; omitted for fullscreen (uses previousBounds) |
| WinForms device ID | `<ProgramData>/data/device.txt` | GUID cached by `App/DeviceId.cs` |
| Host config | `<ProgramData>/config/` (BaseConfigurationManager XML) | `BaseApplicationConfiguration` including `RunAtStartup`; other default server config paths |
| Logs | `<ProgramData>/logs/` (WinForms logs, prefix `theater`); `data/electron` Chromium logs; Electron console | diagnostic |
| Autorun shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\Emby Theater.lnk` copied from Start Menu shortcut when `RunAtStartup` true | `ApplicationHost.ConfigureAutoRunAtStartup` |
| Image cache (web) | browser HTTP cache/service worker | tag/width URLs |
| Server-side user data | Emby Server | playback positions, played/favorites, track selections, home sections |

`Program.GetProgramDataPath` replaces `%ApplicationData%` in `App.config` `ProgramDataPath`
setting with roaming AppData path. `[SRC-WIN]` `Program.cs:465-494`.

## 2. Caching behaviors — reference

- **API in-memory caches (JS):** `getUserViews` promise cache (`_userViewsPromise`, cleared on
  rejection/user change/`setCurrentUserId`? verify), `getUser(id, enableCache)` user cache,
  `getPublicSystemInfo` → cached system info (`setSystemInfo`), current locale. No general item
  cache: lists/details re-fetch from server.
- **Home sections:** `RandomSeed` per section makes range/refresh requests stable; server
  computes sections; `appinfo` promo hide cache 48 h (`lastappinfopresent5`).
- **Images:** tag/width URLs allow aggressive browser caching; `getImageUrls` provides responsive
  widths.
- **Service worker:** caches app shell (`sw-precache-v3-emby-https://tv.emby.media/`), registers
  with app version cache key `embyappinfo`; offline navigation may work when installed.
- **No local media/metadata database** in the inspected client code (apart from browser caches).

## 3. Current launcher storage/caching (baseline)

| Store | Location | Contents |
| --- | --- | --- |
| `settings.json` | `%APPDATA%\Emby External Launcher\settings.json` | `AppSettings` (profiles non-secret fields, player settings incl. currently-plaintext `VlcHttpPassword`, path mappings, intervals, `Performance`, `General`, `Display`, `HomeScreen`, `Playback`, `Subtitles`, `Notifications`, `Keyboard`) |
| `secrets.dat` | `%APPDATA%\Emby External Launcher\secrets.dat` | DPAPI `CurrentUser` encrypted per-profile `CredentialBundle` (API key/password/access token) |
| Image cache | `%LOCALAPPDATA%\Emby External Launcher\ImageCache` | tag/width keyed image files; in-flight dedupe; atomic temp publish; best-effort eviction by MB (`ImageCacheLimitMb` default 512); concurrency cap (default 6) |
| Logs | `artifacts\debug\logs\launcher.log` (Debug; Release separate), `artifacts\debug\logs\build.log` | redacted by `AppLogger` |
| In-memory caches | `DashboardViewModel` (TTL `HomeCacheSeconds` default 30 + in-flight dedupe), `LibraryViewModel` views cache per server/user, `ImageCache` in-flight map, `ConnectionManager` current client | invalidated on user/server/connection change per `Progess.md` A.6 |
| Playback settings/prefs | `settings.json` (`Playback`, `Subtitles`) | persisted; several fields not consumed (`Progess.md` B) |
| Device ID | `ServerProfile.DeviceId` default `"E2EL-"+MachineName` per profile | sent via official client device info |
| Window placement | not persisted currently | candidate add |
| Diagnostics | `DiagnosticsView` reads redacted log; copy payloads exclude secrets (`CopyPayload`) | tests exist |

## 4. Performance settings consumed (`PerformanceSettings`, `Models/Settings.cs:132-141`)

`HomeCacheSeconds` 30, `LibraryPageSize` 60, `ConcurrentImageRequests` 6,
`PosterRequestWidth` 300, `BackdropRequestWidth` 1280, `BackgroundRefresh` true,
`ImageCacheLimitMb` 512 (plus `AppSettings.ProgressIntervalSeconds` 10,
`ReconnectIntervalSeconds` 10, `HttpTimeoutSeconds` 20). `Progess.md` G.4/G.5 states these are
persisted and applied; verify each consumption point during Phase 9.

## 5. Risks and required hardening

| Risk | Current state | Action |
| --- | --- | --- |
| Plaintext VLC HTTP password | in `settings.json` (`Progess.md` B) | move to DPAPI `CredentialBundle`; migrate and remove |
| Non-atomic writes | writes may truncate on crash | temp file + atomic replace, lock; backup |
| Decrypt failure wipes credentials | noted in `Progess.md` B | per-profile error handling; keep encrypted blob; don't clear others |
| Hidden persistence failures | swallowed exceptions (B) | surface via error event/toast + log |
| Redaction regex requires 20+ alphanumerics | short tokens leak (B) | widen patterns; test |
| Image cache unbounded/stale | eviction by size exists; no TTL | add TTL/LRU cleanup, lazy loading |
| Duplicate home loads | fixed in G.4 | regression test |
| No offline cache | by design (future user-managed cache per `Planned Implementation.md` §14) | keep explicit; do not mimic service worker |

## Implementation Blueprint for Emby External Launcher

- **Keep `SettingsManager` as storage owner**; add:
  - `SaveAtomic(path, bytes)` helper using temp + `File.Replace`/`File.Move` with lock and
    exception surface event (`SettingsSaveFailed`);
  - secret store versioning: DPAPI blob contains schema version; per-profile decrypt isolation
    returning which profiles failed; migrate `VlcHttpPassword`;
  - `WindowSettings` (bounds/state) persisted via same settings model.
- **Caching:** keep `DashboardViewModel` TTL/in-flight dedupe, `LibraryViewModel` per-server/user
  cache invalidation, `ImageCache` disk/in-flight/concurrency/eviction; add memory LRU for
  decoded images and lazy loading; add TTL cleanup for stale cache files.
- **No new persistent database** until product approves offline caching; if added later, use
  explicit user-controlled cache with clear invalidation, never fake availability.
- **Logging:** `AppLogger` writes redacted; add tests scanning `launcher.log`, `settings.json`,
  `secrets.dat` (encrypted) and copy payloads for secret markers.
- **Acceptance tests:** atomic write survives simulated failure; decrypt failure isolation;
  VLC password migration; secret redaction; image cache size limit enforced; TTL cache expiry
  and in-flight dedupe; view caches cleared on user/server switch; no secret in logs/clipboard.
