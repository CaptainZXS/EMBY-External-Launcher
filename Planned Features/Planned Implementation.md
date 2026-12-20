# Planned Implementation

This document is the **roadmap**: the complete planned implementation of the
EMBY External Launcher. It describes what the application should do, why each
feature exists, what it depends on, and the requirements that define "done".

It is intentionally written against the current architecture:

- `src/EmbyLauncher.App` — WPF (.NET 8, `net8.0-windows`) views, view models,
  themes and converters.
- `src/EmbyLauncher.Core` — connection/auth facade, settings, media resolution,
  playback, server administration and player adapters.
- `src/Emby.ApiClient` — vendored official `MediaBrowser/Emby.ApiClients`
  client (v4.10.2.0, `netstandard2.0`); do not edit generated code.
- `tests/EmbyLauncher.Tests` — STA console test host, real HTTP protocol stub
  and optional live-server checks.

**Status is not tracked here.** See `Progess.md` for what is actually built,
tested, partial, remaining or blocked. See `Instruction.md` for working rules.

Legend used in requirement checklists:

- `[x]` — baseline present in the current source tree (verify in `Progess.md`).
- `[ ]` — required work still open.

---

## 1. Homepage and dashboard

**Purpose.** Give the user an immediate, trustworthy overview of the connected
server and one-click access to the media they are most likely to continue or
revisit. The dashboard must never show invented items; every tile comes from
the live Emby API.

**Expected functionality**

- Welcome header with the connected server name and the signed-in user.
- Configurable, reorderable sections: My Libraries, Continue Watching,
  Recently Added, Favorites and Recently Watched.
- Each section can be shown/hidden, reordered, and capped by an item limit.
- Hidden library ids are honored.
- Tiles show artwork, title and (optionally) metadata, with play, favorite and
  watched actions plus navigation into the library/details pages.
- Empty states explain why a section has no content instead of showing blanks.
- A user-selection prompt appears when a server-level credential (API key)
  does not identify exactly one user.

**Dependencies**

- `ConnectionManager` / `EmbyApiClient` (`GetUserViewsAsync`,
  `GetResumeItemsAsync`, `GetLatestItemsAsync`, `GetFavoritesAsync`,
  `GetItemsAsync`), `ImageCache`, `HomeScreenSettings`, `DisplaySettings`.

**Implementation requirements**

- [x] Load every section from real Emby calls; gate each on its `Show*`
      preference and apply `ItemLimit`, `SectionOrder` and `HiddenLibraryIds`.
- [x] Compute summary counts from returned data, not constants.
- [x] Wire `OpenLibrary`, `OpenItem`, `Play`, `ToggleFavorite`,
      `TogglePlayed`, `SelectUser` and `Refresh` commands.
- [ ] Decide and implement the intended meaning of the "Recommended" slot:
      currently it is a "Recently Watched" query, not a recommendation engine.
      Either implement a real recommendation source or rename the setting honestly.
- [ ] Provide a visible refresh/loading state while sections are loading.
- [ ] Verify section reordering and visibility changes take effect without a
      full application restart.

Key files: `ViewModels/CatalogViewModels.cs` (`DashboardViewModel`),
`Views/DashboardView.xaml`, `Models/Settings.cs` (`HomeScreenSettings`),
`Services/ImageCache.cs`.

---

## 2. Emby API integration

**Purpose.** All server communication must go through the official Emby C#
client so behavior matches the real Emby protocol and future server versions.
The launcher adds only what the official client cannot express (binary artwork
fetching and external-player URLs) and keeps that code isolated.

**Expected functionality**

- Exactly one official client instance per active server profile; no global
  client and no cross-profile sharing.
- One adapter (`EmbyApiClient`) exposes typed operations to the rest of the app:
  system info, users, views, items, resume/recent/favorite queries, search,
  item details, played/favorite updates and playback reporting.
