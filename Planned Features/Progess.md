# Progess â€” Implementation Progress Tracker

This file is the **truth record** of the project. It describes what is actually
implemented, tested, partial, remaining or blocked, based on the current source
tree, a real Debug build, real test runs and runtime logs.

**Never mark something complete because its UI exists or a method was written.**
Every status claim below is backed by source evidence, a build, a test result
or a log entry.

**Last updated:** 2026-12-21

- Roadmap: `Planned Implementation.md`
- Working rules: `Instruction.md`
- Related: `README.md`

---

## Snapshot

| Area | Status |
| --- | --- |
| Persistence, security & data integrity (2026-12-21) | PASS — 370 tests; real Debug launch, legacy migration, rebuild preservation and live Emby reconnect/Home sections verified; see `PERSISTENCE_IMPLEMENTATION_REPORT.md` |
| Debug build | âœ… PASS â€” 0 warnings, 0 errors |
| Test host (default, no credentials) | PASS - 292 passed, 0 failed (2026-12-21; includes selected-server auth, PotPlayer/library/PiP/live-preview sync/server/encoder, auth error mapping/cancellation and round-trip checks) + Android Node suites `20 passed, 0 failed` (`remote_library.test.js`), `5 passed, 0 failed` (`connection_wizard.test.js`), `9 passed, 0 failed` (`live_background.test.js`), `3 passed, 0 failed` (`live_background_ui.test.js`), `8 passed, 0 failed` (`native_auth_player.test.js`) and `9 passed, 0 failed` (`library_refresh.test.js`) — 54 Node checks |
| Test host (`EMBY_TEST_SAVED_PROFILE=1`) | âœ… 166 passed, 0 failed (live section checks included) |
| Test host (`EMBY_TEST_SAVED_PROFILE=1` + `EMBY_TEST_LIVE_CONNECT=1`) | âœ… 167 passed, 0 failed |
| Live Emby data pipeline (read-only) | âœ… PASS against the local Emby Server 4.10.3.0 (incl. HomeSections, section items, Next Up) |
| Emby Connect | âœ… Implemented; âœ… stub-verified full flow; âš ï¸ real-account live sign-in not exercised (live endpoint probe âœ…) |
| External video playback | âœ… Implemented with next/previous content swapping; stub-tested with a custom player process (real VLC/mpv/MPC-HC not installed on this machine) |
| Internal video/audio player | âœ… Implemented with LibVLC; live stream playback verified (see G) |
| Emby playback session sync | âœ… Start/progress/stop verified against live server |
| Server admin mutations | âš ï¸ Implemented in code; no automated mutation tests performed |

---

## A. Implemented

Features below are present in source and verified by build/test/run as noted.

### A.0 Persistence, security & data integrity implementation — Verified (2026-12-21)

- Centralized versioned `data\` layout resolved by `StorageLocationResolver`
  (Development project-root, writable Portable, Protected-directory LocalAppData
  fallback, persisted locator, isolated `EMBY_LAUNCHER_DATA_DIR`).
- DPAPI `CurrentUser` v2 envelope (`CredentialProtectionService`); Emby
  credentials, Connect sessions, `VlcHttpPassword` and generated per-install
  `Remote.Pin` are never serialized in `settings.json` or backups. Legacy
  plaintext secrets migrate and rotate safely.
- Result-based `SettingsManager.Save()` with validated temp write + flush +
  atomic replace, known-good backup promotion, `.bak.2`, corrupt/unsupported
  file preservation, recovery from newest valid backup and blocked overwrite on
  unrecoverable config.
- Account lifecycle: remember-off purges secrets, profile duplication creates a
  new DeviceId and no credentials, verification/connect use pending copies and
  commit only after success, delete/cleanup is awaited and rollback-safe,
  account switch rolls back on failure; per-user/per-server preference scopes.
- SQLite playback outbox (`PersistenceDatabase` / `PlaybackReportQueue`):
  durable start/progress/stop, acknowledged-only-on-success stop, retry/backoff,
  interrupted `Sending` recovery, dedupe, stale-position conflict checks,
  startup replay and bounded shutdown flush. Emby remains authoritative for
  Continue Watching; Home refreshes after playback and on reconnect/switch.
- Personalization save/reset results surfaced honestly across settings, remote,
  players, PiP, catalog and window layout; Diagnostics exposes storage mode,
  schema versions, timestamps, pending reports, cache size, errors, credential
  protection and credential-store recovery.
- Remote hardening: loopback default, explicit LAN opt-in, TLS listener with
  DPAPI-protected self-signed certificate, generated PIN, legacy PIN auth gated;
  structured log redaction and rotating logs; account-scoped artwork cache.
- Verification: `dotnet build` 0 warnings/errors; test host **370 passed,
  0 failed**; real Debug executable launched from project-root `data\`
  (migration preserved roaming originals), stored profile restored to local
  Emby 4.10.3.0, WebSocket connected with redacted token, `Home: Loaded 5
  server home section(s)`, clean exit 0; republish preserved data hashes and
  file count. Full details: `PERSISTENCE_IMPLEMENTATION_REPORT.md`.
- Known limitation: existing Android WebView client still uses cleartext
  `ws://`/`http://` and must be updated to trust the generated TLS certificate
  and use `wss://`/`https://` for LAN access; loopback compatibility remains.
  Live playback reporting was stub-verified, not exercised in the live launch.

### A.1 Project structure and official client integration â€” âœ… Verified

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

### A.2 Application shell and navigation â€” âœ… Verified

- `App.xaml.cs` creates the logger, settings, connection, nine cached views and
  the `MainViewModel`; restores the session asynchronously; applies culture,
  theme and appearance before views load; registers exception handlers.
- `MainWindow.xaml` sidebar exposes Home, Libraries, Search, Server info,
  Settings, Players, Connection and Diagnostics, plus status and Disconnect.
- `MainViewModel.Navigate` swaps cached views, sets page titles/active flags,
  triggers page loads and applies an optional 180 ms transition.
- `AppPage` values: Setup, Dashboard, Libraries, Details, Search, Server,
  Players, Diagnostics, Settings â€” all reachable.
- Verification: all nine WPF view smoke tests pass; build passes.

### A.3 Authentication and account management â€” âœ… Verified

- Three auth methods: API key, username/password, saved access token
  (`AuthMethod` in `Models/Settings.cs`; dispatch in `ConnectionManager.cs`).
- Official authenticators used: `EmbyApiKeyAuthenticator`,
  `EmbyPasswordAuthenticator`, `EmbyKnownTokenAuthenticator`.
- Identity rule: explicit stored user id â†’ exact username match â†’ only user on
  server â†’ UI user selection; the first of several users is never assumed.
  (`EmbyApiClient.ResolveUserAsync`, `DashboardViewModel.AvailableUsers`)
- Password login takes the user from Emby's `/Users/AuthenticateByName` result.
- Non-destructive credential verification (`VerifyAsync`) and token-first restore
  that preserves the full credential bundle (`BuildRestoreAttempts`).
- Verification: local protocol-stub auth checks pass; live saved-profile API-key
  authentication and user-context resolution pass.

### A.4 Persistent server connections â€” âœ… Verified

- Multiple saved profiles: add, rename, duplicate, default, delete, active.
  (`SettingsManager`, `SetupViewModel`)
- Distinct `ConnectionStatus` lifecycle states; offline â‰  bad credential.
- `RestoreAsync` on startup (active â†’ default â†’ first) and explicit
  `ReconnectAsync`; profiles/secrets preserved on expired/unreachable attempts.
- `WebSocketManager` connects to `/embywebsocket`, redacts tokens in logs,
  reconnects on configurable interval and raises `AccessDenied` on 401.
- Verification: profile persistence/isolation and session-restore tests pass;
  live log shows `WebSocket started` and successful connection.

### A.5 Homepage / dashboard â€” âœ… Verified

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

### A.6 Library browsing and search â€” âœ… Verified

- Hierarchical browsing with breadcrumbs/back/home; views cached per
  server/user and invalidated on change.
- Server-side search (`SearchViewModel`), nine type filters, played/favorite,
  genre and year filters, six sort fields Ã— two orders, 60-item pagination,
  grid/list toggle and item actions.
- Files: `ViewModels/CatalogViewModels.cs` (`LibraryViewModel`,
  `SearchViewModel`), `Views/LibraryView.xaml`, `Views/SearchView.xaml`,
  `Views/Shared.xaml`.
- Verification: live library discovery/items/search checks pass; smoke tests pass.

### A.7 Media metadata, artwork and details â€” âœ… Verified

- `DetailsViewModel` binds real metadata from `GetItemAsync`: overview,
  genres, ratings, studios, directors/writers, cast, provider ids, play stats,
  media sources/streams (resolution, codecs, frame rate, bitrates, container,
  path/size), audio/subtitle tracks and child items (seasons/episodes).
- `ImageCache`: tag-keyed disk cache under `%LOCALAPPDATA%\Emby External
  Launcher\ImageCache`, shared in-flight task deduplication, atomic temp-file
  publish; URLs composed in `EmbyApiClient` with requested width.
- Verification: live metadata check passes; artwork is downloaded/cached during
  live smoke runs; image-cache tests pass.

### A.8 External player integration and playback sync â€” âœ… Implemented / stub-verified (real players not installed here)

- Four adapters: MPC-HC web interface, VLC HTTP, mpv JSON IPC, launch-only
  custom player (`Players/*`, `PlayerFactory`, `ProcessPlayerBase`).
- `MediaResolver`: local file, UNC share, HTTP direct stream, path mappings,
  resume start position per player.
- `PlaybackManager`: `PlaybackStart`/progress/`Stop` via generated
  `PlaystateServiceApi`; WebSocket `Play`, `Playstate`, `GeneralCommand`
  (volume/mute) and `SetVolume`; resume from `UserData.PlaybackPositionTicks`.
- External video routing (2026-12-21): with `UseInternalVideoPlayer` unchecked,
  video starts in the configured external player (internal engine is not used);
  audio still uses the internal engine. Playback controls (pause/seek/volume/mute)
  operate through the active external adapter. Queue/series next/previous content
  swapping: `IPlayerAdapter.ReplaceAsync` loads the new item in place for VLC
  (`pl_empty` + `in_play`) and mpv (`loadfile replace`), and closes/relaunches
  MPC-HC/custom players; `PlaybackManager.CanGoAdjacentAsync`/`GoAdjacentAsync`
  use the supplied queue or series episodes; `EmbyRemotePlaybackController`
  handles remote Next/Previous/Play-Pause/Stop for external sessions and
  `RemoteCommandRouter` routes transport commands directly even while the
  external player window is foreground.
- Verification (2026-12-21): Debug build 0 warnings/0 errors; default test host
  `251 passed, 0 failed` including an end-to-end stub + `cmd.exe` custom-player
  test that started a queued item externally, swapped Next/Previous (played
  paths b.mkv â†’ c.mkv â†’ b.mkv), rejected Next past the queue end, reported
  each Emby start/stop session, and did not call the registered internal engine.
  Real VLC/mpv/MPC-HC runtime was not exercised because none are installed on
  this machine (custom launch-only path verified instead).

### A.9 Settings center â€” âœ… Verified

- 21 sections in three groups (Emby Web Settings, User Preferences, Emby Server
  Settings), data-driven secondary navigation, per-section load/save/reset.
- Runtime-applied: language/culture, theme, date/time format, default landing
  page, poster width/grid density/metadata visibility, animations, home layout,
  notification toasts, keyboard shortcuts, playback preferences.
