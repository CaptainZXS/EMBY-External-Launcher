# Progess — Implementation Progress Tracker

This file is the **truth record** of the project. It describes what is actually
implemented, tested, partial, remaining or blocked, based on the current source
tree, a real Debug build, real test runs and runtime logs.

**Never mark something complete because its UI exists or a method was written.**
Every status claim below is backed by source evidence, a build, a test result
or a log entry.

**Last updated:** 2026-12-20

- Roadmap: `Planned Implementation.md`
- Working rules: `Instruction.md`
- Related: `README.md`

---

## Snapshot

| Area | Status |
| --- | --- |
| Debug build | ✅ PASS — 0 warnings, 0 errors |
| Test host (default, no credentials) | ✅ 148 passed, 0 failed |
| Test host (`EMBY_TEST_SAVED_PROFILE=1`) | ✅ 166 passed, 0 failed (live section checks included) |
| Test host (`EMBY_TEST_SAVED_PROFILE=1` + `EMBY_TEST_LIVE_CONNECT=1`) | ✅ 167 passed, 0 failed |
| Live Emby data pipeline (read-only) | ✅ PASS against the local Emby Server 4.10.3.0 (incl. HomeSections, section items, Next Up) |
| Emby Connect | ✅ Implemented; ✅ stub-verified full flow; ⚠️ real-account live sign-in not exercised (live endpoint probe ✅) |
| External video playback | ⚠️ Code complete; launch blocked on this machine (MPC-HC not installed) |
| Internal video/audio player | ✅ Implemented with LibVLC; live stream playback verified (see G) |
| Emby playback session sync | ✅ Start/progress/stop verified against live server |
| Server admin mutations | ⚠️ Implemented in code; no automated mutation tests performed |

---

## A. Implemented

Features below are present in source and verified by build/test/run as noted.

### A.1 Project structure and official client integration — ✅ Verified

- Four projects: WPF app, Core library, vendored `Emby.ApiClient`, test host.
  (`EmbyExternalLauncher.slnx`)
- Official `MediaBrowser/Emby.ApiClients` snapshot v4.10.2.0 (`netstandard2.0`,
  RestSharp 112.1.0, ServiceStack.Text.Core 6.11.0), vendored verbatim; local
  extensions stay in Core. (`src/Emby.ApiClient/OFFICIAL_SOURCE.md`)
- One official `ApiClient` per active server profile; no global client; services
  torn down before connecting elsewhere. (`Services/ConnectionManager.cs`,
  `Services/EmbyApiClient.cs`)
- Verification: Debug build passes; official-client URL/auth header checks pass;
  live calls against the real server succeed.

### A.2 Application shell and navigation — ✅ Verified

- `App.xaml.cs` creates the logger, settings, connection, nine cached views and
  the `MainViewModel`; restores the session asynchronously; applies culture,
  theme and appearance before views load; registers exception handlers.
- `MainWindow.xaml` sidebar exposes Home, Libraries, Search, Server info,
  Settings, Players, Connection and Diagnostics, plus status and Disconnect.
- `MainViewModel.Navigate` swaps cached views, sets page titles/active flags,
  triggers page loads and applies an optional 180 ms transition.
- `AppPage` values: Setup, Dashboard, Libraries, Details, Search, Server,
  Players, Diagnostics, Settings — all reachable.
- Verification: all nine WPF view smoke tests pass; build passes.

### A.3 Authentication and account management — ✅ Verified

- Three auth methods: API key, username/password, saved access token
  (`AuthMethod` in `Models/Settings.cs`; dispatch in `ConnectionManager.cs`).
- Official authenticators used: `EmbyApiKeyAuthenticator`,
  `EmbyPasswordAuthenticator`, `EmbyKnownTokenAuthenticator`.
- Identity rule: explicit stored user id → exact username match → only user on
  server → UI user selection; the first of several users is never assumed.
  (`EmbyApiClient.ResolveUserAsync`, `DashboardViewModel.AvailableUsers`)
- Password login takes the user from Emby's `/Users/AuthenticateByName` result.
- Non-destructive credential verification (`VerifyAsync`) and token-first restore
  that preserves the full credential bundle (`BuildRestoreAttempts`).
- Verification: local protocol-stub auth checks pass; live saved-profile API-key
  authentication and user-context resolution pass.

### A.4 Persistent server connections — ✅ Verified

- Multiple saved profiles: add, rename, duplicate, default, delete, active.
  (`SettingsManager`, `SetupViewModel`)
- Distinct `ConnectionStatus` lifecycle states; offline ≠ bad credential.
- `RestoreAsync` on startup (active → default → first) and explicit
  `ReconnectAsync`; profiles/secrets preserved on expired/unreachable attempts.
- `WebSocketManager` connects to `/embywebsocket`, redacts tokens in logs,
  reconnects on configurable interval and raises `AccessDenied` on 401.
- Verification: profile persistence/isolation and session-restore tests pass;
  live log shows `WebSocket started` and successful connection.

### A.5 Homepage / dashboard — ✅ Verified

- Real Emby data: My Libraries (`GetUserViewsAsync`), Continue Watching
  (`GetResumeItemsAsync`), Recently Added (`GetLatestItemsAsync`), Favorites
  (`GetFavoritesAsync`), Recently Watched (`GetItemsAsync`, `IsPlayed`).
- Section toggles, ordering (`SectionOrder`), item limit and hidden libraries
  from `HomeScreenSettings`; real summary counts; working tile commands
  (open library/item, play, favorite, watched, select user, refresh).
- Files: `ViewModels/CatalogViewModels.cs` (`DashboardViewModel`),
  `Views/DashboardView.xaml`.
- Verification: live checks for views, resume, recently added, favorites and
  search pass; WPF smoke test passes.