- Use generated `*ServiceApi` calls wherever the snapshot provides them.
- Documented endpoints that the official snapshot cannot express (session
  list, binary images, direct-stream/transcode/image URLs) are composed
  explicitly, with a comment explaining why.
- Views never call REST directly; they use `ConnectionManager`.

**Dependencies**

- Vendored `Emby.ApiClient` (RestSharp + ServiceStack.Text), `AppLogger`.

**Implementation requirements**

- [x] Wrap official service APIs and official authenticators.
- [x] Keep one client per profile; tear down before connecting to another.
- [x] Normalize and validate server URLs (scheme, credentials, path prefix).
- [x] Handle `401` centrally via the `Unauthorized` event and map auth issues
      to distinct `ConnectionStatus` values.
- [x] Treat reachability separately from authentication (offline ≠ bad password).
- [ ] Replace the hand-built `/Sessions` request if a future official snapshot
      exposes it; keep the fallback documented until then.
- [ ] Reconcile the class comment "No HTTP request is hand-written here" with
      the three explicit endpoints/URL builders, or remove the claim.
- [ ] Pass `CancellationToken` through every generated call where supported
      (currently several admin/session checks ignore it).

Key files: `Services/EmbyApiClient.cs`, `Services/ConnectionManager.cs`,
`src/Emby.ApiClient/`, `src/Emby.ApiClient/OFFICIAL_SOURCE.md`.

---

## 3. Authentication and account management

**Purpose.** Support every Emby credential mode the server offers, identify the
correct user for server-level credentials, and never guess an identity.

**Expected functionality**

- Sign in with API key, username/password, or a saved access token.
- Verify credentials without destroying an existing working session.
- Resolve the user explicitly: stored user id → exact username match → the
  only user on the server → ask the user to choose. Never assume "first user".
- Take the authenticated user directly from `/Users/AuthenticateByName` for
  password sign-in.
- Store credentials per profile, separately from non-secret identity fields.
- Clear/revoke credentials on disconnect according to user choice, while
  preserving saved profiles.

**Dependencies**

- `EmbyApiClient` authenticators (`EmbyApiKeyAuthenticator`,
  `EmbyPasswordAuthenticator`, `EmbyKnownTokenAuthenticator`),
  `SettingsManager` secret store, `SetupView`.

**Implementation requirements**

- [x] Dispatch the three `AuthMethod` values in `ConnectionManager`.
- [x] Expose user selection in the dashboard/setup UI for `RequiresUserSelection`.
- [x] Persist `UserId`/`UserDisplayName`/`ServerId`/`ServerName`/`ServerVersion`
      on success.
- [ ] Fix the case where a failed user lookup during API-key/token login
      currently invalidates an otherwise working server-level credential.
- [x] Wire `WebSocketManager.AccessDenied` into `ConnectionManager.SessionExpired` (2026-12-20)
      so remote logout is handled the same as a REST `401`.
- [x] Ensure the duplicate-connection shortcut validates the supplied secret (2026-12-20)
      instead of returning success for any secret on an already-connected profile.
- [ ] Add automated coverage for password and API-key failure classification
      against a real server, not only the protocol stub.

Key files: `Services/ConnectionManager.cs`, `Services/EmbyApiClient.cs`,
`Services/AuthenticationResults.cs`, `Views/SetupView.xaml(.cs)`,
`ViewModels/AppViewModels.cs` (`SetupViewModel`).

---

## 4. Persistent server connections

**Purpose.** Let users save several servers, reconnect reliably after a restart
or network interruption, and understand the exact state of each connection.

**Expected functionality**

- Save, rename, duplicate, default-select and delete server profiles.
- Restore the active/default profile on startup when credential remembering is
  enabled; otherwise return to setup without pretending to be connected.
- Keep lifecycle states distinct: `Unknown`, `Disconnected`, `Connecting`,
  `Connected`, `AuthenticationRequired`, `InvalidCredentials`,
  `ServerUnreachable`, `ConnectionError`.