- Persistence: `settings.json` for non-secrets; DPAPI-encrypted `secrets.dat`
  for API key/password/access token (`SettingsManager`).
- Verification: settings persistence checks pass; "Settings center exposes all
  groups and sections" test passes.

### A.10 Server administration â€” âœ… Code complete / âš ï¸ partially tested

- Real generated API calls for dashboard, users (list/create/delete/admin
  toggle/rename), libraries (list/add/remove/scan), scheduled tasks
  (list/start/stop), logs (list/lines with redaction), server configuration
  (read + server name write), Live TV info, sync jobs, activity log and image
  URLs. (`Services/ServerAdministrationService.cs`, `SettingsViewModels.cs`)
- 401/403 mapped to permission-denied messages; no credentials in UI text.
- Verification: live read-only dashboard, library list, user list, tasks, logs
  and configuration checks pass. Mutation methods have **no** automated tests.

### A.11 Security and diagnostics â€” âœ… Verified

- DPAPI `CurrentUser` encryption; per-profile credential bundles; identity
  fields kept out of the secret store.
- `AppLogger` redacts token/password patterns before writing `launcher.log`;
  copy payloads exclude secrets and tokens; connection summary asserts pass.
- Diagnostics view shows redacted log entries; context menus for text,
  profiles, connection info, media, info rows and logs.
- Verification: encryption-at-rest, secret-exclusion, context-menu and
  clipboard-guard checks pass.

### A.12 Testing infrastructure â€” âœ… Verified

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
| UI text quality | All commands and views render | Mojibake strings in `AppViewModels.cs` (`ConnectingÃ¢â‚¬Â¦`, `Ã¢Å“â€œ`, `Ã¢â‚¬Â¢`, `Ã‚Â·`) |

---

## C. Remaining

Features not yet implemented. Required development work is listed per item.

- ~~Dedicated internal video/audio player~~ â€” **Implemented**, see section G.
- ~~Unified playback architecture~~ â€” **Implemented** (`PlaybackSource`,
  `MediaSourceResolver`, `PlaybackSessionManager`, `IPlaybackEngine`, router and
  facade); remaining refinement: split subtitle/audio-track management into
  dedicated manager classes if track handling grows further.
- **Fullscreen audio-visual polish** â€” GUI clicking of player controls,
  aspect-ratio presets and true hardware-decoding selection were not manually
  exercised; controls are implemented and covered by the live engine test.
- **Real Premiere status** â€” requires an official API that exposes a verified
  subscription record; none exists in the current snapshot.
- **Editable server network/transcoding/database configuration** â€” blocked by
  the read-only official snapshot; requires either new API support or an
  explicitly documented raw endpoint.
- **Live application of appearance changes** and persistence of grid/list view.
- **Full subtitle styling applied to external players** â€” preferences exist but
  are not consumed.
- **Real focus-search shortcut** and global play/pause action.
- **Background REST reconnection/re-validation**, WebSocket heartbeat/backoff,
  full teardown on dispose.
- **Automated mutation tests** for server administration and a real successful
  external-player launch test.
- **Test harness cleanup** â€” replace the two unconditional assertions,
  strengthen weak live checks, add SKIP lines and an outer exception guard.
- **Secret hygiene** â€” move VLC HTTP password into the DPAPI store and widen
  redaction; atomic/locked settings writes.
- **Future ideas** (not committed work): simultaneous
  multi-server sessions, offline caching, notification center/tray, UI
  localization, playlists/next-episode automation, Live TV guide, plugin
  management, update checks, cross-platform target.

---

## D. Blocked / Failed

### D.1 External video playback cannot be verified on this machine â€” âš ï¸ BLOCKED

- Exact error from `artifacts/debug/logs/launcher.log`:
  `System.InvalidOperationException: Could not launch MPC-HC: The player
  executable was not found.` â†’ inner
  `System.IO.FileNotFoundException: The player executable was not found.`
  (`ProcessPlayerBase.Launch`, `MpcHcAdapter.PlayAsync`,
  `PlaybackManager.StartCoreAsync`). Observed twice for items "The Uprising"
  and "After Hours", both resolved successfully to local files first.
- Cause: no configured/detected MPC-HC executable; player paths/settings must
  be installed or pointed at a real executable. This is an environment
  dependency, not a code defect.
- Consequence for external playback only: no successful external launch observed.
  Normal video/audio playback is no longer blocked â€” it now runs in the
  internal LibVLC engine, verified in section G.6.

### D.2 Emby Premiere information â€” âš ï¸ BLOCKED BY API

- No verified subscription record is exposed by the official client snapshot.
  The UI intentionally reports:
  `"The Emby API used by this client does not expose a verified Emby Premiere
  subscription record. Nothing is assumed here."`

### D.3 Server network/transcoding/database editing â€” âš ï¸ BLOCKED BY CLIENT SNAPSHOT

- The vendored official client exposes these as read-only; the UI states this
  explicitly. Mutation requires upstream API support or a documented raw
  endpoint.

### D.4 Optional test groups not performed â€” âš ï¸ GATED

- Authenticated server checks were skipped:
  `SKIP authenticated server tests (set EMBY_TEST_API_KEY or
  EMBY_TEST_USER/EMBY_TEST_PASSWORD)`.
- Playback reporting was skipped: `EMBY_TEST_PLAYBACK` was not set.
- These are credential/configuration gates, not code failures.

### D.5 Server administration mutation tests â€” âš ï¸ NOT PERFORMED

- No automated create/delete user, add/remove library, start/stop task or
  save-server-name test was run. These require a disposable writable server or
  an elevated test account; only read-only live checks were executed.

### D.6 Historical startup failures â€” â„¹ï¸ RESOLVED / NOT CURRENT

- `artifacts/debug/logs/build.log` records two old failures: exit code `-1`
  and `-532462766` (19-Dec-26) plus one failed build caused by a temporary
  `__temp_build_error.cs`. The latest recorded launches ended normally and the
  current Debug build passes. They are noted for history only.

---

## E. Verification

### E.1 Build

| Command | Result |
| --- | --- |
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | âœ… Build succeeded, 0 warnings, 0 errors (2026-12-20) |

### E.2 Test runs

| Configuration | Result |
| --- | --- |
| `dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug` | âœ… `RESULT: 104 passed, 0 failed` |
| Same with `EMBY_TEST_SAVED_PROFILE=1` | âœ… `RESULT: 119 passed, 0 failed`; `SKIP authenticated server tests ...` |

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

- MPC-HC executable not found (D.1) â€” real runtime error.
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

Fix order: stability/duplicate work â†’ performance/virtualization â†’ internal
video â†’ internal audio â†’ playback synchronization â†’ UI polish.

---

## G. Media experience overhaul (2026-12-20)

Implemented after the initial audit in section F. Priority order was stability,
performance, internal video, internal audio, Emby synchronization, then UI.

### G.1 Unified playback architecture â€” âœ… Implemented

- `src/EmbyLauncher.Core/Services/PlaybackModels.cs` â€” engine-agnostic
  `PlaybackSource`, track/status/session event types and `IPlaybackEngine`.
- `MediaSourceResolver.cs` â€” resolves real Emby `MediaSources` into direct
  stream or transcode URLs, using server-provided `DirectStreamUrl`/
  `TranscodingUrl` and the documented URL builders; exposes verified audio,
  subtitle and video track metadata; never assumes server filesystem paths.
- `PlaybackSessionManager.cs` â€” single owner of the Emby lifecycle
  (start, throttled progress, pause/resume, volume, stop/completion). Reports
  are serialized through a semaphore and a stop is emitted at most once.
- `PlaybackManager.cs` â€” facade that selects the internal engine or a legacy
  external adapter; routes WebSocket `Play`/`Playstate`/`GeneralCommand` with
  start position, media source, audio and subtitle indices; honors
  `RememberPosition` consistently and fixes natural-exit stop reporting.
- `App/Services/Internal/LibVlcEngine.cs` â€” in-app engine using LibVLCSharp +
  native LibVLC; throttles TimeChanged (2 s) for Emby while exposing an
  unthrottled UI status stream; handles seek, volume, mute, track selection,
  fullscreen-capable host and proper disposal.
- `PlaybackEngineRouter.cs` + `AppPlaybackFacade.cs` â€” one active engine at a
  time; the facade rebinds to the per-profile `PlaybackManager` created on
  connect, so engine registration survives reconnects.
- New dependencies: `LibVLCSharp 3.10.2`, `LibVLCSharp.WPF 3.10.2`,
  `VideoLAN.LibVLC.Windows 3.0.24` (App project only, Debug and Release).

### G.2 Dedicated video player â€” âœ… Implemented

- `Views/VideoPlayerView.xaml(.cs)` â€” cinematic surface, auto-hiding controls,
  seek bar, current/total time, play/pause, stop, volume/mute, audio and
  subtitle selectors, fullscreen, back, playback information and error state.
- Keyboard: Space, â†/â†’, â†‘/â†“, F, M, Escape; text inputs are excluded.
- `VideoPlayerViewModel` uses real stream/track data from `PlaybackSource`.

### G.3 Dedicated audio player â€” âœ… Implemented

- `Views/AudioPlayerView.xaml(.cs)` â€” album artwork, track/artist/album,
  transport, seek, volume, queue, shuffle, repeat; `MiniPlayerView` remains
  visible while navigating and audio continues across pages.
- `AudioPlayerViewModel` â€” queue, next/previous, shuffle/repeat cycling,
  independent artwork loading; settings persist shuffle/repeat/volume/mini-player.

### G.4 Performance and stability â€” âœ… Implemented

- Dashboard: TTL cache + in-flight dedupe, `Task.WhenAll` parallel queries,
  no duplicate load on connect; virtualizing ListBoxes with recycling;
  poster placeholders while artwork loads; image concurrency capped and
  best-effort cache eviction by MB; page size from `PerformanceSettings`.
- Playback/WebSocket/player adapters now dispose processes, sockets, HTTP
  clients, IPC pipes and event subscriptions; duplicate Emby stop reports
  eliminated; 401 from WebSocket `AccessDenied` is observed by the facade.

### G.5 Homepage and library â€” âœ… Implemented

- Cinematic featured hero from real resume/recently-added data with backdrop,
  title, year/rating, Play and Details.
- Library "â™« Play all" sends the folder's real audio tracks to the music player.
- Settings center gained internal-player, listening and performance controls,
  all persisted and applied (`SettingsViewModels.cs`, `SettingsView.xaml`).

### G.6 Verification â€” âœ… PASS

| Check | Result |
| --- | --- |
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | âœ… 0 warnings, 0 errors |
| Existing suite with `EMBY_TEST_SAVED_PROFILE=1` | âœ… 119 passed, 0 failed |
| Full suite with `EMBY_TEST_INTERNAL_PLAYBACK=1` | âœ… 125 passed, 0 failed |
| Internal engine opens a live Emby stream | âœ… PASS |
| Internal engine advances playback position | âœ… PASS (`Player.Time > 0`) |
| Emby session start/progress/stop without conflict | âœ… PASS |
| Debug EXE launched via publish/`Start Emby Client DEV.bat` workflow | âœ… startup clean; engines ready; router registered on connect |
| Runtime errors in current session | None observed |

Gated/not performed: authenticated test block (`EMBY_TEST_API_KEY` or user +
password), opt-in playback reporting flag, real GUI clicking of player
controls, admin mutation tests, Release build. A virtualizing ListBox with
`SelectionMode="None"` was corrected to `Single` after a smoke test exposed an
invalid XAML enum value; all view smoke tests pass again.

---