### A.6 Library browsing and search — ✅ Verified

- Hierarchical browsing with breadcrumbs/back/home; views cached per
  server/user and invalidated on change.
- Server-side search (`SearchViewModel`), nine type filters, played/favorite,
  genre and year filters, six sort fields × two orders, 60-item pagination,
  grid/list toggle and item actions.
- Files: `ViewModels/CatalogViewModels.cs` (`LibraryViewModel`,
  `SearchViewModel`), `Views/LibraryView.xaml`, `Views/SearchView.xaml`,
  `Views/Shared.xaml`.
- Verification: live library discovery/items/search checks pass; smoke tests pass.

### A.7 Media metadata, artwork and details — ✅ Verified

- `DetailsViewModel` binds real metadata from `GetItemAsync`: overview,
  genres, ratings, studios, directors/writers, cast, provider ids, play stats,
  media sources/streams (resolution, codecs, frame rate, bitrates, container,
  path/size), audio/subtitle tracks and child items (seasons/episodes).
- `ImageCache`: tag-keyed disk cache under `%LOCALAPPDATA%\Emby External
  Launcher\ImageCache`, shared in-flight task deduplication, atomic temp-file
  publish; URLs composed in `EmbyApiClient` with requested width.
- Verification: live metadata check passes; artwork is downloaded/cached during
  live smoke runs; image-cache tests pass.

### A.8 External player integration and playback sync — ✅ Code complete / ⚠️ runtime blocked

- Four adapters: MPC-HC web interface, VLC HTTP, mpv JSON IPC, launch-only
  custom player (`Players/*`, `PlayerFactory`, `ProcessPlayerBase`).
- `MediaResolver`: local file, UNC share, HTTP direct stream, path mappings,
  resume start position per player.
- `PlaybackManager`: `PlaybackStart`/progress/`Stop` via generated
  `PlaystateServiceApi`; WebSocket `Play`, `Playstate`, `GeneralCommand`
  (volume/mute) and `SetVolume`; resume from `UserData.PlaybackPositionTicks`.
- Verification: build + unit checks pass; runtime log confirms resolution to a
  local file, then a launch failure because MPC-HC is not installed on this
  machine (see D.1). No successful real playback was observed.

### A.9 Settings center — ✅ Verified

- 21 sections in three groups (Emby Web Settings, User Preferences, Emby Server
  Settings), data-driven secondary navigation, per-section load/save/reset.
- Runtime-applied: language/culture, theme, date/time format, default landing
  page, poster width/grid density/metadata visibility, animations, home layout,
  notification toasts, keyboard shortcuts, playback preferences.
- Persistence: `settings.json` for non-secrets; DPAPI-encrypted `secrets.dat`
  for API key/password/access token (`SettingsManager`).
- Verification: settings persistence checks pass; "Settings center exposes all
  groups and sections" test passes.

### A.10 Server administration — ✅ Code complete / ⚠️ partially tested

- Real generated API calls for dashboard, users (list/create/delete/admin
  toggle/rename), libraries (list/add/remove/scan), scheduled tasks
  (list/start/stop), logs (list/lines with redaction), server configuration
  (read + server name write), Live TV info, sync jobs, activity log and image
  URLs. (`Services/ServerAdministrationService.cs`, `SettingsViewModels.cs`)
- 401/403 mapped to permission-denied messages; no credentials in UI text.
- Verification: live read-only dashboard, library list, user list, tasks, logs
  and configuration checks pass. Mutation methods have **no** automated tests.

### A.11 Security and diagnostics — ✅ Verified

- DPAPI `CurrentUser` encryption; per-profile credential bundles; identity
  fields kept out of the secret store.
- `AppLogger` redacts token/password patterns before writing `launcher.log`;
  copy payloads exclude secrets and tokens; connection summary asserts pass.
- Diagnostics view shows redacted log entries; context menus for text,
  profiles, connection info, media, info rows and logs.
- Verification: encryption-at-rest, secret-exclusion, context-menu and
  clipboard-guard checks pass.

### A.12 Testing infrastructure — ✅ Verified

- STA console host with 119 checks covering payloads, URL normalization,
  settings persistence, profile isolation, session restore, auth/error
  classification against a labeled protocol stub, context menus, XAML wiring
  and WPF view smoke tests; optional live-server pipeline.
- Verification results in section E.

---

## B. Partially Implemented

Features that exist but are incomplete. "Works" and "missing" are stated
separately.