- Preserve profiles and secrets on failed/expired/unreachable attempts.
- Auto-reconnect the WebSocket with a configurable interval; detect 401 and
  stop reconnecting when the session is revoked.
- Expose connection status, server/user identity and copyable connection info.

**Dependencies**

- `SettingsManager`, `ConnectionManager`, `WebSocketManager`, `App.RestoreSessionAsync`.

**Implementation requirements**

- [x] One active connection at a time with per-profile client instances.
- [x] Token-first restore attempts that preserve the whole credential bundle.
- [x] WebSocket reconnect loop with redacted URLs and configurable interval.
- [ ] Add background REST reconnection/re-validation (today reconnect is
      explicit through `ReconnectAsync`).
- [ ] Add heartbeat/backoff to the WebSocket loop and a hard frame-size limit.
- [ ] Ensure `StateChanged` is marshaled to the UI thread like `StatusChanged`.
- [ ] Make `WebSocketManager.Dispose` perform the full teardown (`StopAsync`
      path), and avoid cancel-only disposal in `PlaybackManager.Dispose`.

Key files: `Services/ConnectionManager.cs`, `Services/WebSocketManager.cs`,
`Services/SettingsManager.cs`, `App.xaml.cs`.

---

## 5. Library browsing and management

**Purpose.** Provide a complete hierarchical browser over Emby libraries and
allow library additions/removals from the server administration area (see §10).

**Expected functionality**

- Browse library → show → season → episode, movies, music and folders.
- Breadcrumb navigation, back and home commands.
- Server-side search plus type, played/favorite, genre and year filters.
- Sorting by name, year, date created, rating, runtime and date played, in
  ascending or descending order.
- Pagination (60 items per page) with next/previous and a result count.
- Grid/list view toggle, poster sizing and optional metadata under artwork.
- Play, favorite and watched actions on every item tile.

**Dependencies**

- `EmbyApiClient.GetUserViewsAsync/GetItemsAsync/GetSearchAsync`,
  `PlaybackManager`, `ImageCache`, `DisplaySettings`, `HomeScreenSettings`.

**Implementation requirements**

- [x] Implement browsing, search, filters, sorting, pagination, grid/list and
      item actions against real API calls.
- [x] Cache views per server/user and invalidate when either changes.
- [ ] Reload items immediately when sort field/order changes (currently the
      change applies only on the next load).
- [ ] Persist the grid/list choice back to `Display.ListViewByDefault`.
- [ ] Add server-side filtering refinements (studios, tags, people) if the
      planned UI exposes them.

Key files: `ViewModels/CatalogViewModels.cs` (`LibraryViewModel`, `SearchViewModel`),
`Views/LibraryView.xaml`, `Views/SearchView.xaml`, `Views/Shared.xaml`.

---

## 6. Media metadata and artwork

**Purpose.** Present accurate, complete metadata and artwork from Emby, with
safe local caching so browsing stays fast and offline-tolerant.

**Expected functionality**

- Details page: title, tagline, overview, genres, ratings, official rating,
  runtime, premiere date, studios, directors, writers, cast with roles,
  provider ids and play statistics.
- Technical information: resolution, codecs, frame rate, bitrates, container,
  file path/size/protocol, audio tracks and subtitle tracks.
- Child navigation (seasons, episodes, album tracks).
- Artwork for posters, backdrops, thumbs and logos at requested widths.
- Cache images on disk keyed by item id, image type and tag; deduplicate
  concurrent downloads; write atomically; never store secrets in image URLs
  that are logged.

**Dependencies**

- `Emby.ApiClient.Model.BaseItemDto`, `ImageCache`, `EmbyApiClient.GetImageBytesAsync`,
  `PresentationFormat`.

**Implementation requirements**

- [x] Bind real metadata from `GetItemAsync` and `MediaSources`/`MediaStreams`.
- [x] Implement tag-keyed disk cache with shared in-flight task deduplication.
- [ ] Refresh `Title`/`Subtitle` from the full item and add a loading state to
      the details page (the full load is currently fire-and-forget).