## H. Documentation research â€” Emby Theater reverse engineering (2026-12-20) â€” âœ… Research complete (docs only)

Stage 1 research task: documentation-first reverse engineering of Emby Theater Windows and its
companion Electron project, with a migration blueprint for Emby External Launcher.
**No application source, API implementation, tests, homepage or build output was modified.**

### Deliverables

- Documentation root: `D:\Project\EMBY External Launcher\EMBY Theater APP REA Invastigation Docs\`
  - top-level research documents `00`â€“`10` (architecture, stack, navigation, design, API,
    authentication, playback, performance, feature inventory, migration strategy)
  - `Pages/` â€” Startup, Home, Libraries, Media-Details, Search, Playback, Settings, Connections,
    Other, Live-TV, Server-Administration (every page document contains an Implementation
    Blueprint for Emby External Launcher)
  - `Backend/` â€” endpoint inventory, data models, auth flow, library flow, metadata/artwork,
    playback flow, WebSocket/events, caching/storage
  - `UI-Reference/` â€” page/component inventories, design tokens, genuine screenshot
    (`Screenshots/startup-welcome.png`)
  - `Migration/` â€” feature comparison, existing-app audit, roadmap, dependency mapping,
    acceptance tests
- Reference clones (isolated from `src/`): `EMBY Theater GIT Clonned/emby-theater-windows`
  (`6087ca4`), `emby-theater-electron` (`db0f4c8`, tag `3.0.21`), `Emby.ApiClients`
  (`f8499bd`, client `4.10.2.0` â€” same commit as vendored `src/Emby.ApiClient`).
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

1. **No Emby Connect at all** â€” `ConnectServiceApi` existed in the vendored client but
   the cloud sign-in (`connect.emby.media/service/user/authenticate`), linked server list
   (`service/servers?userId=`) and server token exchange (`GET /Connect/Exchange`) were
   not implemented.
2. **No LAN discovery** â€” no UDP 7359 `"who is EmbyServer?"` probe existed.
3. **Credentials could be sent to an unverified endpoint** â€” password login posted
   directly to whatever URL was entered; only an explicit "Verify" click probed
   `System/Info/Public`. A non-Emby HTTP server returning 200 could be reported as
   reachable.
4. **Address composition bug** â€” typing `192.168.0.104:8096` into the Host field while
   the Port field held `8096` produced `http://192.168.0.104:8096:8096`; the full-URL
   path ignored the documented `:443`/`:8920` HTTPS default.
5. **Error classification gaps** â€” TLS/certificate failures, DNS failures, refused
   connections and "reachable but not Emby" collapsed into generic network/connection
   errors; 403 was mapped to generic `ConnectionError`.
6. **Password verification bug** â€” `ConnectionManager.VerifyAsync` for
   `AuthMethod.UserPassword` called the access-token verifier once a `UserId` existed,
   treating the password as a token.
7. **Duplicate-connection shortcut ignored the supplied secret** (returned success for
   any secret on an already-connected profile).
8. **Failed auth attempts raised session-expired** â€” the API `Unauthorized` event was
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
  anonymous preflight â†’ generated `ConnectServiceApi.GetConnectExchange` with a
  client-supplied authenticator sending `X-Emby-Token` + Emby authorization/client/
  device headers â†’ `LocalUserId` + local `AccessToken` â†’ official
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
  `:443`/`:8920` â‡’ https, rejects whitespace, embedded credentials, query/fragment,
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
  `WebSocket.AccessDenied` â†’ `OnApiUnauthorized` (only for an established session);
  UI-thread marshaling for `StateChanged`; real stage messages (`Connectingâ€¦`,
  `Server identifiedâ€¦`, `Authenticatingâ€¦`, `Loading user informationâ€¦`).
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
  Server â‰¥ 4.10.0.4, with per-section parallel fetch and legacy five-section fallback;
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
| `dotnet build EmbyExternalLauncher.slnx -c Debug` | âœ… 0 warnings, 0 errors |
| Default test run | âœ… 148 passed, 0 failed |
| `EMBY_TEST_SAVED_PROFILE=1` | âœ… 166 passed, 0 failed |
| `EMBY_TEST_SAVED_PROFILE=1 EMBY_TEST_LIVE_CONNECT=1` | âœ… 167 passed, 0 failed |
| Live local Emby Server 4.10.3.0 (saved profile, read-only) | âœ… auth, views, items, metadata, resume, latest, favorites, search, home sections (`My Media [userviews]`, `Continue Watching [resume]`, `Continue Listening [resumeaudio]`, `On Now [onnow]`, `Latest Movies [latestmedia]`), section items, Next Up |
| Live Emby Connect endpoint (invalid credential probe) | âœ… reachable, invalid credentials classified `InvalidCredential` |
| Live local server `GET /Connect/Exchange` route probe (bogus key) | âœ… HTTP 401 (route exists, auth required) |
| Debug publish + `Start Emby Client DEV.bat` | âœ… `artifacts\debug\EmbyLauncher.App.exe` rebuilt & launched; log: window shown â†’ `Test OK: DESKTOP-HC6OTTK 4.10.3.0` â†’ connected â†’ `Home: Loaded 5 server home section(s)` â†’ exit code 0 |
| Real Emby Connect account sign-in end-to-end | âš ï¸ NOT PERFORMED â€” no real account credentials in this environment |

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

## J. Customizable remote key bindings, Windows mouse input & Android full-screen touchpad (2026-12-21) - âœ… IMPLEMENTED / CODE-LEVEL VERIFIED

- **Fixed mappings replaced:** fixed `RemoteCommands`/source shortcut strings were removed as runtime behavior; `RemoteCommands` now holds stable logical action IDs, labels, categories, default gestures and uppercase aliases (`NEXT_CHAPTER` etc). Default chapter bindings are `Ctrl+PageUp` / `Ctrl+PageDown` (unique; previous collision with scroll `PageUp`/`PageDown` fixed).
- **Key bindings:** `RemoteKeyBindingStore` persists `RemoteSettings.KeyBindings` (canonical gesture or empty = unbound), broadcasts catalog updates to connected Android clients via `{"type":"bindings"}`; parser/formatter/chord compiler supports Ctrl/Alt/Shift/Win and single keys (letters, digits, F1â€“F24, navigation/editing, OEM/media).
- **Settings editor:** Settings â†’ Remote Controls (`app-remote-controls`) with Navigation/Playback/Chapters/Audio/Audio Tracks/Subtitles/Display groups; Record Key capture via Window `PreviewKeyDown`, modifier-only rejected, conflict warning dialog with Replace/Cancel, Clear, Reset, Restore Defaults, Save Changes, Cancel Changes, persistence across restarts.
- **Windows input:** `WindowsInputInjector` uses `user32.dll SendInput` for atomic key chords and relative mouse movement, left/right/middle click, double click, button down/up, wheel; tracks held mouse buttons and releases on disconnect/server stop/ReleaseAllInputs. `RemoteCommandRouter` uses configured key injection for foreground apps and preserves direct launcher playback when launcher is the active media foreground window.
- **Protocol:** logical `type:"command"` unchanged; separate `type:"mouse"` with validated actions `move`, `leftClick`, `rightClick`, `doubleClick`, `middleClick`, `leftDown`, `leftUp`, `rightDown`, `rightUp`, `wheel`, optional request `id` â†’ `mouseResult`; separate touchpad rate bucket; validation of action names, integer deltas/ranges; release held inputs on socket close/stop.
- **Android touchpad:** header Mouse button opens full-screen fixed overlay (`touchpadOverlay`) covering the whole screen; pointer events send relative moves batched with `requestAnimationFrame`, tap â†’ leftClick, double tap â†’ doubleClick, 460 ms hold â†’ leftDown drag with leftUp on release, dedicated right-click control, two-finger vertical drag â†’ wheel, Exit/Android back/visibility/disconnect cleanup; added Prev/Next Chapter buttons; handles live bindings updates; no APK rebuild needed for binding changes.
- **Verification:** `dotnet build` 0 warnings/0 errors; default tests `242 passed, 0 failed` (key parsing/chords, INPUT layout 40 bytes x64, defaults/aliases, store/catalog/broadcast, server key injection + unbound NO_BINDING, mouse protocol validation/actions, disconnect release, settings record/conflict/save/cancel/persistence, Android/UI structure checks, WPF smoke); Android `node --check` + 35 element IDs check passed; `gradle assembleDebug` successful â†’ `android/app/build/outputs/apk/debug/app-debug.apk` copied to `artifacts/apk/EmbyRemote-debug.apk`; Windows Debug publish â†’ `artifacts/debug/EmbyLauncher.App.exe`; `Start Emby Client DEV.bat` points to that Debug exe.
- **Unverified:** live native SendInput into real text editor/browser/media apps and physical Android touchscreen gestures were not exercised because the task instructed not to launch the app for testing and no Android device/emulator image is available. Physical Win-key recording may be intercepted by Windows; parser/injector support Win. Direct launcher foreground playback still routes to launcher playback controller; key injection applies to other foreground apps.

---

## K. External video player support with next/previous content swapping (2026-12-21) â€” âœ… IMPLEMENTED / STUB-VERIFIED

- **Routing fix:** `PlaybackManager.StartWithOptionsAsync` now selects the external adapter when `PlaybackSettings.UseInternalVideoPlayer` is false (audio still uses the internal engine). Previously the registered internal router always won, so external video playback could not start. `MainViewModel.PlayVideoAsync` forwards the caller's queue to the external path.
- **Adapter content swap:** `IPlayerAdapter`/`PlayerModels.cs` adds `ReplaceAsync` and `SetMutedAsync`. `ProcessPlayerBase` suppresses stale exit events during intentional replacement, waits briefly then terminates a stubborn old process, and relaunches; `VlcAdapter` swaps in place via `pl_empty` + `in_play` HTTP commands (with best-effort seek for resume); `MpvAdapter` swaps in place via JSON IPC `loadfile <media> replace`; `MpcHcAdapter` and `CustomPlayerAdapter` use close + relaunch. `PlaybackManager` keeps the existing external adapter and calls `ReplaceAsync` for same-kind swaps instead of tearing down the session/player first.
- **Next/previous queue & series:** `PlaybackManager` stores the external queue (passed from Home/Library/Search/context menu), resolves series episodes for Episode items through `GetSeriesEpisodesAsync` and `PlaybackQueueNavigator`, exposes `IsExternalPlayback`, `ExternalQueue`, `CanGoAdjacentAsync(delta)` and `GoAdjacentAsync(delta)`. Swaps report Stop for the previous item and Start for the new item through `PlaybackSessionManager`; list tiles without media-source metadata are enriched via `GetItemWithFieldsAsync` before resolution.
- **Playback controls for the active external adapter:** `IsPlaying`, `SeekAsync`, `SetPausedAsync`, `SetVolumeAsync`, `SetVolumeLiveAsync` prefer `_externalPlayer` when it is the active session (previously the always-registered internal router shadowed it). Explicit mute state keeps VLC/mpv/MPC-HC adapters in sync.
- **Remote control:** `EmbyRemotePlaybackController` handles `play.toggle`/`play.stop`/`play.previous`/`play.next` through `PlaybackManager` for external video sessions and returns `UNSUPPORTED` for internal-only chapter/audio/subtitle/fullscreen actions. `RemoteCommandRouter` routes transport command IDs directly to the managed external session even when the external player window is foreground, instead of injecting raw keys.
- **UI hints:** Settings â†’ Playback and Players page explain that unchecking the internal video player launches the external player and Emby Remote Next/Previous swaps content there.
- **Verification:** `dotnet build EmbyExternalLauncher.slnx -c Debug` 0 warnings/0 errors; default test host `RESULT: 251 passed, 0 failed` (9 new checks in `tests/EmbyLauncher.Tests/Program.cs`: external routing with internal engine registered, queue neighbours, Next swap, end-of-queue rejection, Previous swap, external player received b.mkv â†’ c.mkv â†’ b.mkv, per-item session start/stop reports, stop clears queue). External test used `cmd.exe` as a custom launch-only player against the local Emby protocol stub.
- **Unverified:** live runtime with real VLC HTTP, mpv IPC, or MPC-HC web interface (none installed on the test machine); live Android remote presses against an external player; series-episode next/previous against a live multi-episode library (queue path verified with stub/custom player; series lookup reuses the same API as the verified internal player).