| Feature | What works | What remains unfinished |
| --- | --- | --- |
| Home "Recommended" section | Loads real played items and is toggleable | It is labelled "Recently Watched", not a recommendation engine; decide/implement the intended meaning |
| Appearance settings | Theme, poster size and metadata visibility are written and applied at startup | `SettingsView.xaml:171` states they apply only on next start; no live application |
| Persisted preferences | General/Display/Home/Playback fields are saved | `ShowItemCounts`, `PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`, `SubtitleLanguage`, all subtitle styling, `DesktopNotifications`, `MinimizeToTray` are not consumed at runtime |
| Keyboard shortcuts | Gesture parsing and 5 of 6 actions resolve | `"Focus search"` only navigates (does not focus); `"Play / Pause"` is deliberately skipped (no global command) |
| Library sort/view | Sorting and grid/list toggle work | Sort changes do not trigger an immediate reload; grid/list choice is not persisted |
| Details loading | Full metadata loads from `GetItemAsync` | Load is fire-and-forget; no loading indicator; `Title`/`Subtitle` are not refreshed from the full item |
| Server admin read-only pages | General/Network/Transcoding/Database display real values, Live TV/sync jobs display real data | They are display-only; `PremiereStatus` is a permanent placeholder; `RemoveLibraryAsync(refresh)` is unused; `GetDashboardAsync` bypasses `ExecuteAsync`; cancellation tokens are ignored; `RequireUser()` is dead code |
| Playback engine selection | Automatic/local order works for local files; explicit preference works | `MediaResolution.CanControlPlayback` is ignored for HTTP streams; `PlaybackMode.DirectFile` silently falls back to HTTP when the file is missing; transcode is reported as `DirectStream` |
| Playback fidelity | Start/progress/stop/pause/seek/volume commands work for controllable players | Natural player exit does not report stop for custom players; stop position differs between polling loop and `StopAsync` (`RememberPosition`); VLC can report a false stop on transient HTTP failure and never reports mute; mpv IPC has no reconnect; MPC-HC positions are whole seconds |
| Remote `Play` command | Plays the first `ItemId` | `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`, `SubtitleStreamIndex` are ignored; no repeat/shuffle/rate/next/previous commands |
| WebSocket lifecycle | Reconnect loop, redaction, 401 detection and `AccessDenied` event exist | `ConnectionManager` does not subscribe to `AccessDenied`; no heartbeat, fixed backoff, no frame-size limit; `Dispose` does not perform the full `StopAsync` teardown |
| Connection state events | `StatusChanged` is UI-marshaled | `StateChanged` is raised on the calling thread; duplicate-connection shortcut ignores the supplied secret; `MapStatus` maps `Forbidden` to generic `ConnectionError` |
| Credential storage | DPAPI store, per-profile isolation and redaction pass tests | `VlcHttpPassword` is plaintext in `settings.json`; redaction requires 20+ alphanumeric characters; persistence/encryption failures are swallowed and a decrypt failure can wipe the in-memory credential set; no atomic writes/locking |
| Test fidelity | 119 checks pass with live read-only pipeline | Two checks (`Artwork request completes without an API error`, `Playback start/progress/stop reporting completes`) are hardcoded `true`; stub-server checks are protocol-only; XAML wiring checks are regex-based; several live checks assert only non-null; conditional checks print no SKIP; no outer exception guard |
| UI text quality | All commands and views render | Mojibake strings in `AppViewModels.cs` (`Connectingâ€¦`, `âœ“`, `â€¢`, `Â·`) |

---

## C. Remaining

Features not yet implemented. Required development work is listed per item.

- ~~Dedicated internal video/audio player~~ — **Implemented**, see section G.
- ~~Unified playback architecture~~ — **Implemented** (`PlaybackSource`,
  `MediaSourceResolver`, `PlaybackSessionManager`, `IPlaybackEngine`, router and
  facade); remaining refinement: split subtitle/audio-track management into
  dedicated manager classes if track handling grows further.
- **Fullscreen audio-visual polish** — GUI clicking of player controls,
  aspect-ratio presets and true hardware-decoding selection were not manually
  exercised; controls are implemented and covered by the live engine test.
- **Real Premiere status** — requires an official API that exposes a verified
  subscription record; none exists in the current snapshot.
- **Editable server network/transcoding/database configuration** — blocked by
  the read-only official snapshot; requires either new API support or an
  explicitly documented raw endpoint.
- **Live application of appearance changes** and persistence of grid/list view.
- **Full subtitle styling applied to external players** — preferences exist but
  are not consumed.
- **Real focus-search shortcut** and global play/pause action.
- **Background REST reconnection/re-validation**, WebSocket heartbeat/backoff,
  full teardown on dispose.
- **Automated mutation tests** for server administration and a real successful
  external-player launch test.
- **Test harness cleanup** — replace the two unconditional assertions,
  strengthen weak live checks, add SKIP lines and an outer exception guard.
- **Secret hygiene** — move VLC HTTP password into the DPAPI store and widen
  redaction; atomic/locked settings writes.
- **Future ideas** (not committed work): simultaneous
  multi-server sessions, offline caching, notification center/tray, UI
  localization, playlists/next-episode automation, Live TV guide, plugin
  management, update checks, cross-platform target.

---

## D. Blocked / Failed

### D.1 External video playback cannot be verified on this machine — ⚠️ BLOCKED

- Exact error from `artifacts/debug/logs/launcher.log`:
  `System.InvalidOperationException: Could not launch MPC-HC: The player
  executable was not found.` → inner
  `System.IO.FileNotFoundException: The player executable was not found.`
  (`ProcessPlayerBase.Launch`, `MpcHcAdapter.PlayAsync`,
  `PlaybackManager.StartCoreAsync`). Observed twice for items "The Uprising"
  and "After Hours", both resolved successfully to local files first.
- Cause: no configured/detected MPC-HC executable; player paths/settings must
  be installed or pointed at a real executable. This is an environment
  dependency, not a code defect.
- Consequence for external playback only: no successful external launch observed.
  Normal video/audio playback is no longer blocked — it now runs in the
  internal LibVLC engine, verified in section G.6.

### D.2 Emby Premiere information — ⚠️ BLOCKED BY API

- No verified subscription record is exposed by the official client snapshot.
  The UI intentionally reports:
  `"The Emby API used by this client does not expose a verified Emby Premiere
  subscription record. Nothing is assumed here."`

### D.3 Server network/transcoding/database editing — ⚠️ BLOCKED BY CLIENT SNAPSHOT

- The vendored official client exposes these as read-only; the UI states this
  explicitly. Mutation requires upstream API support or a documented raw
  endpoint.

### D.4 Optional test groups not performed — ⚠️ GATED

- Authenticated server checks were skipped:
  `SKIP authenticated server tests (set EMBY_TEST_API_KEY or
  EMBY_TEST_USER/EMBY_TEST_PASSWORD)`.
- Playback reporting was skipped: `EMBY_TEST_PLAYBACK` was not set.
- These are credential/configuration gates, not code failures.

### D.5 Server administration mutation tests — ⚠️ NOT PERFORMED

