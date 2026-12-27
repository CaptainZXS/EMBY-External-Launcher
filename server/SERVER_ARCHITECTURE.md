# Standalone Media Server — Architecture & Setup

Both the Windows desktop application and the Android application can independently
host a standalone media server implementing the same `/api/v1` contract
(`API_CONTRACT.md`) and portable SQLite schema (`DATABASE_SCHEMA.md`).
All server-specific code is located in this `server/` folder in both projects.

## Unified design decisions

1. **One contract, two hosts.** Windows uses `TcpListener` + `HttpListener`-style
   HTTP/1.1 parsing in `StandaloneServerHost.cs`; Android uses `ServerSocket` in
   `StandaloneServerHost.kt`. Both serve identical JSON field names, error codes,
   endpoints, status codes and byte-range streaming semantics.
2. **Emby-compatible client adapter.** The existing Windows and Android launcher
   clients already contain hardened login, encrypted token storage, session
   restore, reconnection, browsing and Media3/LibVLC playback. Rather than
   maintaining a second incompatible client stack, both standalone servers also
   expose the documented Emby-compatible subset (`/System/Info/Public`,
   `/Users/AuthenticateByName`, `/Users/{id}/Views`, `/Users/{id}/Items`,
   `/Items/{id}/PlaybackInfo`, `/Items/{id}/Images/Primary`) backed by the **same**
   database and `/api/v1` service layer. The browser uses `/api/v1` directly with
   the same credentials. Existing Emby server connections are untouched.
3. **References, never copies.** Registered folders store absolute paths
   (Windows) or SAF tree URIs with persisted read permissions (Android). Media
   items store a relative path or document URI; streaming opens the original
   file/document on demand. Nothing is copied into server storage except
   generated artwork JPEGs.
4. **LAN-only by default.** Bind `0.0.0.0:<port>` (default 8098) for LAN access,
   with a client-IP guard rejecting non-RFC1918/non-loopback addresses with
   `403 NETWORK_RESTRICTED`. No UPnP, relay or public exposure is performed.
5. **Security.** PBKDF2-HMAC-SHA256 (210,000 iterations, 16-byte random per-user
   salt), constant-time verification, 32-byte random bearer tokens stored only as
   SHA-256 hashes, no plaintext passwords anywhere, no arbitrary filesystem
   paths accepted from API clients (media addressed by indexed item ID only),
   and path-containment checks before streaming.

## Windows implementation (`server/EmbyLauncher.Server.csproj`)

- `ServerManager.cs` — startup/shutdown, `server.json` + `server.db` under
  `<data root>/server/`, creation via `POST /api/v1/setup/initialize`.
- `Host/StandaloneServerHost.cs` — HTTP/1.1 host, routing, auth, LAN guard,
  Range streaming, browser UI, Emby-compatible adapter.
- `Host/BrowserWebUi.cs` — embedded HTML/CSS/JS browser client.
- `Storage/ServerDatabase.cs` — versioned SQLite store (schema v1, migrations).
- `Core/ServerCore.cs` — PBKDF2, tokens, config store, LAN guard, media naming,
  TV/music hierarchy parsing.
- `Services/MediaProbeService.cs` — real ffprobe JSON extraction (duration,
  resolution, fps, codecs, bitrate, audio/subtitle tracks, tags); unknown fields
  stay null.
- `Services/LibraryScanner.cs` — incremental scan with `scanSignature`
  (`path|size|lastWriteUtcTicks`), progress, per-file error collection, stale
  item marking, unavailable folder handling.
- `Services/ArtworkGenerator.cs` — manual ffmpeg frame extraction at 65% of
  duration, 640×360 landscape and 360×540 portrait variants, JPEG quality
  iteration to <=50 KB, stored under `<data root>/server/artwork/`.
- Integrated UI (not part of the engine): `src/EmbyLauncher.App/Views/ServerSetupView.xaml`
  and `ServerDashboardView.xaml` (+ `ServerSetupStyles.xaml`, `ServerFolderPicker.cs`)
  with `ServerSetupViewModel` and `ServerDashboardViewModel`, reached via
  `AppPage.ServerSetup` / `AppPage.ServerDashboard`. Uses the application's
  existing theme resources and navigation; no separate WPF window is created.
- `ServerAcceptanceTests.cs` — real end-to-end harness (linked into
  `tests/EmbyLauncher.Tests`).