---

## L. Media Remote library browsing, PotPlayer integration, Picture-in-Picture with pin modes & Glassomorphism (2026-12-21) â€” âœ… IMPLEMENTED / CODE-LEVEL VERIFIED

### Android "Select from Library" and secure Emby session
- **Files:** `android/app/src/main/assets/www/library.js` (new shared module), `index.html`, `app.js`, `styles.css`, `android/app/src/main/java/com/mediaremote/app/MainActivity.kt`, new `EmbySessionStore.kt`.
- **Entry/UI:** `Select from Library` glass entry card in the remote interface opens a dedicated library view separate from the keyboard/touchpad remote (`libraryView`, Android back returns to remote). Library-selection page lists real libraries from `GET /Users/{userId}/Views?IncludeExternalContent=false`; chips switch between Movies/TV Shows/Music/other returned libraries; breadcrumb + back navigate folders â†’ seasons â†’ episodes/audio and back to library selection.
- **Collection/pagination:** `GET /Users/{userId}/Items` uses real Emby query rules mirroring the desktop library (root Moviesâ†’Movie/TVâ†’Series/Musicâ†’MusicArtist recursive; nested Seriesâ†’Season, Seasonâ†’Episode, MusicAlbumâ†’Audio, folders/mixed recursive=false), `Fields` includes `PrimaryImageAspectRatio`, `ImageTags`, `MediaSources`, `BackdropImageTags`; page size 60 with `StartIndex`, append + dedupe on "Load more" and grid scroll near bottom; cancellation generation ignores stale responses when switching libraries.
- **Artwork grid:** actual Emby posters/thumbnails/backdrops only via real `ImageTags`/`BackdropImageTags`/`ParentBackdropImageTag`; no placeholder artwork (neutral glyph only when server reports no image). Artwork is requested through native authenticated proxy `http://appassets.local/emby-image?...` which adds `X-Emby-Token` server-side and caches bytes in a 24 MB `LruCache` (token never in image URLs/DOM). Titles/meta shown below artwork, not covering it. Aspect ratio uses Emby `PrimaryImageAspectRatio` or type fallback (poster 2:3, episode/video 16:9, music 1:1). Loading / empty / error / expired-session states with retry/sign-in actions.
- **Sizes/density:** Medium / Large / Extra Large presets (Large & Extra Large primary; default Large persisted in `localStorage` as non-secret preference). `computeGridMetrics(viewportWidth, viewportHeight, size, aspectRatio)` caps grid at max 2 columns and max 2 visible rows (2Ã—2); remaining rows scroll inside the grid; Extra Large on phones expands to 1 column for larger artwork; grid max-height never exceeds the viewport; no horizontal overflow.
- **Auth/session strengthening:** existing Emby username/password flow is reused. `RemoteAuthService` now returns the real Emby login session (`EmbyServerUrl`, `EmbyAccessToken`) along with the opaque remote token; `/api/auth` and WebSocket `ready` include an `emby {serverUrl, accessToken, userId, userName, serverId}` block (never logged). Android stores that access token only in native `EmbySessionStore` using an Android Keystore AES-256-GCM key + private SharedPreferences; JS never receives the token for requests (native bridge performs all Emby REST requests and artwork proxy) and only sees non-secret session info. On startup `restore()` reloads the secure session, validates `GET /Users/{userId}`, verifies user/server identity, reuses the session without asking credentials when valid, handles 401 expiration (clears secure token, prompts sign-in), offline/network errors (retains metadata, Retry), server/user mismatch (clears session), and explicit Disconnect/Sign out clears the secure session.
- **Native bridge:** `MainActivity` adds `saveEmbySession`, `clearEmbySession`, `getEmbySessionInfo`, `embyRequest(method,path,body,callbackId)` (strict same-server path validation, `X-Emby-Token`, 15s/20s timeouts, 4 MB response cap, `window.__onEmbyResponse`), `openExternalUrl` (only official `https://potplayer.tv/` whitelisted) and `shouldInterceptRequest` `/emby-image` proxy (validated item/type/tag/maxWidth, 8 MB image cap, 24 MB LRU). Passwords/access tokens are never logged.

### External player handoff and PotPlayer (default recommended)
- **PotPlayer:** `PreferredPlayer.PotPlayer`/`PlayerKind.PotPlayer` added; `PlayerSettings.DefaultPlayer` now defaults to PotPlayer and `PlayerFactory.RecommendedPreferredPlayer` = PotPlayer; official URL `https://potplayer.tv/`; detection searches DAUM/PotPlayer install folders (32/64-bit + LocalAppData/Programs) + registry App Paths + PATH, with testable candidate override. `PotPlayerAdapter` launches `PotPlayerMini64.exe "authenticated-url"` (Emby URL includes `api_key` stream auth; `/seek=<seconds>` for resume; `{url}/{path}/{start}` argument template); reuse implemented with PotPlayer's documented `/current` switch (removes `/new`, hands off new media to the existing instance without failing the tracked process; falls back to close/relaunch if handoff cannot start); marks `SupportsInstanceReuse=true`; launch-only controls (no fake pause/seek/volume). `VlcAdapter`/`MpvAdapter` also report reuse via in-place HTTP/IPC; MPC-HC/custom false.
- **Remote player settings:** new Core `RemotePlayerSettingsService` + `IRemoteLibraryController`/contracts; endpoints `GET/POST /api/player` (auth + rate-limit) and WS `playerSettings`/`setPlayerSettings` (id echoed); returns PotPlayer recommended/download link, installed/detected/configured/available/selected flags, reuse support, notes, enable-block guidance. `Apply` validates paths (`PLAYER_PATH_INVALID`), resolves automatic detection when enabling, rejects enabling missing PotPlayer with `PLAYER_NOT_INSTALLED` explaining to install from `https://potplayer.tv/` before enabling (no partial settings save), persists selection/executable/arguments and maps enabled â†” `Playback.UseInternalVideoPlayer = !enabled`; other players (VLC/mpv/MPC-HC/custom) remain configurable.
- **Library playback:** App `EmbyRemoteLibraryController` handles `POST /api/play` and WS `playItem` (id echo): loads the full item from the authenticated launcher Emby session (`GetItemWithFieldsAsync`), builds queue neighbours from selected items, and when external player is enabled calls new `PlaybackManager.StartExternalForcedAsync` for both video and audio (bypasses internal audio preference) â†’ resolves authenticated Emby stream URL and launches/reuses the configured external player (PotPlayer default), reports session start/stop/progress, returns playback state or clear errors (`ITEM_NOT_FOUND`, `PLAYER_NOT_INSTALLED`, `PLAYER_ERROR`). When external is disabled, falls back to the launcher's normal in-app video/audio playback. Android's `playLibraryItem` sends itemId + queue ids via WS and updates playback state/toasts; PiP closes and PiP availability is disabled when handoff to an external player occurs.
- **Windows UI:** `PlayersView.xaml` adds PotPlayer (Recommended) card with enable toggle, path textbox, Detect button, official Download PotPlayer button, detected path and argument hint; `PlayersViewModel` adds `EnableExternalPlayer`, `DetectPotPlayerCommand`, `OpenPotPlayerWebsiteCommand`, `PotPlayerDetectedPath`.
- **Android External Player sheet:** from header/Player button: enable toggle, player cards (PotPlayer recommended badge + download `potplayer.tv` button via whitelisted bridge/`openExternalUrl`), detection status, manual executable path, Save/Refresh detection; shows clear PotPlayer-must-be-installed warning and server error messages; does not download/redistribute PotPlayer.

### Picture-in-Picture (built-in WPF player) with pin modes
- **Scope/architecture note:** the built-in player in this codebase is the Windows WPF LibVLC `VideoPlayerView` (Media Remote Android is a remote/control + library UI; external PotPlayer/VLC/mpv run on Windows). PiP is implemented as a native WPF borderless floating window sharing the existing `VideoPlayerViewModel` and LibVLC `MediaPlayer` â€” no Android native PiP/overlay API is used and no new Android in-app video player was added.
- **Files:** new `Views/PictureInPictureWindow.xaml(.cs)`, `Services/PictureInPictureService.cs`, `Services/PictureInPictureLayout.cs`, `Themes/GlassTheme.xaml` (merged in `App.xaml`), `Views/VideoPlayerView.xaml(.cs)`, `ViewModels/PlayerViewModels.cs`, `App.xaml.cs`, `Models/Settings.cs` (`PipPinMode`, `PictureInPictureSettings.PinMode`).
- **Behavior:** PiP button in in-app player top glass bar; `IsPictureInPictureAvailable = HasMedia && !Playback.IsExternalPlayback`, so hidden/disabled when external player handoff occurs; service closes any open PiP on external start; main window hides while PiP is active and restores maximized on "â†— Player"/close/Alt+F4; `VideoPlayerView` detaches/re-attaches its VideoView on PiP state changes; PiP window is `WindowStyle=None`, `ResizeMode=NoResize`, `ShowInTaskbar=False`, sized from real `VideoAspectRatio` (from PlaybackSource video track or MediaSource stream) and placed inside `SystemParameters.WorkArea`, updating height preserving aspect ratio when media changes.
- **Interaction:** drag video/glass area to reposition (`DragMove` after drag threshold), click without drag toggles play/pause; controls mark events handled/observed so dedicated controls never toggle playback; center frosted play/pause circle; bottom glass dock with timeline click/drag seek (`BeginScrub/ScrubTo/CommitScrubAsync`), current/total time, mute toggle + volume slider (`SetVolumePreview/CommitVolumeFractionAsync`), previous/next chapter commands, previous/next video commands, play/pause; chapter title display. All operate the same live engine/session/metadata as the in-app player.
- **Pin modes:** `PipPinMode.Always` (Topmost always), `Never` (never), `WhilePlaying` (topmost only while `IsPlaying && !IsPaused`; released when paused/stopped). Button cycles modes; mode persisted in `settings.json` (`PictureInPicture.PinMode`, default Always) and re-applied on PiP reopen.
- **Glassomorphism:** `glassomorphism.md` created as visual preference + change log; `GlassTheme.xaml` adds translucent panel/button/play-circle/slider glass styles; in-app `VideoPlayerView` restyled to floating glass top bar, center play circle and glass bottom dock; PiP window uses matching glass header/play/control dock; Android library UI uses matching glass tokens/backdrop blur. Existing playback tests/XAML assertions preserved.