- No automated create/delete user, add/remove library, start/stop task or
  save-server-name test was run. These require a disposable writable server or
  an elevated test account; only read-only live checks were executed.

### D.6 Historical startup failures — ℹ️ RESOLVED / NOT CURRENT

- `artifacts/debug/logs/build.log` records two old failures: exit code `-1`
  and `-532462766` (19-Dec-26) plus one failed build caused by a temporary
  `__temp_build_error.cs`. The latest recorded launches ended normally and the
  current Debug build passes. They are noted for history only.

---

## E. Verification

### E.1 Build

| Command | Result |
| --- | --- |
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | ✅ Build succeeded, 0 warnings, 0 errors (2026-12-20) |

### E.2 Test runs

| Configuration | Result |
| --- | --- |
| `dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug` | ✅ `RESULT: 104 passed, 0 failed` |
| Same with `EMBY_TEST_SAVED_PROFILE=1` | ✅ `RESULT: 119 passed, 0 failed`; `SKIP authenticated server tests ...` |

### E.3 Tests passed (highlights)

- Copy payloads, URL normalization and official-client auth header checks.
- Settings persistence, profile isolation, encryption-at-rest, session restore.
- Auth/error classification against the labeled protocol stub (12 checks).
- Context menus and clipboard guards (28 checks), XAML wiring (8), WPF view
  smoke tests (9), settings-center group/section exposure, gesture parsing.
- Live read-only pipeline with the saved desktop profile: authentication,
  user context, library discovery, items ("Movies"), metadata ("After Hours"),
  resume, recently added, favorites, search, dashboard, library list, user
  list, scheduled tasks, log list, configuration, WebSocket URL and external
  player direct-stream URL.

### E.4 Tests failed

- None in the two runs above (0 failed).

### E.5 Tests not performed

- Authenticated block (`EMBY_TEST_API_KEY` or `EMBY_TEST_USER` +
  `EMBY_TEST_PASSWORD`).
- Playback reporting (`EMBY_TEST_PLAYBACK=1`).
- Successful external-player launch / real video playback (D.1).
- Server administration mutation methods.
- Release build and Release EXE run.
- Real rendering verification of the light/system theme and true fullscreen.

### E.6 Known runtime errors / caveats

- MPC-HC executable not found (D.1) — real runtime error.
- Two always-`true` test assertions mean artwork/playback checks do not prove
  success; see B (Test fidelity).
- Stub-server checks prove protocol handling only, not live-server compatibility.
- Several live checks assert only `is not null`; conditional checks can silently
  disappear without a SKIP line; one unhandled live exception would abort the
  run before the RESULT line.
- Earlier historical exit codes `-1` and `-532462766` are not reproducible in
  the current build.

---

## F. Technical diagnosis (media experience overhaul, 2026-12-20)

Concise audit of the current source before changes:

1. **Duplicate home loads (confirmed).** `MainViewModel.OnConnectedAsync()` calls
   `Dashboard.LoadAsync()` and then `Navigate(AppPage.Dashboard)`, which calls
   `Dashboard.LoadAsync()` again. Every connect/restore fetches the whole home
   page twice. `Navigate` reloads Home/Libraries/Settings on every visit with
   no TTL or in-flight deduplication.
2. **No UI virtualization (confirmed).** `DashboardView.xaml` hosts section items
   in `ItemsControl` with a horizontal `StackPanel`; all tiles are realized and
   all images requested at once. `LibraryView.xaml` uses a `VirtualizingStackPanel`
   but without recycling.
3. **Sequential, uncached API work (confirmed).** `DashboardViewModel.LoadAsync`
   issues up to 5 calls serially; `DetailsViewModel` re-fetches an item it was
   already given; image requests are fired per tile with no concurrency cap.
4. **Playback failure (confirmed at runtime).** External launch failed with
   `The player executable was not found.` (MPC-HC not installed). No internal
   video/audio engine exists; controllable-adapter fidelity gaps remain
   (VLC false stop/mute, mpv IPC reconnect, custom launch-only).
5. **Resource lifecycle (confirmed).** `PlaybackManager.Dispose` and
   `WebSocketManager.Dispose` cancel tokens but do not await loops, close
   sockets, stop processes or unsubscribe all events; `ImageCache` has no
   eviction; several `HttpClient` instances and process handles are never disposed.
6. **Error presentation (confirmed).** Errors are written into `ErrorText` and
   empty sections are cleared on reload; there is no retry action and failures
   are not distinguished from genuine empty results in the UI.

Fix order: stability/duplicate work → performance/virtualization → internal
video → internal audio → playback synchronization → UI polish.

---

## G. Media experience overhaul (2026-12-20)

Implemented after the initial audit in section F. Priority order was stability,
performance, internal video, internal audio, Emby synchronization, then UI.

### G.1 Unified playback architecture — ✅ Implemented

- `src/EmbyLauncher.Core/Services/PlaybackModels.cs` — engine-agnostic
  `PlaybackSource`, track/status/session event types and `IPlaybackEngine`.
- `MediaSourceResolver.cs` — resolves real Emby `MediaSources` into direct
  stream or transcode URLs, using server-provided `DirectStreamUrl`/
  `TranscodingUrl` and the documented URL builders; exposes verified audio,
  subtitle and video track metadata; never assumes server filesystem paths.
- `PlaybackSessionManager.cs` — single owner of the Emby lifecycle
  (start, throttled progress, pause/resume, volume, stop/completion). Reports
  are serialized through a semaphore and a stop is emitted at most once.
- `PlaybackManager.cs` — facade that selects the internal engine or a legacy
  external adapter; routes WebSocket `Play`/`Playstate`/`GeneralCommand` with
  start position, media source, audio and subtitle indices; honors
  `RememberPosition` consistently and fixes natural-exit stop reporting.