- [ ] Add cache eviction/TTL and cleanup of stale tag-keyed files.
- [ ] Verify image URLs never leak tokens into logs or clipboard payloads.

Key files: `ViewModels/CatalogViewModels.cs` (`DetailsViewModel`),
`Views/DetailsView.xaml`, `Services/ImageCache.cs`, `Services/EmbyApiClient.cs`.

---

## 7. External player integration

**Purpose.** Launch media in the user's preferred external player, using a
local file when reachable and an Emby HTTP stream otherwise.

**Expected functionality**

- Support MPC-HC (web interface), VLC (HTTP interface), mpv (JSON IPC) and a
  user-configured custom executable.
- Automatic player detection and an explicit per-profile/global preference.
- Start-position/resume support per player (`{s}`, `--start-time`, `--start`,
  `{start}`).
- Path mappings from server prefixes to client prefixes, including UNC shares.
- Clear, actionable errors when a player executable is missing or fails to launch.
- Custom players are launch-only by design; this must be stated in the UI.

**Dependencies**

- `PlayerFactory`, `ProcessPlayerBase`, the four adapters, `MediaResolver`,
  `PlayerSettings`, `PathMapping`.

**Implementation requirements**

- [x] Implement all four adapters and automatic detection.
- [x] Resolve direct file, network share and HTTP direct stream with path mapping.
- [x] Expose player configuration in Settings and Players pages.
- [ ] Honor `MediaResolution.CanControlPlayback` when selecting an adapter for
      HTTP streams (currently only the resolution kind is considered).
- [ ] Make `PlaybackMode.DirectFile` report a clear error instead of silently
      falling back to HTTP when the mapped file is missing.
- [ ] Avoid embedding the API token in player command lines where possible.
- [ ] Verify at least one player launches successfully on the target machine.

Key files: `Services/MediaResolver.cs`, `Players/*`, `Models/Settings.cs`,
`Views/PlayersView.xaml`, `ViewModels/AppViewModels.cs` (`PlayersViewModel`).

---

## 8. Playback synchronization

**Purpose.** Report playback to Emby so resume positions and watched state stay
in sync, and allow Emby (or a remote client) to control the external player.

**Expected functionality**

- Report `PlaybackStart`, periodic `TimeUpdate`/`Pause`/`Unpause`, and
  `PlaybackStop` through the official `PlaystateServiceApi`.
- Track play session id, item id, media source id, play method, position,
  volume and mute state.
- Handle WebSocket commands: `Play`, `Playstate` (pause/unpause/stop/seek),
  `GeneralCommand` (volume/mute) and `SetVolume`.
- Respect `ResumePlayback`, `RememberPosition`, `SyncProgress`, progress
  interval and `RemoteControlEnabled` preferences.

**Dependencies**

- `PlaybackManager`, `WebSocketManager`, `EmbyApiClient`, generated
  `PlaybackStartInfo`/`PlaybackProgressInfo`/`PlaybackStopInfo` DTOs.

**Implementation requirements**

- [x] Start/progress/stop reporting and resume position on launch.
- [x] WebSocket play/pause/seek/stop and volume/mute commands.
- [x] Report a stop when a player exits naturally (session reports stop once).
- [x] Consistent `RememberPosition` handling through `PlaybackSessionManager`.
- [x] Report transcodes as `PlayMethod.Transcode` (`MediaSourceResolver`).
- [x] Handle remote `PlayRequestDto.StartPositionTicks`, `MediaSourceId`,
      `AudioStreamIndex` and `SubtitleStreamIndex`.
- [ ] Add repeat/shuffle/playback-rate/next/previous remote commands
      (local audio repeat/shuffle is implemented).
- [ ] Improve legacy external-player fidelity: VLC false-stop/mute, mpv IPC
      reconnect, MPC-HC sub-second position (internal player avoids these).

Key files: `Services/PlaybackManager.cs`, `Models/Dtos.cs`,
`Services/EmbyApiClient.cs`, `Services/WebSocketManager.cs`.