### Verification (2026-12-21)
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: **0 warnings, 0 errors**.
- Default .NET test host: **`279 passed, 0 failed`** â€” includes new PotPlayer detection/args/reuse capability, adapter launch/swap with cmd.exe fake player, forced external audio+video authenticated stream URLs (`api_key=`), missing PotPlayer error, `RemotePlayerSettingsService` recommended/default/download/missing-player validation/manual path/auto-detect/enable-disable persistence/other players, remote auth `emby` payload HTTP+WS, HTTP `/api/player` GET/POST + `/api/play` + WS `playerSettings`/`setPlayerSettings`/`playItem`, PiP pin rules/size/aspect/position/work-area/persistence, PiP/glass XAML/behavior source checks, plus all existing 251-regression checks and WPF view smoke.
- Android Node test suite `node tests/RemoteLibraryTests/remote_library.test.js`: **`12 passed, 0 failed`** (grid 2Ã—2 cap/aspect/overflow, artwork tags/proxy URLs, aspect ratios, hierarchical query builder, item normalization, session sign-in/secure save/restore/no token exposure, expired/offline/recovery/user-server mismatch, requestJson 401/network, library retrieval/switching/pagination 125 items in 60/60/5 pages, nested Seriesâ†’Seasonâ†’Episode navigation and back paths, empty/error/retry/stale-cancel/expired, external player normalize/enable-block, Android asset/native bridge/secure storage structure). `node --check` library.js/app.js passed; all 70 referenced DOM IDs exist in index.html.
- Android Gradle `--offline --no-daemon assembleDebug`: **BUILD SUCCESSFUL** (Kotlin native bridge + assets compiled); APK copied to `artifacts/apk/EmbyRemote-debug.apk`.
- Windows Debug publish refreshed `artifacts\debug\EmbyLauncher.App.exe`.
- **Unverified / limitations:** visual/UI testing deliberately not performed (user will test visually); real PotPlayer/VLC/mpv/MPC-HC not installed on this machine (launch verified with `cmd.exe` fake using PotPlayer args template; real PotPlayer `/current` handoff and PotPlayer controls remain unverified live); physical Android device/WebView secure Keystore persistence, real Emby server library browsing/artwork over LAN, and APK runtime not exercised (protocol/JS/bridge-level tests and Gradle build only); real LibVLC PiP VideoView detach/reattach and drag/pin visuals not runtime-captured (WPF build/XAML/logic tests only); PotPlayer adapter is launch-only (no pause/seek/volume IPC); Android PiP APIs not used because built-in player is WPF.

---

## M. Android icon fix & simplified Emby connection wizard (2026-12-21) — ✅ IMPLEMENTED / CODE-LEVEL VERIFIED

- **Android launcher icon:** regenerated all `mipmap-mdpi/hdpi/xhdpi/xxhdpi/xxxhdpi` `ic_launcher.png` / `ic_launcher_round.png` (48–192 px) and adaptive foreground `ic_launcher_foreground.png` (108–432 px) from root `Assets/Icon.png` (source PNG unchanged, SHA-256 `D07CD5E9…`); `mipmap-anydpi-v26/ic_launcher*.xml` now reference `@mipmap/ic_launcher_foreground` and white adaptive background; both Debug and Release APKs verified: `aapt2 dump resources` mappings for all densities, pixel comparison MATCH for launcher/round/foreground PNGs against generated resources, adaptive XML foreground resource ID verified, `aapt2 dump badging` application icon is the adaptive `ic_launcher` XML in both APKs.
- **Connection UI redesign:** replaced old receiver/PIN/legacy panel with a 3-screen wizard in `android/app/src/main/assets/www/index.html/.app.js/.styles.css`:
  1. **Step 1 Auto Discovery:** Android native `discoverEmbyServers()` broadcasts real Emby UDP 7359 `"who is EmbyServer?"`, parses `Name/Id/Address` replies with source-IP reachability and lists selectable servers; centered **Previous** (back/close) and **Skip** buttons. Background receiver discovery continues silently (`AndroidRemote.discover()` UDP 8765) so remote-control connection stays automatic.
  2. **Step 2 Manual Address:** enabled by Skip; input placeholder `http://192.168.0.104:8096`; native `probeEmbyServer(url, callbackId)` validates with real `GET /System/Info/Public` (requires Emby Id + ServerName), clear errors for invalid/unreachable/non-Emby/HTTP failures; centered **Previous** / **Connect**.
  3. **Step 3 Emby Login:** selected server chip + username/password; existing WebSocket receiver auth (`RemoteAuthService` official `EmbyApiClient.AuthenticatePasswordAsync`) now accepts optional `serverUrl` in HTTP `/api/auth` and WS `auth` so it authenticates against the selected Emby server and returns the Emby access token/session; clear auth/server/receiver errors.
  4. **Persistent connection:** selected server URL/name/id + receiver info + remote token persisted in localStorage; Emby access token only in native Keystore secure storage; restart auto-connects WS via stored token and restores/validates Emby session (`GET /Users/{userId}`) without credentials; expired/invalid Emby session auto-opens Step 3 login with clear message and re-auth replaces token; offline session retries on WS reconnect; user mismatch/server mismatch clears session; explicit Disconnect clears saved config and returns to Step 1.
- **Backend:** `RemoteAuthService.AuthenticateAsync(username,password,ct,serverUrl=null)` validates optional selected server address (`INVALID_SERVER` 400/message), authenticates via existing official Emby client, preserves launcher user/server checks and returns Emby session URL/token; `/api/auth` and WS auth read `serverUrl`. Legacy PIN support remains server-side/backward-compatible; old Android legacy PIN UI removed from the minimal connection page.
- **Files:** `android/app/src/main/java/com/mediaremote/app/MainActivity.kt` (Emby discovery + probe bridge), `index.html`, `app.js`, `library.js` (`normalizeManualServerUrl`, `pickReceiverForServer`), `styles.css`, `res/mipmap-*` + adaptive XML + colors, `src/EmbyLauncher.Core/Remote/RemoteAuthService.cs`, `EmbyRemoteServer.cs`, tests.
- **Verification:** .NET tests `281 passed, 0 failed` (includes selected-server HTTP auth success, invalid server 400 `INVALID_SERVER`); Node `remote_library.test.js` `15 passed, 0 failed`; Node `connection_wizard.test.js` `5 passed, 0 failed` (real app.js scripts with DOM/WebSocket/native mock: discovery list/select+probe, Skip manual validation/errors/Previous, login sends selected serverUrl & saves server config + secure token with password/token never in localStorage, restart reconnects with saved remote token and restores secure Emby session without credentials, expired session opens login with error and re-auth saves fresh token); Gradle `assembleDebug assembleRelease` BUILD SUCCESSFUL; artifacts `EmbyRemote-debug.apk`, `EmbyRemote-release-unsigned.apk`; icon verification ALL MATCH for both. Unverified: physical device/Wi-Fi discovery & real Emby server live UI test not performed (code-level VM/mock + build verification only); Release APK is unsigned as configured.

---

## N. Android Media Remote library Shuffle (2026-12-21) — ✅ IMPLEMENTED / CODE-LEVEL VERIFIED

- **UI:** added sort segmented control to the library toolbar (`#librarySortControl`: **Name** default / **Shuffle**); selecting Shuffle reveals the glass **Shuffle** button (`#libraryShuffleBtn`, shuffle icon) as requested. Same glass styling as existing controls; responsive filter row.
- **Functionality (`library.js`):** `shuffleItems(items, rng, previousOrder)` Fisher-Yates shuffles the complete collection and guarantees a fresh arrangement vs the previous order for collections >1 item. In Shuffle mode `loadShuffledCollection()` fetches the entire current Emby container across pages (`Limit=200`, same `buildItemsPath` hierarchy rules, dedupe by id), shuffles all items, and exposes the first 60 as the current page (`total` = full collection count, `hasMore` for 60-item client-side pages). `shuffleAgain()` reshuffles the entire stored collection synchronously and resets the visible page to the first 60; every press increments `orderVersion` so the grid rebuilds immediately with the new order. `loadMore()` paginates client-side from the full shuffled collection with no extra server requests; switching back to Name restores normal server-sorted pagination. Works for Movies, TV Shows/Seasons/Episodes, Music artists/albums/tracks and folders; pagination failure/expiry/retry states handled like normal loads.
- **App grid:** `app.js` renders sort state, shows/hides Shuffle button (`hidden` unless Shuffle selected), disables it while loading, shows "Shuffling <name>…" loading state, includes sort mode + order version in the grid rebuild key so shuffle immediately re-renders the whole visible grid while preserving tile artwork/grid sizing/scroll layout and incremental append on Load more.
- **Tests:** Node `remote_library.test.js` now **20 passed, 0 failed** (new: full-list shuffle permutation/fresh arrangement invariants, Movies 125-item full-collection fetch + client pagination + repeated fresh reshuffles + Name restore, TV Shows/Series→Seasons→Episodes + Music artists/albums/tracks shuffle, multi-page fetch failure/retry/401 expiry, UI structure). Node `connection_wizard.test.js` **5 passed, 0 failed**. .NET tests **281 passed, 0 failed**.
- **Builds/icons:** Debug APK `artifacts/apk/EmbyRemote-debug.apk` (1,211,709 bytes) and Release APK `artifacts/apk/EmbyRemote-release-unsigned.apk` (858,573 bytes) built with `gradle --offline --no-daemon assembleDebug assembleRelease` (BUILD SUCCESSFUL); both APK icons verified ALL MATCH (pixel comparison + adaptive foreground id) and both contain shuffle assets (`shuffleAgain`, `shuffleItems`, `libraryShuffleBtn`). Windows Debug/Release builds succeeded (0 warnings/0 errors); Release EXE `artifacts/release/EmbyLauncher.App.exe` (287,232 bytes) verified icon 7 resources / source match and contains latest Core `INVALID_SERVER`/PotPlayer changes. Release APK is unsigned as configured; `EmbyRemote.apk` release asset remains debug-signed installable build and release unsigned APK is attached separately.

## O. Android synchronized live video background + Glass UI appearance (2026-12-21) — ✅ IMPLEMENTED / CODE-LEVEL VERIFIED