- `App/Services/Internal/LibVlcEngine.cs` — in-app engine using LibVLCSharp +
  native LibVLC; throttles TimeChanged (2 s) for Emby while exposing an
  unthrottled UI status stream; handles seek, volume, mute, track selection,
  fullscreen-capable host and proper disposal.
- `PlaybackEngineRouter.cs` + `AppPlaybackFacade.cs` — one active engine at a
  time; the facade rebinds to the per-profile `PlaybackManager` created on
  connect, so engine registration survives reconnects.
- New dependencies: `LibVLCSharp 3.10.2`, `LibVLCSharp.WPF 3.10.2`,
  `VideoLAN.LibVLC.Windows 3.0.24` (App project only, Debug and Release).

### G.2 Dedicated video player — ✅ Implemented

- `Views/VideoPlayerView.xaml(.cs)` — cinematic surface, auto-hiding controls,
  seek bar, current/total time, play/pause, stop, volume/mute, audio and
  subtitle selectors, fullscreen, back, playback information and error state.
- Keyboard: Space, ←/→, ↑/↓, F, M, Escape; text inputs are excluded.
- `VideoPlayerViewModel` uses real stream/track data from `PlaybackSource`.

### G.3 Dedicated audio player — ✅ Implemented

- `Views/AudioPlayerView.xaml(.cs)` — album artwork, track/artist/album,
  transport, seek, volume, queue, shuffle, repeat; `MiniPlayerView` remains
  visible while navigating and audio continues across pages.
- `AudioPlayerViewModel` — queue, next/previous, shuffle/repeat cycling,
  independent artwork loading; settings persist shuffle/repeat/volume/mini-player.

### G.4 Performance and stability — ✅ Implemented

- Dashboard: TTL cache + in-flight dedupe, `Task.WhenAll` parallel queries,
  no duplicate load on connect; virtualizing ListBoxes with recycling;
  poster placeholders while artwork loads; image concurrency capped and
  best-effort cache eviction by MB; page size from `PerformanceSettings`.
- Playback/WebSocket/player adapters now dispose processes, sockets, HTTP
  clients, IPC pipes and event subscriptions; duplicate Emby stop reports
  eliminated; 401 from WebSocket `AccessDenied` is observed by the facade.

### G.5 Homepage and library — ✅ Implemented

- Cinematic featured hero from real resume/recently-added data with backdrop,
  title, year/rating, Play and Details.
- Library "♫ Play all" sends the folder's real audio tracks to the music player.
- Settings center gained internal-player, listening and performance controls,
  all persisted and applied (`SettingsViewModels.cs`, `SettingsView.xaml`).

### G.6 Verification — ✅ PASS

| Check | Result |
| --- | --- |
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | ✅ 0 warnings, 0 errors |
| Existing suite with `EMBY_TEST_SAVED_PROFILE=1` | ✅ 119 passed, 0 failed |
| Full suite with `EMBY_TEST_INTERNAL_PLAYBACK=1` | ✅ 125 passed, 0 failed |
| Internal engine opens a live Emby stream | ✅ PASS |
| Internal engine advances playback position | ✅ PASS (`Player.Time > 0`) |
| Emby session start/progress/stop without conflict | ✅ PASS |
| Debug EXE launched via publish/`Start Emby Client DEV.bat` workflow | ✅ startup clean; engines ready; router registered on connect |
| Runtime errors in current session | None observed |

Gated/not performed: authenticated test block (`EMBY_TEST_API_KEY` or user +
password), opt-in playback reporting flag, real GUI clicking of player
controls, admin mutation tests, Release build. A virtualizing ListBox with
`SelectionMode="None"` was corrected to `Single` after a smoke test exposed an
invalid XAML enum value; all view smoke tests pass again.

---

## H. Documentation research — Emby Theater reverse engineering (2026-12-20) — ✅ Research complete (docs only)

Stage 1 research task: documentation-first reverse engineering of Emby Theater Windows and its
companion Electron project, with a migration blueprint for Emby External Launcher.
**No application source, API implementation, tests, homepage or build output was modified.**

### Deliverables

- Documentation root: `D:\Project\EMBY External Launcher\EMBY Theater APP REA Invastigation Docs\`
  - top-level research documents `00`–`10` (architecture, stack, navigation, design, API,
    authentication, playback, performance, feature inventory, migration strategy)
  - `Pages/` — Startup, Home, Libraries, Media-Details, Search, Playback, Settings, Connections,
    Other, Live-TV, Server-Administration (every page document contains an Implementation
    Blueprint for Emby External Launcher)
  - `Backend/` — endpoint inventory, data models, auth flow, library flow, metadata/artwork,
    playback flow, WebSocket/events, caching/storage
  - `UI-Reference/` — page/component inventories, design tokens, genuine screenshot
    (`Screenshots/startup-welcome.png`)
  - `Migration/` — feature comparison, existing-app audit, roadmap, dependency mapping,
    acceptance tests
- Reference clones (isolated from `src/`): `EMBY Theater GIT Clonned/emby-theater-windows`
  (`6087ca4`), `emby-theater-electron` (`db0f4c8`, tag `3.0.21`), `Emby.ApiClients`
  (`f8499bd`, client `4.10.2.0` — same commit as vendored `src/Emby.ApiClient`).
- Read-only evidence saved under `EMBY Theater GIT Clonned/live-evidence/`: fetched Emby web
  client files from `http://localhost:8096/web/` (4.10.3.0) and `https://tv.emby.media/`
  (26.0.58), plus runtime launch notes/logs.

### Key findings (evidence in `00-Research-Overview.md`)

- The Windows repo is a WinForms process host (.NET Framework 4.6.2) that launches Electron and
  serves a legacy localhost:8154 bridge; it contains **no UI screens** and no auth/API logic.