---

## 9. Complete Settings Center

**Purpose.** Provide one place for local preferences and server-side settings,
with a clear separation between values stored locally and values read from or
written to Emby.

**Expected functionality**

- Three groups: Emby Web Settings, User Preferences and Emby Server Settings,
  with a secondary sidebar navigation.
- Local sections: General, Playback, Keyboard & Remote, Display, Home Screen,
  User Playback, Subtitles, Profile (name) and Notifications.
- Server sections: Dashboard, General, Users, Premiere, Library, Live TV,
  Network, Transcoding, Database, Conversions, Scheduled Tasks and Logs.
- Save/reset per section; unknown server sections cannot be reset locally.
- Permission messaging for non-administrator accounts.

**Dependencies**

- `SettingsManager`, `SettingsViewModels`, `ServerAdministrationService`,
  `App.ApplyAppearance/ApplyCulture`, `ShortcutService`, `PlaybackManager`.

**Implementation requirements**

- [x] All 21 sections exist, navigate, load and persist local values.
- [x] Apply language, theme, date/time format, landing page, appearance
      resources, home layout, notification toasts, shortcuts and playback
      preferences at runtime.
- [ ] Apply theme/poster/metadata changes live instead of only at next start.
- [ ] Consume persisted-but-unused fields: `ShowItemCounts`,
      `Playback.PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`,
      `SubtitleLanguage`, all subtitle styling fields,
      `Notifications.DesktopNotifications` and `MinimizeToTray`.
- [ ] Wire the "Focus search" shortcut to an actual focus command and decide
      the intended global behavior of "Play / Pause".
- [ ] Fix the mojibake status strings in `AppViewModels.cs`
      (for example `Connectingâ€¦`, `âœ“`, `Â·`).

Key files: `Views/SettingsView.xaml(.cs)`, `ViewModels/SettingsViewModels.cs`,
`Services/SettingsManager.cs`, `App.xaml.cs`.

---

## 10. Server administration

**Purpose.** Let an administrator inspect and safely modify the Emby server
from the client, using only API operations the official client supports.

**Expected functionality**

- Dashboard: system info, user/library/session counts, activity log.
- Users: list, create (with optional password), delete, rename, toggle admin.
- Libraries: virtual folder list, add, remove, refresh/scan.
- Scheduled tasks: list, start, stop.
- Logs: list log files and read redacted log lines.
- Configuration: server name edit; General/Network/Transcoding/Database
  displayed read-only when the official snapshot cannot write them.
- Live TV info/tuner hosts, sync/conversion jobs and image URLs.
- Permission-denied and empty-response handling with honest messages.

**Dependencies**

- `ServerAdministrationService`, generated `*ServiceApi` classes,
  `Connection.IsAdministrator`, `AppLogger.Redact`.

**Implementation requirements**

- [x] Implement the full read surface and the supported mutations listed above.
- [x] Surface 401/403 as permission errors rather than generic failures.
- [ ] Provide a real Premiere status only if an official API becomes available;
      until then keep the explicit "not reported" message and remove the
      permanently placeholder `PremiereStatus` field or populate it honestly.
- [ ] Add mutation tests against a disposable test server (create/delete user,
      add/remove library, start/stop task, save server name).
- [ ] Use `ExecuteAsync` consistently (including `GetDashboardAsync`) and
      forward cancellation tokens where the generated API permits.
- [ ] Remove the unused `refresh` parameter/dead `RequireUser()` helper or wire
      them up.

Key files: `Services/ServerAdministrationService.cs`,
`ViewModels/SettingsViewModels.cs`, `Views/SettingsView.xaml`.

---

## 11. UI/UX improvements

**Purpose.** Make navigation fast, information readable, and failures
understandable without hiding the truth about the server state.

**Expected functionality**

- Left sidebar with Browse/Settings groups, active-page highlight, status and
  disconnect control.