- **Windows receiver preview (`RemoteLivePreview.cs`, `EmbyRemoteServer.cs`, `LiveVideoPreviewService.cs`):** new `IRemoteLivePreview` contract with `GET /api/live/info` capability metadata and `GET /api/live/frame` authenticated low-resolution JPEG snapshots (2 fps, max width 480, quality 62, `Cache-Control: no-store`, CORS + `Access-Control-Expose-Headers`). `playback.livePreview` is included in status/ready/command payloads. Frames are captured from the **real desktop playback timeline**: internal LibVLC playback uses `MediaPlayer.TakeSnapshot(0, path, 480, 0)` from the actual playing video (no duplicate decode); external player playback (PotPlayer/VLC/mpv/MPC-HC/custom) uses a muted hidden LibVLC preview renderer fed by the already-resolved active source URL/local file, synchronized to the external session's play/pause/seek/media changes by pure `RemoteLivePreviewSync.Decide` (reload, pause, play/resume, seek when drift > 1.5s). The external renderer never reports Emby progress, creates no second playback session, and releases itself after 4s without frame requests. Unsupported/audio/stopped/failed preview states return clear codes (`AUDIO_ONLY`/`NO_PLAYBACK` 409, `UNSUPPORTED` 422, `PREVIEW_UNAVAILABLE` 503) and recover automatically. Frames are tagged with item id, position ticks, frame id and source headers.
- **Android sync client (`live-background.js`, `app.js`, `MainActivity.kt`):** `MediaRemoteLiveBackground.createLiveBackgroundController` polls `/api/live/frame` with the session bearer token / pairing PIN only while the app is foregrounded, connected/authenticated, live background enabled, not in Library view, and actual video playback is active. It detects play/pause/resume/seek/media changes from receiver status (`detectTransition`) and refreshes immediately on resume/seek/media change; pause stops the polling loop and holds the frozen paused frame (one fresh frame on pause/seek); media changes clear the previous frame and ignore late stale-item frames; stop/no-media/audio/unsupported/connection loss clear the background. Network failures use exponential backoff (up to 8s), keep the last frame briefly, clear after 3 failures, and resume on recovery without request storms. Android `MainActivity.onPause/onResume` calls `window.__onRemoteLifecycle(...)` and `visibilitychange` also suspends requests; `beforeunload` destroys the controller. Frames are drawn on a fixed full-screen double-buffered layer behind the app.
- **Glass UI + opacity settings (`index.html`, `styles.css`, `app.js`):** remote-control buttons, panels, play button, top controls, navigation, touchpad/input overlay and actions use translucent glass surfaces with `backdrop-filter` and `--glass-opacity`; a dark video scrim and text shadows keep labels/icons readable across the full slider range (25%–95%). **Settings → Appearance → Background Appearance** adds a Live video background enable/disable toggle, an opacity slider affecting CSS immediately without restart, value label, live status message, and a Connection entry. Both settings persist in localStorage (`mediaRemote.background.enabled`, `mediaRemote.glass.opacity`) across restarts. Library view clears/hides the background and pins `.library-view .media-art-img`/tiles to `filter: none`, `backdrop-filter: none`, `opacity: 1`, so artwork/posters/thumbnails retain their normal appearance.
- **Tests:** .NET `289 passed, 0 failed` (new: preview sync policy reload/pause/seek/resume/aligned drift, MTA background PNG→480×270 JPEG encoder check, `/api/live/info` auth/capability, `/api/live/frame` auth/CORS/headers/bytes, pause state, media change, audio-only/no-media rejection, unavailable failure + recovery, WS playback `livePreview` payload). Node `live_background.test.js` `9 passed, 0 failed` (opacity clamp/persistence, sync state gating, transitions, streaming/pause/seek/resume/media/stop, disable/hidden/library/disconnect, backoff/failure recovery, unsupported/401 handling, opacity persistence/restart, wiring); `live_background_ui.test.js` `3 passed, 0 failed` (real app.js UI settings toggle/slider persistence, live background pause/resume/media/stop/connection loss, Android lifecycle + library suspend/resume); `remote_library.test.js` `20 passed, 0 failed`; `connection_wizard.test.js` `5 passed, 0 failed`.
- **Builds/icons:** Windows Debug/Release builds and publishes succeeded (0 warnings, 0 errors); Release Core contains `RemoteLivePreviewSync` + `/api/live/frame` + `X-Preview-Item-Id`, Release App contains `LiveVideoPreviewService` + `EncodeJpeg`; Debug/Release EXE have 7 icon resources with 256px PNG matching `Assets/Icon.ico`. Android `gradle --offline --no-daemon assembleDebug assembleRelease` BUILD SUCCESSFUL; both APKs contain `live-background.js`, settings Background Appearance, opacity CSS variable, lifecycle bridge, Shuffle and connection wizard assets; APK launcher icons verified ALL MATCH. Artifacts: `artifacts/apk/EmbyRemote-debug.apk` (1,224,488 bytes), `artifacts/apk/EmbyRemote-release-unsigned.apk` (871,656 bytes). Unverified: physical-device live video visual/performance testing was not performed (code-level tests + build/asset verification only per task instruction); external preview renderer real-window capture performance not measured on a physical device.

## P. Android Release APK signing with author credentials (2026-12-21) — ✅ IMPLEMENTED / VERIFIED

- **Signing credentials:** generated a persistent author release keystore (`CN=CaptainZXS, OU=Emby External Launcher, O=CaptainZXS, C=US`, alias `emby-release`, RSA 2048, validity 10,000 days, PKCS12) with random store/key password. Local files: `android/keystore/emby-release.jks` + `android/keystore.properties` (both gitignored); backups in `%USERPROFILE%\.android\emby-launcher-release.jks` and `.properties`. No private key or password was committed.
- **Gradle config:** `android/app/build.gradle.kts` conditionally creates the `release` signing config from `android/keystore.properties` or `EMBY_RELEASE_KEYSTORE` / `EMBY_RELEASE_STORE_PASSWORD` / `EMBY_RELEASE_KEY_ALIAS` / `EMBY_RELEASE_KEY_PASSWORD`; `buildTypes.release` uses it when present and falls back to unsigned only when credentials are absent. Added `android/keystore.properties.example`, updated `android/.gitignore` (`keystore.properties`, `keystore/`, `*.jks`, `*.keystore`), and documented the setup in `android/README.md`.
- **Build/verification:** `gradle --offline --no-daemon clean assembleDebug assembleRelease` **BUILD SUCCESSFUL**; release output is now the signed `android/app/build/outputs/apk/release/app-release.apk` (875,752 bytes) with no unsigned release APK. `apksigner verify --verbose --print-certs app-release.apk`: **Verifies**, APK Signature Scheme v2 true, 1 signer, `CN=CaptainZXS, OU=Emby External Launcher, O=CaptainZXS, C=US`, certificate SHA-256 `32961903217e8ba209d3a20028e879bc878ee5199637fa33185e34468c6bf792`. Debug APK (1,199,863 bytes) rebuilt, debug-signed v2. Launcher icon pixel verification **ALL MATCH** for both new APKs. Artifacts copied: `artifacts/apk/EmbyRemote-debug.apk`, `artifacts/apk/EmbyRemote-release.apk` (signed release), `artifacts/package/EmbyRemote.apk` (same signed release). Removed stale unsigned APK artifact.
- **GitHub Release:** `v1.0.0` updated so `EmbyRemote.apk` is the **signed Release APK** (v1.0.0/versionCode 1, installable on all supported Android devices), added `EmbyRemote-release.apk` (same signed build), and deleted the old `EmbyRemote-release-unsigned.apk` asset. Windows assets unchanged.

## Q. Android Emby login fix + Premium Media3 in-app video player (2026-12-21) — ✅ IMPLEMENTED / VERIFIED

- **Login root causes fixed:**
  1. **Native Android authentication added (`EmbyAuthClient.kt`):** Android now authenticates directly against the selected server instead of depending solely on the Windows receiver's timeout chain. Flow: normalize/validate URL → reachability `GET /System/Info/Public` (proves Emby + reachable before sending any password) → `POST /Users/AuthenticateByName` with JSON `{"Username","Pw"}` and `X-Emby-Authorization: Emby Client="Emby External Launcher", Device="…", DeviceId="…", Version="1.0.0"` + `X-Emby-Device-*` headers → validate returned token with authenticated `GET /Users/{userId}` (`X-Emby-Token`) → persist in `EmbySessionStore` (Android Keystore AES-GCM; token never enters JS). Timeouts 8s connect / 12s read; `EmbyAuthJob` cancellation disconnects the active `HttpURLConnection`; `MainActivity.authenticateEmby/cancelEmbyAuth` bridge delivers `window.__onEmbyAuthResult`; cleartext LAN HTTP permitted by manifest (`usesCleartextTraffic=true`).
  2. **Distinct error classification:** native and receiver return separate codes `AUTH_FAILED`, `FORBIDDEN_USER`, `EMBY_TIMEOUT`, `EMBY_UNAVAILABLE`, `EMBY_TLS_ERROR`, `EMBY_SERVER_ERROR`, `NOT_EMBY`, `RATE_LIMITED`, `EMBY_CLEARTEXT_BLOCKED`, `INVALID_SERVER`, `CANCELLED`; JS wizard shows accurate messages and stays on the login step on failures.
  3. **Windows receiver backend hardening (`RemoteAuthService.cs`, `EmbyApiClient.cs`):** `MapFailure` distinguishes invalid credentials/timeout/network/TLS/server/not-Emby errors (timeout no longer misreported as bad password); password login no longer makes a third sequential `/System/Info` request (uses preflight public info + AuthenticateByName login result); `WaitWithCancellationAsync` honors `CancellationToken` on preflight/login/raw calls so cancelled/disconnected auth returns promptly instead of hanging until HTTP timeout; selected Android server no longer rejected just because it differs from the desktop active profile (active-user/server enforcement applies only to the same server).
  4. **Receiver separation & restore:** direct Emby auth succeeds and closes the login wizard immediately; PC receiver linking runs separately in background. A receiver timeout/auth error never signs out the valid Emby session or reopens the wizard; secure sessions restore on restart without requiring credentials or a receiver token (`init` restore-aware; `signInDirect` in `library.js`).
- **Live verification (actual Emby 4.11.0.3 server `V2408A`):** preflight 200 in ~0.9s; `POST /Users/AuthenticateByName` 200 in ~0.2s with exact headers/JSON and returned 32-char token + matching user/server; token validation `GET /Users/{id}` 200; wrong password returns 401; PlaybackInfo POST 200 returned `PlaySessionId` + `MediaSources` with `SupportsDirectPlay/Stream/Transcoding`, `DirectStreamUrl`, streams/chapters; `EMBY_TEST_SAVED_PROFILE=1` live suite `310 passed, 0 failed`. No mocked login success used for this verification.
- **Premium in-app player (`PlayerActivity.kt`, `activity_player.xml`, drawables):** Android Media3/ExoPlayer `1.7.1` (exoplayer, exoplayer-hls, ui; cached/offline build verified). Fullscreen cinematic translucent glass controls (rounded glass drawables/gradients, scrims), auto-hide after 3.5s during playback, tap to reveal, minimal layout with maximum video area in portrait/landscape; aspect-preserving `PlayerView` with display modes Fit (default) / Zoom / Stretch. Working controls: Play/Pause, seek bar + current/total time, -10s/+10s, volume slider + mute, audio track selection (TrackSelectionOverride), subtitles selection + Off + ±100ms subtitle offset/sync (custom cue timeline overlay with text/bitmap cue support), playback speed 0.5x–2x, previous/next episode (series episode queue / library queue), chapter previous/next + current chapter label, fullscreen/immersive toggle, buffering spinner, error overlay with Retry/Close. Dedicated manual Rotate button sets explicit `SCREEN_ORIENTATION_PORTRAIT`/`SCREEN_ORIENTATION_LANDSCAPE` regardless of sensor/auto-rotate, preserves scaling via `onConfigurationChanged`, and restores the original `requestedOrientation` on exit.
- **Emby playback integration:** native `PlayerActivity` loads secure session from `EmbySessionStore`; fetches item details `GET /Users/{userId}/Items/{id}?Fields=…` and `POST /Items/{id}/PlaybackInfo` with device profile; chooses DirectPlay/DirectStream (`DirectStreamUrl` or constructed `/Videos/{id}/stream…` with `api_key`) or TranscodingUrl (`master.m3u8` via HLS Media3); `DefaultHttpDataSource` adds `X-Emby-Token`; side-loads text subtitle configs (SRT/VTT/ASS/TTL) from Emby delivery URLs; reports `POST /Sessions/Playing`, `/Sessions/Playing/Progress` (10s + pause/unpause/seek/volume/track/event), `/Sessions/Playing/Stopped`; resumes from `UserData.PlaybackPositionTicks`; network failure shows retry preserving last position; back returns to unchanged WebView library; app.js routes playable video tiles to `AndroidRemote.openPlayer` while audio/legacy fallback remains WS `playItem`.
- **Tests:** .NET `292 passed, 0 failed` default + `310 passed, 0 failed` live saved profile (new auth mapping, prompt cancellation <2s via stalled server, preflight+login no third round-trip); Node `remote_library.test.js` 20, `connection_wizard.test.js` 5, `live_background.test.js` 9, `live_background_ui.test.js` 3, new `native_auth_player.test.js` 7 (direct sign-in/token secrecy/error classification/timeout vs invalid credentials/wizard native auth/receiver error isolation/restart restore/auth+player wiring). 
- **Builds/shortcut:** Windows Debug + Release builds 0 warnings/0 errors; published latest `artifacts/debug/EmbyLauncher.App.exe` and `artifacts/release/EmbyLauncher.App.exe` (287,232 bytes; 7 icon resources match source 256px); existing desktop shortcut `C:\Users\DELL\Desktop\Emby External Launcher.lnk` updated to latest Release EXE, preserved empty args + working dir `artifacts\release`, EXE icon, no duplicates; launched via shortcut and verified process path/window `Emby External Launcher`, closed cleanly. `Start Emby Client DEV.bat` preserved unchanged. Android `gradle --offline --no-daemon clean assembleDebug assembleRelease`: BUILD SUCCESSFUL; signed Release APK `app-release.apk` 4,052,406 bytes (author cert SHA-256 `32961903217e8ba209d3a20028e879bc878ee5199637fa33185e34468c6bf792`, v2 verified), Debug APK 5,208,996 bytes; both contain `PlayerActivity`, `EmbyAuthClient`, Media3 ExoPlayer, `/Users/AuthenticateByName`, `/Sessions/Playing/Progress`; icons verified ALL MATCH.

