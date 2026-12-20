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
| Test host (default, no credentials) | ✅ 104 passed, 0 failed |
| Test host (`EMBY_TEST_SAVED_PROFILE=1`) | ✅ 119 passed, 0 failed, 1 SKIP |
| Live Emby data pipeline (read-only) | ✅ PASS against `http://localhost:8096` |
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
- **Future ideas** (not committed work): Emby Connect sign-in, simultaneous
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

## Update rules

Update this file whenever a significant feature is implemented, modified,
tested or blocked:

1. Move the item between A/B/C/D as appropriate; never delete it silently.
2. Record the exact files, commands, results and error messages.
3. Record failed/unrun tests and unresolved technical problems honestly.
4. Keep `Planned Implementation.md` and `Instruction.md` in sync.
5. Never claim success without verification.