- Cached views for instant navigation and preserved scroll state.
- Optional 180 ms page transitions, light/dark/system themes, poster sizing,
  grid density and metadata visibility.
- Toast notifications gated by notification preferences.
- Context menus for text, profiles, connection info, media, info rows and logs,
  with copy actions that never copy secrets.
- Keyboard shortcuts with parsed modifiers.
- Clear empty states, loading states and error messages.

**Dependencies**

- `MainViewModel`, `App.xaml.cs`, `Shared.xaml`, `DarkTheme.xaml`,
  `LightTheme.xaml`, `ContextMenuBehavior`, `CopyPayload`, `Converters`.

**Implementation requirements**

- [x] Navigation, themes, cached views, toasts and context menus are in place.
- [ ] Verify light theme and system theme on Windows with real rendering.
- [ ] Add true focus handling for search and a loading indicator for details.
- [ ] Replace hardcoded fallback strings and fix encoding artifacts.
- [ ] Add accessibility review (keyboard focus order, contrast, labels).

Key files: `MainWindow.xaml`, `App.xaml.cs`, `ViewModels/AppViewModels.cs`,
`Views/Shared.xaml`, `Themes/*.xaml`, `Services/ContextMenuBehavior.cs`.

---

## 12. Security

**Purpose.** Never expose credentials, and make secret handling explicit and
auditable.

**Expected functionality**

- API keys, passwords and access tokens live only in a DPAPI-encrypted,
  per-user `secrets.dat`, keyed by profile id.
- Non-secret identity fields live in `settings.json`; secrets never do — with
  the exception of the VLC HTTP password that must be moved into the secret
  store.
- Log entries are redacted before being written; URLs and clipboard payloads
  never contain tokens.
- Offline servers are not reported as invalid credentials.
- Administrator-only operations report permission errors from Emby.

**Dependencies**

- `SettingsManager`, `ProtectedData` (CurrentUser scope), `AppLogger`,
  `CopyPayload`, `ServerAdministrationService`.

**Implementation requirements**

- [x] DPAPI secret store, redaction, credential-free copy payloads and URL
      token hygiene are implemented.
- [ ] Move `PlayerSettings.VlcHttpPassword` into `secrets.dat`.
- [ ] Expand redaction to short and non-alphanumeric tokens (current regex
      requires 20+ alphanumeric characters).
- [ ] Surface persistence/encryption failures instead of silently discarding
      credentials; use atomic writes and avoid wiping all secrets on a single
      decrypt failure.
- [ ] Add an automated secret-leak scan over logs, clipboard payloads and URLs.

Key files: `Services/SettingsManager.cs`, `Services/AppLogger.cs`,
`Services/CopyPayload.cs`, `Models/Settings.cs`.

---

## 13. Testing and debugging

**Purpose.** Prove behavior with reproducible checks against real source and a
real server where available; keep diagnostics visible in the running app.

**Expected functionality**

- STA test host covering copy payloads, URL normalization, settings persistence,
  profile isolation, session restore, context menus, XAML wiring and view smoke
  tests.
- A local protocol stub for auth/error classification, clearly labeled as not
  a live-server substitute.
- Optional live-server read-only pipeline checks via saved profile or supplied
  credentials, plus opt-in playback reporting.
- Diagnostics view showing redacted log entries; Debug and Release outputs kept
  in separate folders with their own build/launch logs.

**Dependencies**

- `tests/EmbyLauncher.Tests`, `AppLogger`, `Start Emby Client DEV.bat`, live
  server on `EMBY_TEST_URL` (default `http://localhost:8096`).

**Implementation requirements**

- [x] Build with zero warnings/errors and run the test host.
- [ ] Replace the two unconditional `Check(..., true, ...)` assertions
      (artwork request, playback reporting) with real verifications.
- [ ] Remove or strengthen brittle XAML regex checks and weak `is not null`
      live assertions.
- [ ] Add SKIP lines for conditional live checks that currently disappear.
- [ ] Add an outer exception guard so one failing live call cannot abort the
      whole run without a RESULT line.