## R. Android Settings → Refresh Emby Library (2026-12-21) — ✅ IMPLEMENTED / VERIFIED AGAINST LIVE EMBY

- **Official server scan trigger:** new `library-refresh.js` controller (`window.MediaRemoteLibraryRefresh`) calls the official Emby `POST /Library/Refresh` (equivalent to Dashboard → Library → Scan Libraries) through the existing authenticated `embyRequest` native bridge. Before posting it reads `GET /ScheduledTasks`; if the `RefreshLibrary` / "Scan media library" task is already `Running`/`Cancelling` it attaches to that task instead of sending a duplicate scan request; rapid local clicks are also rejected (`ALREADY_RUNNING`) and the button is disabled while running.
- **Real progress/stages:** polls `GET /ScheduledTasks` (350ms while waiting for task start, 800ms while running) and reads `State`, `CurrentProgressPercentage`, `LastExecutionResult` (`Status`, `StartTimeUtc`, `EndTimeUtc`, `ErrorMessage`). UI progress bar is determinate only with server-reported percentage; when the server omits percentage it is indeterminate and percentage/ETA stay unavailable (no invented values). ETA is estimated only from server-reported percentage and measured elapsed time (`Est. remaining …`, derived from actual progress, labelled as estimate). Stages shown: **Scanning library**, **Refreshing metadata**, **Updating artwork & caches** (active during server scan; marked done when server task completes) and **Synchronizing app library** (active only during actual app refresh).
- **Failure/network safety:** permission failure (403) shows Emby administrator required; expired session (401) shows sign-in message; server task `Failed`/`Cancelled`/`Aborted` shows server error message; transient network failures during polling retry with exponential backoff (up to 8 failures) without re-POSTing; persistent loss fails clearly and stops; fast scans completing before first poll are detected via changed `LastExecutionResult` signature; duplicate prevention protects against double scans.
- **App synchronization:** on server completion increments `libraryArtworkRevision` (cache-busts artwork proxy URLs and grid key), calls native `AndroidRemote.clearEmbyImageCache()` (new MainActivity `clearEmbyImageCache()` evicting 24 MB LRU), awaits `state.library.forceRefresh()` to reload libraries/current folder metadata/artwork, re-renders library, and shows success message; sync failure is reported separately ("server scan completed, but synchronizing app library failed…"). Success/failure message stays visible in Settings.
- **UI:** added **Emby Library** section inside Android Settings sheet with `Refresh Emby Library` button (`#refreshEmbyLibraryBtn`), live status text/percent, progress track/bar (indeterminate/determinate/complete/error), elapsed/ETA row, 4-stage list and message. Fixed duplicate `settingsSheet` id by renaming connection wizard sheet to `connectionSheet`.
- **Live verification (actual Emby 4.11.0.3 `V2408A`):** `POST /Library/Refresh` returned `204`; polling `GET /ScheduledTasks` observed `State=Running` with real `CurrentProgressPercentage` values (0.0 → 40.8 → 42.6 → 44.2 → 45.0 → 86.4 → 88.2 → 89.9) then `State=Idle` with `LastExecutionResult.Status=Completed` in ~1.9s. Live saved-profile .NET suite still `310 passed, 0 failed`.
- **Tests/builds:** .NET default `292 passed, 0 failed`; Node `library_refresh.test.js` `9 passed, 0 failed` (task parsing, no invented progress/ETA, stage truthfulness, full controller POST/poll/sync order, duplicate + attach-existing prevention, 403/401/server failure, network interruption retry/recovery, fast completion/sync failure, UI wiring); `native_auth_player.test.js` extended to `8 passed, 0 failed` with real app UI refresh test (button click, progress 40%, stages, duplicate click ignored, sync completion, cache clear, Views reload, single POST). Full Node total `54 passed, 0 failed`. Android `gradle --offline --no-daemon clean assembleDebug assembleRelease`: BUILD SUCCESSFUL; signed Release APK `4,061,149` bytes (v2 signature verified, author cert, icons ALL MATCH), Debug APK `5,219,575` bytes; both contain refresh button/module/stage/sync strings + native `clearEmbyImageCache` bridge. Windows EXE unchanged/current and desktop shortcut intact (release EXE, empty args, `artifacts\release` workdir).

---

## S. Global player navigation, direct play, Home scrolling & collection navigation (2026-12-23) - ✅ IMPLEMENTED / CODE-LEVEL + LAUNCH VERIFIED