- The Electron shell (`main.js`) loads the hosted web client
  `https://tv.emby.media/index.html?autostart=false` (observed `26.0.58`) and provides native
  bridges (apphost, filesystem, UDP 7359 server discovery, Wake-on-LAN, refresh-rate helper,
  CEC, child processes, libmpv plugin). All pages/navigation/settings/API calls live in the
  hosted web frontend (route table captured: 81 objects in 4.10.3.0 / 82 in 26.0.58).
- DirectShow/MadVR claimed by the Windows README is not present in the clone (only
  `.gitignore` paths + one log-filter string); the only verified reference playback engine is
  the libmpv Electron plugin. Do not plan DirectShow/MadVR parity.
- Runtime launch of the unchanged Electron shell with the Windows-bundled Electron 8.5.2
  (Electron repo declares ^9.4.0; no electron in its node_modules) opened a window and showed
  the hosted splash; it stalled because the hosted app's service worker stayed `installing`
  under Electron 8.5.2. With a research-only DevTools workaround (unregister SW + block
  `serviceworker.js` + reload) the app rendered `#!/startup/welcome.html` (genuine screenshot
  kept) and then auto-advanced to a sign-in route for the local server. No credentials were
  entered and no authenticated Home/library capture was performed.

### Verification performed for this research

- Source inspected: both reference repos + `Emby.ApiClients` clone + current `src/`, `tests/`,
  and all `Planned Features` docs.
- Live read-only checks: local server `GET /System/Info/Public` (HTTP 200, `4.10.3.0`); static
  web client fetches from localhost `/web` and `tv.emby.media` (HTTP 200).
- Research docs verification: file tree present, links checked, counts recorded in final report.
- **Not performed in this research:** running `dotnet build`/test host or any application run
  (no application files changed); building the legacy Windows solution (no MSBuild/.NET Framework
  4.6.2 tooling; `packages/` absent); standalone Electron install (`node_modules/electron`
  absent). Last recorded launcher build/test results in section E/G remain the reference.

### Incomplete / unverified areas (recorded in docs)

- Authenticated runtime screens (Home, Libraries, Details, Search, Settings, player rendering)
  were not captured; documented from fetched hosted-frontend source and labelled accordingly.
- Large minified modules (`item.js`, `videoosd.js`, `playbackmanager.js`, `apiclient.js`,
  `list.js`, `settings/*.js`) were inspected by targeted symbol/string search and excerpts, not
  fully line-by-line; unverified specifics are marked `[INFERRED]`/`[UNVERIFIED]` in docs.
- DirectShow/MadVR implementation, historical 2020-era hosted frontend bundle, Emby Connect,
  Live TV UI, server notification config, and admin mutations on the real server were not
  exercised. Existing launcher gaps were only documented (see `Migration/Existing-App-Audit.md`).

Files added/changed by this task: only files under
`EMBY Theater APP REA Invastigation Docs/` and this appended section.

---

## I. Real Emby connection, login, API, metadata & library repair (2026-12-20)

Task: rebuild/fix real Emby Server connection, login (Emby Connect + manual), API
communication, metadata/artwork retrieval and the library system. Research folder was
read-only; no reference assets were copied.

### I.1 Root causes found in the existing implementation

1. **No Emby Connect at all** — `ConnectServiceApi` existed in the vendored client but
   the cloud sign-in (`connect.emby.media/service/user/authenticate`), linked server list
   (`service/servers?userId=`) and server token exchange (`GET /Connect/Exchange`) were
   not implemented.
2. **No LAN discovery** — no UDP 7359 `"who is EmbyServer?"` probe existed.
3. **Credentials could be sent to an unverified endpoint** — password login posted
   directly to whatever URL was entered; only an explicit "Verify" click probed
   `System/Info/Public`. A non-Emby HTTP server returning 200 could be reported as
   reachable.
4. **Address composition bug** — typing `192.168.0.104:8096` into the Host field while
   the Port field held `8096` produced `http://192.168.0.104:8096:8096`; the full-URL
   path ignored the documented `:443`/`:8920` HTTPS default.
5. **Error classification gaps** — TLS/certificate failures, DNS failures, refused
   connections and "reachable but not Emby" collapsed into generic network/connection
   errors; 403 was mapped to generic `ConnectionError`.
6. **Password verification bug** — `ConnectionManager.VerifyAsync` for
   `AuthMethod.UserPassword` called the access-token verifier once a `UserId` existed,
   treating the password as a token.
7. **Duplicate-connection shortcut ignored the supplied secret** (returned success for
   any secret on an already-connected profile).
8. **Failed auth attempts raised session-expired** — the API `Unauthorized` event was
   subscribed before login, so a wrong token/password triggered `SessionExpired`.
9. **`WebSocketManager.AccessDenied` was not wired** to the connection state.
10. **Homepage hardcoded five local sections** although the local Emby Server 4.10.3.0
    exposes real server home sections (`List<ContentSection>` + section items).
11. No cancellation of connection attempts, no distinct live connection stage text, and
    no Emby Connect credential persistence.

### I.2 Implementation

- **Emby Connect cloud client** (`src/EmbyLauncher.Core/Services/EmbyConnectService.cs`,
  `Models/ConnectModels.cs`): pooled `HttpClient`; documented `X-Application` header;
  `POST user/authenticate` form `{nameOrEmail, rawpw}` (with a live-verified 404
  fallback to `user/Authenticate` because the live service is case-sensitive for the
  action segment); `GET user?id=` and `GET servers?userId=` with
  `X-Connect-UserToken`; maps `{Id, SystemId, Name, AccessKey, Url, LocalAddress}`.
  Tokens/passwords never logged. 400 on sign-in is reported as invalid credentials.
