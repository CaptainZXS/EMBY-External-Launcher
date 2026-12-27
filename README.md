# EMBY External Launcher

## Latest Version: 2.0.5 (2026-12-27)

- **GitHub Release:** [EMBY External Launcher Desktop 2.0.5](https://github.com/CaptainZXS/EMBY-External-Launcher/releases/tag/v2.0.5)
- **Download:** [EmbyExternalLauncher-win-x64.zip](https://github.com/CaptainZXS/EMBY-External-Launcher/releases/download/v2.0.5/EmbyExternalLauncher-win-x64.zip) · [EmbyLauncher.App.exe](https://github.com/CaptainZXS/EMBY-External-Launcher/releases/download/v2.0.5/EmbyLauncher.App.exe)
- **Full changelog:** [CHANGELOG.md](CHANGELOG.md)
- Companion Android app: [EMBY External Launcher Android 2.0.5](https://github.com/CaptainZXS/EMBY-External-Launcher-Mobile/releases/tag/v2.0.5)

Highlights: integrated in-app standalone server setup and native Media Server dashboard;
Home, Libraries, Search, Details and player connected to a local standalone server via
the Server Mode switcher; startup opens Home directly when a local server exists;
full Emby-compatible server adapter (persisted playback progress, Continue Watching,
favorites, artwork, direct stream range, UDP 7359 discovery); schema v2; bug fixes for
password box styles, command enablement, navigation fade, token parsing and WebSocket 404 handling.

A Windows desktop client (WPF, .NET 8) for browsing an Emby server and launching
media in an external player (MPC-HC, VLC, mpv or a custom executable).

## Projects

| Project | Purpose |
| --- | --- |
| `src/EmbyLauncher.App` | WPF desktop application (views, view models, theme) |
| `src/EmbyLauncher.Core` | Connection/auth facade, settings, media resolution, server administration and player adapters |
| `src/Emby.ApiClient` | Official Emby C# API client (vendored from `MediaBrowser/Emby.ApiClients`) |
| `tests/EmbyLauncher.Tests` | Test/console host |

## Planning and tracking

The implementation roadmap, live progress and development rules live in the
`Planned Features` folder:

| File | Purpose |
| --- | --- |
| `Planned Features/Planned Implementation.md` | Complete planned implementation and development roadmap |
| `Planned Features/Progess.md` | Implemented, partially implemented, remaining, blocked and verification status (filename spelling is intentional) |
| `Planned Features/Instruction.md` | Permanent instructions for future AI coding agents |

Keep these documents synchronized: the roadmap describes what should be built,
`Progess.md` records what has actually been built and tested, and
`Instruction.md` defines how development must be performed.

## Requirements

- Windows 10 or later
- .NET 8 SDK (build) and the .NET 8 Desktop Runtime (run)

## Build and run

```powershell
dotnet build EmbyExternalLauncher.slnx -c Debug
```

### Development workflow

Double-click `Start Emby Client DEV.bat` (or run it from a terminal). It:

1. switches to the project root,
2. publishes the latest source in the **Debug** configuration,
3. stops if compilation fails (no stale executable is launched),
4. launches the freshly built executable,
5. keeps the console open if an error occurs.

| Output | Location |
| --- | --- |
| Debug executable | `artifacts\debug\EmbyLauncher.App.exe` |
| Build log | `artifacts\debug\logs\build.log` |
| Persistent data (development) | `data\` in the project root |
| Release output | `artifacts\release\` |

Debug and Release outputs are kept in separate directories. Producing a Debug
build never touches the Release build or the persistent `data\` directory.
At runtime the active data directory is shown in **Settings → Diagnostics**.
Development builds use the project-root `data\` directory; writable portable
installs use `<installation>\data\`; protected install directories fall back
to `%LOCALAPPDATA%\EMBY External Launcher\data\`. The selected location is
recorded in a locator so restarts do not silently switch to an empty store.

## Connecting to Emby

- **Emby Connect** (default when no server is saved): sign in with the Emby Connect
  username/email and password. The launcher queries `connect.emby.media` for the
  Emby Servers linked to the account, probes each server address, and connects
  directly to the chosen Emby Server by exchanging the server's Emby Connect key
  (`GET /Connect/Exchange`) for a local access token. Media, library, metadata and
  artwork traffic always goes directly to the Emby Server; Emby Connect is never
  used as a media proxy.
- **Manual server**: enter an IP/hostname (bare host, `host:port`, or a complete
  `http://…`/`https://…` URL), optional base path and HTTP/HTTPS, or use **Find
  servers** to broadcast the documented Emby LAN discovery probe
  (`who is EmbyServer?`, UDP port 7359). The endpoint is verified as a real Emby
  Server (`System/Info/Public`) before any credential is sent. Sign in with
  username/password, an API key, or an access token. Localhost and private LAN
  HTTP addresses are accepted automatically; remote HTTP requires explicit
  approval. TLS/certificate, DNS, timeout, refused, not-an-Emby-server,
  invalid-credential and not-authorized failures are reported distinctly.
- Saved servers can be added, edited, duplicated, removed, reconnected, switched
  and set as default, with optional remembered sign-in. API keys, passwords,
  access tokens, Emby Connect tokens, the VLC HTTP password and the per-install
  remote pairing PIN are stored only in the Windows DPAPI (CurrentUser) encrypted
  credential store under `data\credentials\`; `settings.json` contains no secret
  values. Duplicating a profile creates a fresh DeviceId and never copies
  credentials. Turning "remember" off removes stored credentials.

## Application sections

- **Home** – welcome header and server-provided home sections (`Users/{userId}/HomeSections`
  and `Users/{userId}/Sections/{id}/Items` on Emby Server 4.10.0.4+, which is how
  Continue Watching, My Media, Latest Movies, Next Up and other server sections are
  delivered). Older servers fall back to the configurable local sections: My
  Libraries, Continue Watching, Recently Added, Favorites and Recently Watched.
- **Libraries** – hierarchical browser (library → show → season → episode,
  movies, music), with search, sorting, type/played/favorite/genre/year
  filters, pagination and grid/list views. Filters and sort preferences persist
  per Emby account. A **Sort By** control beneath the Year filter selects the
  playback order used by the ordered Next/Previous queue: **Sequential**
  (original library/folder order), **Random** (seeded shuffle without
  repetitions) or **Date Edited** (most recently modified first).
- **Search** – server-side search across movies, shows, episodes, music and
  people.
- **Details** – artwork, overview, ratings, cast/crew, studios, file and stream
  information (resolution, codecs, bitrate, frame rate, audio/subtitle tracks),
  plus play/favorite/watched actions.
- **Settings** – a three-group settings center (Emby web settings, user
  preferences, Emby server settings) with a secondary sidebar. **Settings → Storage**
  shows indexed media sizes by library, folder and file from real Emby metadata,
  with filters/sorting/multi-selection, confirmed server-side deletion and a
  working **Refresh Library** workflow that reports real Emby scan-task progress
  (see `Documentation/STORAGE_MANAGER.md`).

## Playback

Normal video and audio playback runs **inside the application** through a
single LibVLC engine (`LibVLCSharp` 3.10.2 with `VideoLAN.LibVLC.Windows`
3.0.24). The video player offers seek, volume/mute, audio/subtitle track
selection, fullscreen and keyboard controls; the music player offers a queue,
shuffle/repeat and a compact mini-player that keeps playing while you browse.
The immersive video player has invisible vertically centered left/right edge
zones that reveal a subtle dark chevron overlay on hover and play
Previous/Next on click, alongside configurable keyboard shortcuts and mouse
wheel navigation; the ordered queue comes from the originating Home section,
Library, folder or collection, and Timeline Sync preserves playback percentage
across video switches and starts the next video directly at the equivalent position when the
engine supports an initial media position. The video player fills the entire application window
edge-to-edge while media keeps its own aspect ratio.
External players remain available as an opt-in setting: **PotPlayer is the
default recommended external player** (official download: https://potplayer.tv/),
with detection, manual executable override, MPC-HC, VLC, mpv and custom players
still configurable. Uncheck **Use the internal video player** in Settings →
Playback or enable the external player from Media Remote's External Player
settings. While an external video session is active, Emby Remote Next/Previous
swaps the playing item in the queue or series (PotPlayer reuses its existing
window with `/current`; VLC and mpv switch in place; MPC-HC and custom players
relaunch).

The built-in in-app player includes a borderless floating **Picture-in-Picture**
window (drag to reposition, click video to toggle play/pause, timeline seek,
volume/mute, chapter and previous/next video controls, return to player) with
three persisted pin modes (Always / Never / While Playing). PiP is available
only for the built-in player and is hidden/closed when playback is handed off to
an external player. The in-app player and PiP interface follow the
Glassomorphism visual direction documented in `glassomorphism.md`.

The Android application lives in its own standalone repository:
[EMBY-External-Launcher-Mobile](https://github.com/CaptainZXS/EMBY-External-Launcher-Mobile).
The Windows receiver continues to serve the remote-control protocol (including
authenticated live-preview endpoints `/api/live/info` and `/api/live/frame` for
Android clients); Android source, Gradle configuration, APK artifacts and
Android-specific tests are no longer part of this Windows desktop repository.

Playback is split into `MediaSourceResolver` (verified Emby URLs and track
metadata), `PlaybackSessionManager` (start/progress/stop reporting) and
`IPlaybackEngine`/`PlaybackEngineRouter` (one active in-app engine). See
`Planned Features/Planned Implementation.md` §15 and `Progess.md` §G.

## Emby API client

All REST calls go through the official Emby C# client
(`src/Emby.ApiClient`, client version 4.10.2.0, built for Emby Server
4.10.2.0; the local 4.10.x server is protocol-compatible). Authentication uses
the official authenticators:

- `EmbyApiKeyAuthenticator` for API keys (`X-Emby-Token`),
- `EmbyPasswordAuthenticator` for username/password sign-in,
- `EmbyKnownTokenAuthenticator` for restoring a saved access token,
- the server-side generated `ConnectServiceApi.GetConnectExchange` for the
  Emby Connect → Emby Server token exchange (with a client-supplied
  `X-Emby-Token` exchange authenticator).

Every connection attempt first probes `System/Info/Public` anonymously and
refuses to send a password to an endpoint that has not identified as an Emby
Server.

API keys and user access tokens are tracked separately
(`EmbyCredentialKind`) and stored in separate credential-bundle fields.
`ConnectionManager` owns one client instance per active server profile, so
multiple saved servers never share an API client.

### User identity

An API key is a server-level credential and does not identify a user. The
launcher therefore:

1. uses an explicitly stored user id when one exists,
2. otherwise selects the only user when the server has exactly one,
3. otherwise asks the user to choose in the UI (the first of several users is
   never assumed).

Password sign-in takes the authenticated user directly from Emby's
`/Users/AuthenticateByName` response.

The official C# client does not include a WebSocket client, so
`WebSocketManager` remains a small isolated extension for the documented
`/embywebsocket` channel (including automatic reconnection and remote-logout
detection). Direct-stream and transcode URLs for the external player, and
image URLs, are composed by the launcher because an external player needs a
URL rather than an in-process response.

## Configuration, credentials and persistence

Persistent application data is stored in one versioned `data\` directory:

| Path | Contents |
| --- | --- |
| `data\config\settings.json` | Local settings and saved server profiles (no secrets) |
| `data\backups\` | Known-good settings backup generations and pre-migration snapshots |
| `data\credentials\secrets.dat` | DPAPI CurrentUser encrypted credentials and launcher secrets |
| `data\credentials\remote-tls.pfx.dat` | DPAPI protected remote-listener TLS certificate |
| `data\database\launcher.db` | SQLite playback-report outbox (schema versioned) |
| `data\recovery\persistence-state.json` | Non-secret recovery and synchronization diagnostics |
| `data\cache\artwork\` | Account-scoped derived artwork cache |
| `data\logs\` | Rotating application logs (size-capped, redacted) |

`settings.json` is written through a validated temporary file and atomic
replace. The previous valid file is promoted to backups only after validation;
an unreadable primary is preserved as `settings.json.corrupt-*` and a newer
unsupported schema as `settings.json.unsupported-*`. Save operations return an
explicit success/failure result and the UI reports failures honestly.

Emby remains authoritative for account data, libraries, favorites, played
state, resume positions and Continue Watching. Playback reports are persisted
to the SQLite outbox before sending; failed start/progress/stop reports stay
queued with backoff and are replayed after reconnect/restart. Stop reports are
marked acknowledged only after Emby accepts them, and stale recovered reports
are checked against the server's newer playback position.

Local personalization is separated into global, per-Emby-user (home, playback,
subtitles) and per-server (path mappings) scopes. Saved credentials are removed
when remember is disabled. Logs pass through centralized structured redaction
and are rotated; tokens in unavoidable player URLs are never written to logs.

The Emby Remote server binds to loopback by default. Enabling LAN access is an
explicit setting and requires TLS with the per-install DPAPI-protected
self-signed certificate; the legacy pairing PIN is generated per installation
and no shipped default PIN exists. Older Android clients that only speak
cleartext `http://`/`ws://` continue to work on loopback but must be updated to
trust the TLS certificate and use `https://`/`wss://` for LAN access.

Settings → Diagnostics shows the active data directory, storage mode,
configuration/database schema versions, save/backup/migration/sync timestamps,
pending playback reports, cache size, storage errors and credential protection
status, with a recovery action for an unreadable credential store.

## Tests

```powershell
dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug
```

The suite includes deterministic persistence regression tests for storage-path
resolution, legacy migration, DPAPI secret migration, backup/corruption
recovery, remember-credential cleanup, account-scoped preferences, playback
outbox acknowledgement/retry, log redaction/rotation, TLS remote startup and
application cache isolation. Destructive recovery scenarios use isolated
temporary directories under the system temp folder.

Against a live server on `http://127.0.0.1:8096` (override with `EMBY_TEST_URL`)
the suite also runs the
read-only data pipeline checks. Set `EMBY_TEST_SAVED_PROFILE=1` to use the
credential already stored by the desktop app (never printed), or
`EMBY_TEST_API_KEY` / `EMBY_TEST_USER` + `EMBY_TEST_PASSWORD` to supply one.
Set `EMBY_TEST_INTERNAL_PLAYBACK=1` with a saved profile to open a real Emby
stream in the internal LibVLC engine and verify playback plus progress sync.
Set `EMBY_TEST_LIVE_CONNECT=1` to probe the live Emby Connect endpoint with
deliberately invalid credentials (endpoint reachability/request shape only; no
real account sign-in is automated).
Set `EMBY_TEST_STORAGE_ONLY=1` to run only the Storage Manager protocol/demo/VM
verification suite (add `EMBY_TEST_STORAGE_LIVE=1` for a read-only live check),
`EMBY_TEST_PERSISTENCE_ONLY=1` for the persistence/migration/playback-math
suites, and `EMBY_TEST_PLAYBACK_NAV_ONLY=1` for the playback navigation,
ordering, queue-filter and Timeline Sync suite.

## Standalone media server

This application can also host its own standalone media server (C# / .NET 8),
implemented entirely under `server/`. The Android application implements the
same `/api/v1` contract, portable SQLite schema and browser interface, so a
server created on either platform is accessible from Windows, Android and a web
browser using the server's administrator credentials.

From the login/connection screen choose **Create New Server** to open the
integrated in-app setup pages (Introduction → Configuration → Initialization →
native Media Server dashboard; no separate window or browser dashboard):

1. create the server account (server name, username, password, confirmation),
2. generate the persistent server identity, SQLite database and API,
3. register one or more existing media folders (native multi-folder picker),
4. create libraries (`Movies`, `TV Shows`, `Music`, `Other Videos`),
5. scan and index real media, then optionally trigger manual landscape/portrait
   artwork generation (frame at 65% of duration, <= 50 KB JPEG).

Creating the server saves a DPAPI-protected local connection profile, so Home,
Libraries, Search, Details and the built-in player immediately operate against
the local server (through the documented Emby-compatible adapter). On subsequent
launches, if the local server is configured, the background engine starts
automatically and the app opens Home directly, skipping startup setup.
**Settings → Users → Server Mode** lets you switch between the Local Server and
saved Emby servers; the bottom navigation pill also includes a **Local Server**
button for the integrated dashboard.

The server listens on port 8098 by default, restricted to the local network,
and streams original files on demand with HTTP Range/seek support. Data lives in
`<data root>/server/` (`server.json`, `server.db`, `artwork/`). See
[`server/SERVER_ARCHITECTURE.md`](server/SERVER_ARCHITECTURE.md),
[`server/API_CONTRACT.md`](server/API_CONTRACT.md) and
[`server/DATABASE_SCHEMA.md`](server/DATABASE_SCHEMA.md).

Run the real end-to-end server acceptance harness with:

```powershell
$env:EMBY_TEST_SERVER_ONLY='1'
dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug
```

## Notes

- API access does not imply filesystem access. Media paths are mapped or, when
  not locally reachable, played through Emby HTTP streaming.
- The application talks to the server through `ConnectionManager`; views never
  call the REST client directly.