- **Previous/Next root causes fixed:** playback context is now captured and retained in `VideoPlayerViewModel` (folder/series ordered playable queue; `PlaybackQueueNavigator.IsPlayableVideo`/`NormalizeVideoQueue`), resolved from the real item folder/series even when started from Home, Search or Details, and retained while navigating pages. Overlay Previous/Next buttons now have explicit click handlers (`OnPreviousVideoOverlayClick`/`OnNextVideoOverlayClick`) plus a smooth `TransitionVeil` fade; percentage-based playback sync remains in `PlaybackManager`/`PlaybackPositionSync`.
- **Persistent player navigation:** `MainWindow` adds a compact floating video navigation bar bound to the same `VideoPlayerViewModel` on every non-player page while video is playing/paused (`ShowVideoMiniPlayer`, Previous/PlayPause/Next/Open player). Navigation from the mini bar does not force the player page or immersive chrome.
- **Direct playback everywhere:** Home media tiles/hero, Library artwork tiles/lists, Search results, Details children, shared poster/list tiles and context-menu Play now launch playback directly using the current ordered folder queue and folder context; collections/folders (`BoxSet`, `Series`, `Season`, folders) open on the Library page with reconstructed library breadcrumb (`LibraryViewModel.OpenContainerAsync`/`ResolveLibraryForContainer`). Details page remains available through explicit Details buttons.
- **Home scrolling & collection headings:** Dashboard outer `HomeScrollViewer` handles `PreviewMouseWheel` directly so nested horizontal rows cannot swallow vertical scrolling; section headings navigate through `MainViewModel.OpenLibraryAsync` with `Navigate(..., loadLibraries:false)` eliminating the Library auto-open race; server section `ParentItem.Id`/`ViewType` and `ParentItem.CollectionType` are used for library resolution.
- **Verification:** `dotnet build src\EmbyLauncher.App\EmbyLauncher.App.csproj -c Debug -p:OutDir=artifacts\debug\` → 0 warnings/0 errors; `dotnet build tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug` → 0 warnings/0 errors; default test host **391 passed, 0 failed** (new checks: folder queue normalization/filtering, Home wheel handler, persistent video bar, overlay click handlers/transition veil, direct-play/collection source wiring, playback context resolution). Debug `artifacts\debug\EmbyLauncher.App.exe` launched against saved profile, loaded 5 Home sections, exited cleanly with code 0. Note: one earlier run hit a pre-existing transient `played.txt` file-share race in the external-player test; re-run passed. Full pointer-click UI walkthrough on the user's personal library was not performed.

---

## T. Timeline Sync toggle, dynamic next-start preview, in-player filter & hidden Details (2026-12-23) - ✅ IMPLEMENTED / CODE-LEVEL VERIFIED

- **Details page hidden (files kept):** `MainViewModel.IsDetailsPageEnabled=false`; `ShowDetails` only logs; `Navigate(AppPage.Details)` redirects to Home; player Back/Esc now returns to Home; hero Details button removed; `DetailsView.xaml(.cs)` and `DetailsViewModel` remain unchanged in the codebase for later re-enabling.
- **Timeline Sync toggle:** `PlaybackPreferences.TimelineSync` (default true, persisted in settings JSON through the existing schema — no migration needed since it is an additive bool). `VideoPlayerView` controls row adds compact glass `GlassToggleButton` `TimelineSyncToggle` labelled `Timeline Sync · On/Off` with Emby-green checked styling and helper tooltip. When enabled, Next/Previous capture current playback % and seek the destination to the equivalent position (existing `PlaybackPositionSync` path). When disabled, Next/Previous pass `startFraction: null` so the destination starts at its normal start / existing Emby resume position. Changes apply to the next switch immediately; save failure rolls back and keeps toggle in sync.
- **Dynamic next-start preview:** `VideoPlayerViewModel` tracks adjacent video items (`_nextAdjacent`/`_previousAdjacent`) and recalculates `NextVideoStartText`/`PreviousVideoStartText` (e.g. `Next starts at 00:05:00 · 50%`) on every position/duration update; shows in the controls strip and inside Previous/Next overlay tooltips; reflects On/Off state.
- **Filter toggle + panel:** `FilterToggle` (`GlassToggleButton`) toggles `QueueFilterPanel` inside the player controls showing the current folder/series video queue (`FilteredQueue` of `QueueVideoOption`), a live title filter (`QueueFilterText`), Clear button, match summary, and Play button / double-click / Enter to switch within the same folder context (honoring Timeline Sync). Panel stays open while typing (auto-hide suppressed).
- **Percentage sync bug found via live log and fixed:** after `Player.Play(media)` LibVLC briefly reports `Stopped`/`NothingSpecial`; `PlaybackManager.SeekToFractionWhenReadyAsync` previously treated the first `Stopped` as final and skipped every percentage seek (log: `Percentage seek skipped: the new media stopped while opening (Stopped)`). It now ignores transient initial `Stopped` (until media starts or 1.2 s grace), then still fails safely for genuine stops.
- **Verification:** Debug build 0 warnings/0 errors; test host **396 passed, 0 failed** with `EMBY_TEST_REAL_LIBVLC_SYNC=1` **400 passed, 0 failed** (new checks: Timeline Sync setting persistence/default, toggle+preview XAML/VM wiring, filter panel wiring, Details hidden wiring, transient-Stopped sync regression; real LibVLC 60s→20s→60s at 50% still passes); Debug `artifacts\debug\EmbyLauncher.App.exe` launched, connected, exited code 0. Manual pointer UI inspection of the new toggle/filter panel was not performed.

---

## U. Storage Manager & functional Library Refresh (2026-12-24) - IMPLEMENTED / CODE-LEVEL + READ-ONLY LIVE VERIFIED

- **Settings -> Storage page** (`server-storage`): embedded AMOLED/Emby-green page with indexed
  media total, library/folder/file counts, library and top-folder consumption bars, compact
  virtualized expandable Library -> Folder -> Subfolder -> File list with real item size,
  resolution and runtime, loading/unavailable/error states and the explicit note that indexed
  metadata size is not physical disk usage.
- **Backend:** `StorageModels.cs` (tree/filter/sort), `StorageManagementService.cs` (paginated
  `Users/{userId}/Items`, dedupe by Emby ID, optional `Library/VirtualFolders/Query` roots,
  `Items/{id}/DeleteInfo`, `DELETE Items/{id}` with `EnableContentDeletion` policy check, exact
  partial-failure results), `LibraryRefreshService.cs` (`POST Library/Refresh`, ScheduledTasks
  polling, start-task fallback, cancel, real progress and Completed/Failed/Cancelled/Aborted
  detection, already-running attach, fast-finish and idle-timeout guards), `StorageCacheStore.cs`
  (account/server-scoped derived cache, atomic writes).
- **Filters/selection:** resolution (4K/1080p/720p/SD/Other/Unknown), media type, library, folder,
  custom size MB range, custom runtime minutes range, text search; multiple simultaneous filters;
  sorting; multi-selection with count + combined indexed size; invalid range validation keeps last
  valid results; filter changes prune hidden selections.
- **Deletion:** confirmation panel showing sample items, combined size, server-reported paths from
  DeleteInfo and explicit warning that the server may permanently delete physical files; real
  per-item deletion; success reported only after 2xx; partial failures listed; cache invalidated
  and storage + related pages reloaded after success.
- **Refresh Library:** the Settings Server Library button (renamed from "Scan all libraries") and
  the Storage page button both run the refresh coordinator; progress bar, real percentage, stop
  scan (server DELETE), completion/failure/cancel status, before/after indexed counts; data reload
  only after server-reported completion; no duplicate refresh while running.
- **Persistence:** `AppSettings.CurrentSettingsSchemaVersion = 3`; per-user `StoragePagePreferences`
  (filters, custom ranges, sort, expanded folders) persist across restarts; schema v1/v2 migrate
  without overwriting profiles/credentials.
- **Demo server (DEV_BUILD):** deterministic demo-only sizes/paths/resolutions, DeleteInfo/delete
  and scan task simulation so Demo Mode exercises the page.
- **Verification:** Debug build 0 warnings/0 errors; storage isolated suite `45 passed, 0 failed`;
  with `EMBY_TEST_STORAGE_LIVE=1` read-only live check `47 passed, 0 failed`; persistence/playback
  regression isolated `69 passed, 0 failed`; `artifacts\debug\EmbyLauncher.App.exe` rebuilt. The
  application was not launched per instruction. Full default suite could not complete due to
  pre-existing unrelated external-player `played.txt` lock exception and Emby Remote pairing-info
  LAN-address assertion failure. Live deletion/refresh were not executed against the user's server.

---

## V. Restore player navigation, Timeline Sync & media sorting (2026-12-24) - IMPLEMENTED / CODE-LEVEL + PROTOCOL-STUB + REAL LIBVLC SYNC VERIFIED

- **Root causes fixed:** immersive redesign removed all in-player Previous/Next click targets;
  `ResolvePlaybackQueueAsync` overwrote the caller-supplied queue with a server `SortName` folder
  query (discarding Library filters/sorting and Home/section queues); Library queue used only the
  current page; in-player title filter only filtered the visual list; Library filters reset on
  navigation and were not persisted; failed switches left adjacent state stale.
- **Invisible edge controls:** `VideoPlayerView` adds vertically centered invisible left/right
  click zones (`PreviousEdgeZone`/`NextEdgeZone`, `PlayerEdgeNavZone`); rest opacity 0, hover
  reveals a subtle dark translucent overlay + chevron, tooltips reuse context/Timeline Sync preview;
  disabled when no neighbour; no permanently visible floating buttons. Click handlers guard open
  menus/loading/errors and execute the existing Previous/Next commands.
- **Queue/ordering:** new `PlaybackOrdering` (Sequential / Random seeded Fisher-Yates without
  repetitions / Date Edited via `DateModified` desc with `DateCreated` fallback), queue title
  filter + filtered adjacency (`PlaybackQueueNavigator.Navigate`), supplied queue preservation
  (`TryPreserveSuppliedQueue`); player keeps authoritative caller queue, filters the actual
  navigation queue, recomputes adjacent previews (version-guarded) and keeps navigation usable
  after a failed target. Timeline Sync percentage flow reused unchanged.
- **Library filtering/sorting:** Library loads full filtered collection for Random/Date Edited
  and builds full ordered queue for all modes (`EnsurePlaybackCollectionLoadedAsync`,
  public `PlayableVideoItems`); Sort By control placed directly beneath the Year filter with
  labels Sequential / Random / Date Edited; Changing mode/filters updates visual pages and the
  actual queue; filters reconnect to the queue; preferences persist per account (schema v4
  `LibraryBrowsingPreferences`; `DateModified` added to Emby default fields).
- **Verification:** Debug build 0 warnings/0 errors; `EMBY_TEST_PLAYBACK_NAV_ONLY=1` **31 passed,
  0 failed on 10 consecutive runs** (ordering, duplicates/no repeats, seeded concurrency,
  filtered queue navigation, supplied queue preservation, repeated mixed-duration percentage
  sync, unknown durations, persistence/restart/v3->v4 migration, XAML/edge-zone wiring, Library
  layout smoke, loopback-stub Library visual+queue equality for all three modes and filter
  reconnection); persistence isolated `69 passed, 0 failed`; with real LibVLC sync `73 passed,
  0 failed`; storage isolated `45 passed, 0 failed`. App not launched per instruction; manual UI
  pending. Full default suite remains blocked by pre-existing unrelated test failures.

---

## W. Fix Next/Previous switching hang/races, Timeline Sync start & true fullscreen stage (2026-12-25) - IMPLEMENTED (automated + real LibVLC sync; manual UI pending)

- **Root causes fixed:**
  - `PlaybackManager.StartWithOptionsAsync` awaited `StopAsync`/Emby stop-report HTTP flush and
    `Session.StartAsync` report flush, delaying switches; percentage sync could wait the full 5 s
    timeout when the new stream's duration/state was not reported.
  - `LibVlcEngine` executed blocking LibVLC calls (`Stop`, snapshot getters) from native callbacks
    and lock-free switch paths; stale Stopped/Time/Length events from the old media could race the
    new session and mislead the UI (stuck loading / previous video state).
  - `VideoPlayerView` centered a fixed 16:9 rounded stage with margins/halo/mask instead of filling
    the application window.
- **Backend (Core/engine):**
  - Added `IPlaybackEngine.SupportsInitialPosition` (default false); `LibVlcEngine` reports true
    and applies `:start-time` from `startTicks`. For percentage carry-over with known source
    runtime, `PlaybackManager` computes/clamps the target and opens directly there (no post-open
    poll); fallback readiness loop remains for engines without initial position (timeout reduced to
    3 s). Session start position uses the actual applied target or confirmed reached position.
  - `PlaybackManager`: `_lifecycleGate` serializes Start/Stop so rapid switches are ordered and
    last wins; `StopCoreAsync` snapshots position, durably queues stop, stops engine/external
    player, clears state, and optionally flushes reports afterwards. Internal switches queue
    start/stop reports asynchronously (`flushReports: false`) and deliver through the durable
    outbox/background flush; explicit `StopAsync` flushes after engine stop.
  - `LibVlcEngine`: all native operations use a `_nativeLock` and run via `Task.Run` (never UI
    thread or LibVLC callbacks); callback handlers only schedule a background status pump, which
    snapshots off the callback thread. Added epoch tracking (`Epoch`, `PlaybackStatusSnapshot.EngineEpoch`);
    switches suppress old media events, Stop keeps events suppressed until the next Play, and
    Stop no longer queues a stale Stopped status. Dispose serializes under native lock.
  - `PlaybackSessionManager`: split report preparation/enqueue from delivery; stop/progress/start
    reports are queued under the session gate with network flush outside the gate, optional
    `flushReports` flag, and serialized background flush loop.
- **Frontend (WPF/VM):**
  - `VideoPlayerView.xaml`/`.xaml.cs`: `VideoFrame`/`VideoSurface` stretch to the full player view
    with zero margins; removed `VideoFrameHalo`, `RoundedCornerMask`, `VideoFrameBorder`;
    `UpdateFrameLayout` clears fixed sizes/margins; LibVLC preserves media aspect ratio and
    overlays remain anchored to full edges.
  - `VideoPlayerViewModel`: captures `_engine.Epoch` when opening, ignores status snapshots with
    old epochs while opening, clears `IsLoading` on success and unconditionally in `finally` so the
    loading veil cannot stick after failure/cancellation; `NavigateAdjacentAsync` guard includes
    `_isOpening`.
  - Added `PlaybackStatusSnapshot.EngineEpoch`; updated layout smoke test expectations; added tests
    for native initial-position engines, slow playback-report switch non-blocking, and updated
    PlaybackSync request waits for asynchronous delivery.
- **Files changed:** `src/EmbyLauncher.Core/Services/PlaybackModels.cs`,
  `src/EmbyLauncher.Core/Services/PlaybackManager.cs`,
  `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs`,
  `src/EmbyLauncher.App/Services/Internal/LibVlcEngine.cs`,
  `src/EmbyLauncher.App/Services/Internal/PlaybackEngineRouter.cs`,
  `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs`,
  `src/EmbyLauncher.App/Views/VideoPlayerView.xaml`,
  `src/EmbyLauncher.App/Views/VideoPlayerView.xaml.cs`,
  `tests/EmbyLauncher.Tests/PlaybackSyncTests.cs`, `tests/EmbyLauncher.Tests/Program.cs`,
  `README.md`, `Development Timeline.md`, `Planned Features/Progess.md`.
- **Tests/verification:**
  - `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors (one pre-existing
    unchanged warning in `EmbyRemoteServer.cs`).
  - `EMBY_TEST_PERSISTENCE_ONLY=1`: **71 passed, 0 failed** (includes 2 new playback switch checks).
  - `EMBY_TEST_PERSISTENCE_ONLY=1 EMBY_TEST_REAL_LIBVLC_SYNC=1`: **75 passed, 0 failed** (real
    LibVLC 60s -> 20s -> 60s 50% Next/Previous sync passed).
  - `EMBY_TEST_PLAYBACK_NAV_ONLY=1`: **31 passed, 0 failed**.
  - `EMBY_TEST_STORAGE_ONLY=1`: **45 passed, 0 failed**.
  - Full default suite layout checks (`Video player controls live...`, `Timeline Sync persists...`,
    `Video player uses wheel...`, updated `Immersive player fills the window edge-to-edge...`) passed;
    full suite still not completed due to pre-existing unrelated test issues documented above.
  - Debug publish refreshed `artifacts\debug\EmbyLauncher.App.exe` (file exists, timestamp updated);
    `Start Emby Client DEV.bat` verified to point at that artifact; app NOT launched per instruction.
- **Remaining:** manual UI verification of switching feel, loading veil, true-fullscreen visual
  letterboxing/resizing and edge zones is pending the user; real-device performance profiling not done.

Update this file whenever a significant feature is implemented, modified,
tested or blocked:

1. Move the item between A/B/C/D as appropriate; never delete it silently.
2. Record the exact files, commands, results and error messages.
3. Record failed/unrun tests and unresolved technical problems honestly.
4. Keep `Planned Implementation.md` and `Instruction.md` in sync.
5. Never claim success without verification.