- **Direct server exchange** (`EmbyApiClient.AuthenticateConnectExchangeAsync`):
  anonymous preflight → generated `ConnectServiceApi.GetConnectExchange` with a
  client-supplied authenticator sending `X-Emby-Token` + Emby authorization/client/
  device headers → `LocalUserId` + local `AccessToken` → official
  `EmbyKnownTokenAuthenticator` for all further traffic. `ServerNotLinked` is reported
  distinctly for rejected/expired exchange keys. Media/library traffic never uses Emby
  Connect.
- **Server verification preflight** (`EmbyApiClient.TestConnectionAsync`,
  `PreflightAsync`): `System/Info/Public` must contain a non-empty `Id` and
  `ServerName`; cached 30 s per client. All auth methods (password, API key, token,
  Connect exchange) preflight anonymously before sending credentials. New
  `AuthIssue.NotEmbyServer`, `TlsError`, `ServerNotLinked` and `ConnectionStatus`
  `NotEmbyServer`, `TlsError`, `NotAuthorized`.
- **Address handling** (`Services/ServerAddress.cs`): `Normalize`, `TryValidate`,
  `TryBuildUrl`; accepts bare host, `host:port`, complete URL, bracketed IPv6,
  `:443`/`:8920` ⇒ https, rejects whitespace, embedded credentials, query/fragment,
  out-of-range ports; UI host+port composition fixed.
- **LAN discovery** (`Services/ServerDiscoveryService.cs`): UDP4 broadcast probe
  `"who is EmbyServer?"` to 255.255.255.255 + per-interface broadcasts on 7359,
  JSON reply parsing, UDP source IP substituted as host while preserving port,
  de-dupe by Id, timeout/cancel, graceful socket-error handling; injectable endpoint
  for loopback tests.
- **ConnectionManager**: Emby Connect sign-in / saved-account restore / sign-out /
  server probing (identity must match `SystemId`) / `ConnectViaEmbyConnectAsync`
  (tries Local/Manual/Remote addresses, verifies identity before exchange, reuses or
  creates profile, persists connect linkage); `SignInToEmbyConnectAsync`,
  `LoadSavedConnectAccountAsync`, `ProbeConnectServersAsync`, `DiscoverServersAsync`;
  Connect profile restore re-exchanges an expired local token via stored Connect
  credentials; duplicate-connect shortcut now validates the supplied secret;
  `WebSocket.AccessDenied` → `OnApiUnauthorized` (only for an established session);
  UI-thread marshaling for `StateChanged`; real stage messages (`Connecting…`,
  `Server identified…`, `Authenticating…`, `Loading user information…`).
- **Credential store** (`Models/Settings.cs`, `SettingsManager.cs`): DPAPI bundle
  extended with `ConnectAccessToken`, `ConnectUserId`, `ConnectExchangeToken`,
  `ConnectServerId`, `ConnectUserName`; global Connect session stored under a reserved
  DPAPI key; atomic temp-file writes for `settings.json` and `secrets.dat`; lock
  around secret access; profile copy carries Connect linkage.
- **Setup UI** (`Views/SetupView.xaml(.cs)`, `ViewModels/AppViewModels.cs`): Emby
  Connect / Manual server mode switch, Emby Connect sign-in form + saved-session
  restore + linked-server list with reachability status and Connect buttons +
  refresh/sign-out; manual editor keeps host/port/HTTPS/base path/username/password/
  API key/token; "Find servers" LAN discovery list with Use action; live connection
  status text; Cancel button cancels the active operation; remote HTTP approval
  applies only outside localhost/private LAN; fixed mojibake strings.
- **Homepage** (`CatalogViewModels.cs`, `EmbyApiClient.cs`): uses
  `GetHomeSectionsAsync` (`GetUsersByUseridHomesections`) +
  `GetHomeSectionItemsAsync` (`GetUsersByUseridSectionsBySectionidItems`) on Emby
  Server ≥ 4.10.0.4, with per-section parallel fetch and legacy five-section fallback;
  added `GetNextUpAsync` (`GetShowsNextup`) and
  `GetLatestItemsViaLatestAsync` (`GetUsersByUseridItemsLatest`); `GetLatestItemsAsync`
  now uses the documented `/Items/Latest` endpoint.
- **Docs/build**: created `Development Timeline.md`; updated `README.md`,
  `Planned Features/Planned Implementation.md` (two checkboxes) and this section.

### I.3 Tests added (protocol stubs only)

Address parsing (10 checks); UDP discovery probe/parse/timeout (3); non-Emby HTML
endpoint rejection before credentials (3, asserts zero `AuthenticateByName` requests);
Emby Connect stub cloud (invalid password, session, linked servers, user, exchange,
invalid exchange key, full `ConnectionManager` flow, direct views call, profile
linkage, no tokens in settings.json, DPAPI session, bundle fields, restore, expired
local token re-exchange) (16); HomeSections/NextUp/Latest against stub (5); connection
manager hardening (preflight+token connect, duplicate connect wrong/right secret,
cancellation) (4); Setup view model address/mode checks (3). Stub WebSocket route now
returns 400 (not 401) so the stub does not simulate a revoked session.

### I.4 Verification results