- [ ] Add tests for mutating admin methods and for actual player launch.
- [ ] Record every run (configuration, pass/fail counts, skipped groups) in
      `Progess.md`.

Key files: `tests/EmbyLauncher.Tests/Program.cs`, `Views/DiagnosticsView.xaml`,
`Services/AppLogger.cs`, `Start Emby Client DEV.bat`, `artifacts/debug/logs/`.

---

## 14. Future planned features

These are ideas beyond the current implementation. They must be planned,
documented and approved here before implementation; do not add them silently.

- Emby Connect / hosted sign-in and link-code flows (the vendored client
  contains `ConnectServiceApi`, but the launcher does not use it).
- Simultaneous multi-server connections and a unified global search.
- Offline mode with explicit, user-managed local caching (never fake availability).
- Full subtitle styling/rendering applied to external players where supported.
- Notification center and desktop toast notifications; system tray/minimize behavior.
- Full localization of UI strings (culture is currently set, but strings are
  not translated).
- Playlist, queue and next-episode automation with remote control commands.
- Live TV guide and recording management UI.
- Plugin/extension discovery and metadata provider management.
- Automatic update checks, release-channel selection and signed installers.
- Cross-platform support would require replacing WPF and DPAPI; it is not
  planned for the current Windows-only `net8.0-windows` target.

---

## 15. Implemented media experience architecture (as built 2026-12-20)

This section records the architecture that was actually selected and built for
the overhaul. It complements the original roadmap above; `Progess.md` holds
the verification evidence.

**Selected engine:** LibVLCSharp 3.10.2 with native `VideoLAN.LibVLC.Windows`
3.0.24, hosted in WPF through `LibVLCSharp.WPF`. One engine is chosen rather
than competing video engines because it covers direct play, direct streaming,
transcodes, HTTP streams, broad codec support, subtitles and audio tracks in a
single maintained binding. External players remain an opt-in setting.

**Layers (separated as required):**

| Layer | Component | Responsibility |
| --- | --- | --- |
| Source resolution | `MediaSourceResolver` | Real Emby `MediaSources`, URL/auth, play method, track metadata |
| Negotiation | `PlaybackPreferences`, resolver `forceTranscode` | Direct play/stream vs transcode |
| Video engine | `LibVlcEngine` (video) | Rendering, transport, tracks, fullscreen host |
| Audio engine | `LibVlcEngine` (audioOnly) | Music playback, `--no-video` |
| Session | `PlaybackSessionManager` | Emby start/progress/pause/stop, one report per stop |
| Routing | `PlaybackEngineRouter`, `AppPlaybackFacade` | One active engine; rebinding per connected profile |
| UI | `VideoPlayerView`, `AudioPlayerView`, `MiniPlayerView` | Controls, queue, keyboard, auto-hide |

**Performance target:** parallel home queries with TTL/in-flight dedupe,
virtualized and recycled poster lists, capped/evicted image cache, visible
placeholders, cancellation and disposal of players/sockets/HTTP clients.

**Settings added:** internal video/audio selection, default volume, shuffle,
repeat, continuation during navigation, mini-player, hardware acceleration,
internal audio/subtitle language, player control info, image concurrency,
cache size, artwork widths, home cache TTL, library page size and background
refresh. Every value is persisted in `settings.json` and applied.

**Verification target:** Debug build, 119 baseline checks, 125 checks with the
internal-playback flag (live stream opened, position advanced, Emby session
start/progress/stop verified), clean Debug EXE startup with engines registered.

Remaining per `Progess.md`: GUI clicking of every player control, aspect-ratio
presets, legacy external-player fidelity, admin mutation tests, Release run.

---

## Maintenance

Planned changes must keep this file, `Progess.md` and `Instruction.md`
synchronized. When a requirement is completed, move its status evidence into
`Progess.md`; when a feature is removed or deferred, record the reason here and
in `Progess.md` rather than deleting it silently.