Windows lifecycle: `App.xaml.cs` constructs `App.Server` after `SettingsManager`
using `Path.Combine(Storage.RootDirectory, "server")` and calls `Start()` only
when `Config.Initialized` is true; `OnExit` disposes it (stopping the listener
cleanly). The login/connection screen (`SetupView`) exposes **Create New Server**
on Welcome, Choose Method and No Servers; on success it saves a normal
`ServerProfile` pointing at `http://127.0.0.1:<port>` and connects with the
existing DPAPI-protected client stack.

Database/config location: `<data root>/server/server.db`, `server.json`,
`artwork/*.jpg` — where `<data root>` is resolved by `StorageLocationResolver`
(`data/` in development, see main README).

## Android implementation (`server/src/main/kotlin/com/mediaremote/app/server/`)

- `ServerManager.kt` — singleton lifecycle, `server.json`/`server.db` under
  `<app.filesDir>/server/`, creation via HTTP `/api/v1/setup/initialize`.
- `StandaloneServerHost.kt` — `ServerSocket` HTTP/1.1 host with the identical
  `/api/v1` contract, browser UI, byte-range streaming and Emby adapter.
- `ServerDatabase.kt` — `SQLiteOpenHelper` with the exact same v1 SQL schema.
- `ServerCrypto.kt` — PBKDF2, tokens, config store, LAN guard, media naming and
  hierarchy parsing.
- `SafFolderStore.kt` — `takePersistableUriPermission`, persisted URI enumeration
  via `DocumentsContract`, availability checks, recursive document discovery.
- `MediaProbe.kt` — `MediaMetadataRetriever` + `MediaExtractor` real metadata
  extraction (duration, dimensions with rotation, frame rate, codecs, bitrate,
  audio/subtitle tracks, artist/album/title/track).
- `LibraryScanner.kt` — incremental SAF scan with progress, error tolerance,
  signature change detection and stale marking.
- `ArtworkGenerator.kt` — `getFrameAtTime(0.65 * duration * 1_000_000,
  OPTION_CLOSEST_SYNC)`, center-cropped landscape/portrait JPEG <=50 KB.
- `MediaStreamer.kt` — seekable `AssetFileDescriptor` range streaming with
  skip-based fallback for non-seekable SAF providers.
- `BrowserWebUi.kt` — identical embedded browser UI.
- `ServerForegroundService.kt` — foreground service (`foregroundServiceType=
  "dataSync"`) with notification and stop action; started on app startup if a
  server is initialized so hosting continues while the app is backgrounded.
- `ui/ServerSetupScreen.kt` — 5-step Compose creation/management wizard using
  `ActivityResultContracts.OpenDocumentTree()` (SAF) for multiple folders.

Android lifecycle: `EmbyLauncherApp.onCreate()` calls
`ServerForegroundService.start(this)`; the service starts `ServerManager.get()`
and the HTTP host only when `server.json` reports an initialized server. Database
and identity persist across app/device restarts. `AuthScreen` exposes
**Create New Server**; on completion `LauncherViewModel
.connectLocalStandaloneServer()` logs in through the existing native
`EmbyAuthClient` (Emby-compatible adapter) and stores the token in Android
Keystore via `EmbySessionStore`.

Database/config location: `<app.filesDir>/server/server.db`, `server.json`,
`artwork/*.jpg`.

## Setup

1. Open the login/connection screen in either app and choose **Create New Server**.
2. Enter server name, administrator username and password (plus confirmation).
3. The server generates its UUID, creates `server.json`, the SQLite database,
   the PBKDF2 admin account and a bearer token, then starts listening on port
   8098 (LAN only).
4. Select one or more media folders (native folder picker on Windows; SAF tree
   picker with persisted URI permissions on Android).
5. Create a library (`Movies`, `TV Shows`, `Music`, `Other Videos`) assigning
   selected folders; additional libraries can be created later from the wizard.
6. Confirm to start scanning; watch live discovered/processed/remaining/error
   counts.
7. Trigger artwork manually per item or per library from `/api/v1` (browser
   buttons are also provided).
8. From the other device: open the app, enter `http://<host LAN IP>:8098`, and
   sign in with the server username/password. Or open
   `http://<host LAN IP>:8098` in a browser and sign in there.

## Limitations (v1)

- Initial release supports Direct Play only; no transcoding.
- Artwork is generated only on manual user request and only from video frames;
  audio artwork / external metadata providers are future work.
- One standalone server identity per installation data directory (creating a
  second server on the same installation requires a separate data directory).
- Windows artwork/metadata extraction depends on ffmpeg/ffprobe being available
  on PATH or in a known WinGet/tools location; metadata extraction reports a
  per-file error and leaves technical fields null when unavailable.
- Android metadata/artwork quality depends on the device's media codecs and SAF
  provider seekability; non-seekable providers fall back to byte skipping.