| Check | Result |
| --- | --- |
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | ✅ 0 warnings, 0 errors |
| Default test run | ✅ 148 passed, 0 failed |
| `EMBY_TEST_SAVED_PROFILE=1` | ✅ 166 passed, 0 failed |
| `EMBY_TEST_SAVED_PROFILE=1 EMBY_TEST_LIVE_CONNECT=1` | ✅ 167 passed, 0 failed |
| Live local Emby Server 4.10.3.0 (saved profile, read-only) | ✅ auth, views, items, metadata, resume, latest, favorites, search, home sections (`My Media [userviews]`, `Continue Watching [resume]`, `Continue Listening [resumeaudio]`, `On Now [onnow]`, `Latest Movies [latestmedia]`), section items, Next Up |
| Live Emby Connect endpoint (invalid credential probe) | ✅ reachable, invalid credentials classified `InvalidCredential` |
| Live local server `GET /Connect/Exchange` route probe (bogus key) | ✅ HTTP 401 (route exists, auth required) |
| Debug publish + `Start Emby Client DEV.bat` | ✅ `artifacts\debug\EmbyLauncher.App.exe` rebuilt & launched; log: window shown → `Test OK: DESKTOP-HC6OTTK 4.10.3.0` → connected → `Home: Loaded 5 server home section(s)` → exit code 0 |
| Real Emby Connect account sign-in end-to-end | ⚠️ NOT PERFORMED — no real account credentials in this environment |

Observed environment note: right after a fresh publish, the first LibVLC engine creation
took ~15 s in this environment (likely native DLL scanning); warm starts create both
engines in <1 s. Startup still completed and connected normally.

### I.5 Remaining / limitations

- Live Emby Connect sign-in with a real account and exchange against a real linked
  server was not exercised; the cloud endpoint was probed live with invalid credentials
  and the complete flow was verified against labeled local protocol stubs. The sign-in
  path includes a live-observed case fallback (`user/authenticate` -> `user/Authenticate`)
  for the 404 on the live service.
- Emby Connect sign-up / PIN linking flows are not implemented (out of scope).
- Live GUI clicking of the new Emby Connect / discovery controls was not performed; WPF
  layout smoke tests and view-model checks pass.
- Existing pre-existing backlog items outside this task remain as listed in B/C.

---

## J. Customizable remote key bindings, Windows mouse input & Android full-screen touchpad (2026-12-21) - ✅ IMPLEMENTED / CODE-LEVEL VERIFIED

- **Fixed mappings replaced:** fixed `RemoteCommands`/source shortcut strings were removed as runtime behavior; `RemoteCommands` now holds stable logical action IDs, labels, categories, default gestures and uppercase aliases (`NEXT_CHAPTER` etc). Default chapter bindings are `Ctrl+PageUp` / `Ctrl+PageDown` (unique; previous collision with scroll `PageUp`/`PageDown` fixed).
- **Key bindings:** `RemoteKeyBindingStore` persists `RemoteSettings.KeyBindings` (canonical gesture or empty = unbound), broadcasts catalog updates to connected Android clients via `{"type":"bindings"}`; parser/formatter/chord compiler supports Ctrl/Alt/Shift/Win and single keys (letters, digits, F1–F24, navigation/editing, OEM/media).
- **Settings editor:** Settings → Remote Controls (`app-remote-controls`) with Navigation/Playback/Chapters/Audio/Audio Tracks/Subtitles/Display groups; Record Key capture via Window `PreviewKeyDown`, modifier-only rejected, conflict warning dialog with Replace/Cancel, Clear, Reset, Restore Defaults, Save Changes, Cancel Changes, persistence across restarts.
- **Windows input:** `WindowsInputInjector` uses `user32.dll SendInput` for atomic key chords and relative mouse movement, left/right/middle click, double click, button down/up, wheel; tracks held mouse buttons and releases on disconnect/server stop/ReleaseAllInputs. `RemoteCommandRouter` uses configured key injection for foreground apps and preserves direct launcher playback when launcher is the active media foreground window.
- **Protocol:** logical `type:"command"` unchanged; separate `type:"mouse"` with validated actions `move`, `leftClick`, `rightClick`, `doubleClick`, `middleClick`, `leftDown`, `leftUp`, `rightDown`, `rightUp`, `wheel`, optional request `id` → `mouseResult`; separate touchpad rate bucket; validation of action names, integer deltas/ranges; release held inputs on socket close/stop.
- **Android touchpad:** header Mouse button opens full-screen fixed overlay (`touchpadOverlay`) covering the whole screen; pointer events send relative moves batched with `requestAnimationFrame`, tap → leftClick, double tap → doubleClick, 460 ms hold → leftDown drag with leftUp on release, dedicated right-click control, two-finger vertical drag → wheel, Exit/Android back/visibility/disconnect cleanup; added Prev/Next Chapter buttons; handles live bindings updates; no APK rebuild needed for binding changes.
- **Verification:** `dotnet build` 0 warnings/0 errors; default tests `242 passed, 0 failed` (key parsing/chords, INPUT layout 40 bytes x64, defaults/aliases, store/catalog/broadcast, server key injection + unbound NO_BINDING, mouse protocol validation/actions, disconnect release, settings record/conflict/save/cancel/persistence, Android/UI structure checks, WPF smoke); Android `node --check` + 35 element IDs check passed; `gradle assembleDebug` successful → `android/app/build/outputs/apk/debug/app-debug.apk` copied to `artifacts/apk/EmbyRemote-debug.apk`; Windows Debug publish → `artifacts/debug/EmbyLauncher.App.exe`; `Start Emby Client DEV.bat` points to that Debug exe.
- **Unverified:** live native SendInput into real text editor/browser/media apps and physical Android touchscreen gestures were not exercised because the task instructed not to launch the app for testing and no Android device/emulator image is available. Physical Win-key recording may be intercepted by Windows; parser/injector support Win. Direct launcher foreground playback still routes to launcher playback controller; key injection applies to other foreground apps.

---

## Update rules

Update this file whenever a significant feature is implemented, modified,
tested or blocked:

1. Move the item between A/B/C/D as appropriate; never delete it silently.
2. Record the exact files, commands, results and error messages.
3. Record failed/unrun tests and unresolved technical problems honestly.
4. Keep `Planned Implementation.md` and `Instruction.md` in sync.
5. Never claim success without verification.
