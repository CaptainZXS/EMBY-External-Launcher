# Migration — Implementation Roadmap

Sequencing follows the task brief: **stability → authentication/connections → API/data retrieval →
homepage → libraries → media details → video playback → audio playback → settings → performance →
UI polish**. Each phase lists concrete work in the current repo, prerequisites, and exit
criteria. No phase has been implemented by this research task.

> Gate: before starting any phase, follow `Planned Features/Instruction.md` (read README + all
> three Planned Features docs, inspect source, update `Progess.md` after the work). Do not
> implement a phase partially and mark it done; use `Progess.md` status rules.

## Phase 0 — Stabilisation & test truth (prerequisite for all phases)

| Task | Files | Notes |
| --- | --- | --- |
| Replace unconditional `Check(..., true, ...)` tests with real assertions or explicit SKIP; strengthen weak live assertions; add SKIP lines; outer exception guard printing RESULT | `tests/EmbyLauncher.Tests/Program.cs` | `Progess.md` B/E.6 |
| Fix mojibake in `AppViewModels.cs` (confirmed: `Connectingâ€¦`, `âœ“`, `â€¢` etc.); audit other files by reading as UTF-8 (PowerShell Get-Content may mislead) | `AppViewModels.cs`, other view models/XAML if confirmed | grep UTF-8 files for mojibake byte patterns (`â€`, `Ã`, `Â·`) and `U+FFFD`; add scan test on user-facing strings |
| Move `VlcHttpPassword` into DPAPI bundle; migrate existing plaintext | `Models/Settings.cs`, `SettingsManager.cs`, `Players/VlcAdapter.cs`, Setup/Settings UI | secret scan test |
| Atomic + locked settings/secrets writes; isolate per-profile decrypt failures; surface save failures | `SettingsManager.cs` + callers | simulate failures in tests |
| Widen `AppLogger` redaction (short tokens, `api_key=`, authorization headers, query params) | `AppLogger.cs`, `CopyPayload.cs` | add secret-marker log scan test |
| `WebSocketManager.Dispose` full teardown; `PlaybackManager.Dispose` awaits stop; dispose HTTP clients/processes | `WebSocketManager.cs`, `PlaybackManager.cs`, `Players/*` | leak-focused tests/manual |
| Single-instance mutex (optional, reference parity) + window placement persistence | `App.xaml.cs`, `MainWindow.xaml.cs`, `SettingsManager` | low risk |
| Run Debug build + full test host (both default and saved-profile modes) and record counts | `Progess.md` | must be green before Phase 1 |

**Exit:** zero warnings/errors; all existing tests truthful and passing; no secret in logs/JSON;
Phase 1 can start.

## Phase 1 — Authentication & connections parity

| Task | Files | Depends |
| --- | --- | --- |
| `ServerDiscoveryService` UDP 7359 (injectable endpoint; timeout; parse; de-dupe) + tests with local UDP stub | new `Core/Services/ServerDiscoveryService.cs`, tests | Phase 0 |
| `EmbyApiClient.ProbeServerAsync` via `GetSystemInfoPublic` | `EmbyApiClient.cs` | — |
| Setup UI: "Find servers", discovered list, probe → fill/connect, busy/empty states | `SetupViewModel`/`SetupView.xaml` | discovery + probe |
| Subscribe `WebSocketManager.AccessDenied` → re-auth state; UI-thread marshal `StateChanged`; map `Forbidden` properly | `ConnectionManager.cs`, `WebSocketManager.cs` | — |
| Fix failed user lookup invalidation; duplicate-profile connect validates secret; background REST revalidation with backoff | `EmbyApiClient.ResolveUserAsync`, `ConnectionManager.cs` | — |
| WebSocket backoff/heartbeat/frame limit/teardown | `WebSocketManager.cs` | — |
| Tests: stub auth cases, discovery, WS 401, user resolution matrix, restore/reconnect; live read-only saved-profile | tests | all above |

**Exit:** requirements in `Pages/Connections/*` and `Pages/Startup/*` blueprints pass tests;
`Progess.md` A.3/A.4 updated; no regression.

## Phase 2 — API/data retrieval foundation

| Task | Files | Notes |
| --- | --- | --- |
| Add `EmbyApiClient` wrappers: HomeSections, HomeSectionItems, NextUp, Upcoming, MovieRecommendations, Similar, Intros, LocalTrailers, SpecialFeatures, CriticReviews, ThemeMedia, AdditionalParts, Ancestors, Artists/AlbumArtists, MusicGenres, InstantMix, PlaybackInfo POST, UserSettings read/partial save, public users probe | `EmbyApiClient.cs` (+ local DTOs in `Models/Dtos.cs` when generated DTO lacks fields) | verify exact paths against generated `Api/*.cs` first; raw requests documented with reason |
| Extend `ItemQuery`/`GetItemsAsync` to pass all needed query fields to generated `ItemsServiceApi` | `EmbyApiClient.cs` | unit test parameter mapping |
| Add `PlaySessionId` to `PlaybackSource`; resolver calls `GetPostedPlaybackInfoAsync` and falls back safely | `MediaSourceResolver.cs`, `PlaybackModels.cs` | unit tests |
| Add protocol-stub tests per wrapper + live read-only probe script for new read endpoints | tests | record verified/unverified endpoints |

**Exit:** each new wrapper tested; live read-only checks pass where a test account is available;
no invented endpoints (update `Backend/API-Endpoint-Inventory.md` with verified literals).

## Phase 3 — Homepage parity

| Task | Files |
| --- | --- |
| Server home sections fast path with fallback to existing queries; map sections to `HomeSection`; keep local `HomeScreenSettings` filter/order/hidden libraries | `DashboardViewModel`, `CatalogViewModels.cs`, `HomeScreenSettings` |
| Add Next Up row, spotlight/hero from server spotlight item (reuse hero UI), optional Continue Listening | `DashboardViewModel`, `DashboardView.xaml` |
| Loading/refresh indicators, retry button, non-destructive error banner, explicit empty-state copy | `DashboardView.xaml`, `DashboardViewModel` |
| Rename/decide "Recently Watched"/"Recommended"; wire `ShowNextUp`, ensure toggles/order apply without restart | `Models/Settings.cs`, `SettingsViewModel`, `DashboardViewModel` |
| Tests: request-count/query test (stub), fallback test, TTL/in-flight, tile commands, empty/error states | tests |

**Exit:** Home pulls `HomeSections` on supported servers with no whole-library query; all
`Pages/Home/*` blueprint acceptance checks pass; existing 119/125 test baseline maintained.

## Phase 4 — Libraries, search, playlists

| Task | Files |
| --- | --- |
| Fix sort change immediate reload; persist grid/list to `DisplaySettings.ListViewByDefault`; enable list recycling | `LibraryViewModel`, `LibraryView.xaml`, `SettingsViewModel` Display |
| Type-specific templates: Movies cards, Series→Seasons→Episodes grouping, Music tabs (artists/albums/songs/genres/playlists), folders | `LibraryViewModel`, new templates in `LibraryView.xaml`/`Shared.xaml`, `CatalogViewModels.cs` |
| Ancestors breadcrumbs; Go to Series/Season/Album/Artist; multi-select optional | `EmbyApiClient.GetAncestorsAsync`, `LibraryViewModel`, `DetailsViewModel` |
| Search: sectioned results/Top Results + type sections (or filters), 2-char hint, no-results, debounce/cancel, `ItemTypes`, recently searched (if verified), Focus search flow | `SearchViewModel`, `SearchView.xaml`, `ShortcutService`/`MainViewModel` |
| Playlists: list, details, create/add/remove/move, play queue (audio + video sequential) | new `PlaylistViewModel`/views or extend Library; `EmbyApiClient` wrappers; `AudioPlayerViewModel`/`PlaybackManager` |
| Item context menu builder (Play, Play from beginning, Play next/Add to queue, Favorite, Watched, Go to Series/Album/Artist, Copy info, Add to playlist, admin actions gated) | `ContextMenuBehavior`/new builder, tiles, `MainViewModel` |
| Tests per feature (unit/VM/UI smoke/stub) | tests |

**Exit:** `Pages/Libraries/*` and `Pages/Search/*` blueprints pass; library mobile-style card/list
polish done; no regressions.

## Phase 5 — Media details parity

| Task | Files |
| --- | --- |
| Await details load, add loading indicator, refresh Title/Subtitle from full item; handle 404 gracefully | `DetailsViewModel`, `DetailsView.xaml` |
| Type-aware templates (Movie/Series/Season/Episode/Artist/Album/Audio/Playlist); season selector/episode rows; Next Up/Play button logic; Go to Series | `DetailsViewModel`, `DetailsView.xaml`, `CatalogViewModels.cs` |
| Related content: More Like This, Special Features, Local Trailers, Chapters, Critic Reviews (optional), Theme media (defer if unused) | `DetailsViewModel`, `EmbyApiClient` wrappers |
| Artwork: fallback chain (own → parent/series), logo-as-title option (if added), backdrop quality; lazy loading | `ImageCache`, tiles/details templates |
| Profile avatar upload/delete/name; avatar via ImageCache; optional password dialog | Settings Profile section, `EmbyApiClient`, `ServerAdministrationService` |
| Tests: fixture mapping, state loading/error, actions, related rows, external link validation (if added) | tests |

**Exit:** every `Pages/Media-Details/*` blueprint acceptance passes; no fire-and-forget UI work.

## Phase 6 — Video playback parity

| Task | Files |
| --- | --- |
| PlaybackInfo negotiation + DeviceProfile for LibVLC + local-file direct play when mapped; PlaySessionId propagation | `MediaSourceResolver`, `EmbyApiClient`, `PlaybackModels`, `PlaybackManager` |
| Playback reporting semantics (throttle 10 s/5 s, immediate pause/unpause events, stop once, method/tracks fields, resume rewind/skip lengths) | `PlaybackSessionManager`, `PlaybackPreferences` |
| Subtitle/audio track selection: TrackSelector with modes/languages/forced/source preference, external subtitle loading in LibVLC, subtitle delay, styling where LibVLC supports + honest UI notes | `MediaSourceResolver`/new `TrackSelector`, `LibVlcEngine`, `VideoPlayerViewModel` |
| Player features: Up Next overlay + auto-play next episode, chapters, speed 0.5–2×, aspect auto/cover/fill, playback info panel | `VideoPlayerViewModel`, `VideoPlayerView.xaml(.cs)`, `IPlaybackEngine`/`LibVlcEngine`, `PlaybackManager` (next episode provider) |
| Remote control: full Playstate commands + GeneralCommand volume/mute + repeat/shuffle/rate/next/previous where verified; `RemoteControlEnabled` respected; Play fields honored | `PlaybackManager`, `WebSocketManager`/`Dtos` |
| Tests: fake engine/API recorder, PlaybackInfo mapping, report semantics, command coverage; live internal playback test | tests |
| Manual GUI checklist (recorded in `Progess.md`) | manual |

**Exit:** `Pages/Playback/Video-Player.md`, `Playback-Controls.md`,
`Subtitles-and-Audio-Tracks.md`, `Playback-Session.md`, `Emby-Progress-Synchronization.md`
acceptance items pass; live internal playback test passes; GUI checklist executed.

## Phase 7 — Audio playback parity

| Task | Files |
| --- | --- |
| Queue editing (play next, add to queue, remove, move), shuffle restore order, repeat cycling, Play All/Shuffle All | `AudioPlayerViewModel`, `AudioPlayerView.xaml`, `MainViewModel` |
| Wire quality prefs (`PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`) into source/track selection; default volume application | `MediaSourceResolver`, `LibVlcEngine`, `Settings` |
| Instant Mix/radio; now-playing layout parity; mini-player polish | `AudioPlayerViewModel`, `AudioPlayerView.xaml`, `MiniPlayerView.xaml`, `EmbyApiClient.GetInstantMixAsync` |
| Remote playstate/next/previous for audio; sleep timer if product wants | `PlaybackManager`, `AudioPlayerViewModel` |
| Tests: queue/repeat/shuffle state machine, track selection, mini-player continuation, command coverage | tests |

**Exit:** `Pages/Playback/Audio-Player.md` blueprint acceptance passes; no regression to video.

## Phase 8 — Settings parity

| Task | Files |
| --- | --- |
| Consume all persisted-but-unused fields; remove or hide dead controls (no dead settings) | `SettingsViewModels.cs`, `Models/Settings.cs`, views |
| Live apply theme/poster width/metadata/density/animations; live theme switching; light/system rendering verified | `App.xaml.cs`, themes, SettingsVM |
| Fix Focus search + Play/Pause shortcuts; shortcut validation/conflict warnings; hardware keys optional | `ShortcutService.cs`, `MainViewModel`, views |
| Align settings groups/labels with reference; add access gating for server group; `start` preselect; Settings dialogs (confirm/alert); `ConfirmBeforeExit` | `SettingsViewModels.cs`, `SettingsView.xaml`, new `DialogService`, `MainWindow` |
| User preferences: subtitle mode/style/offset, resume rewind/skip lengths, audio language/play default/remember tracks, Up Next/auto-next, rating at start, show subtitle on skip-back | `Models/Settings.cs`, `SettingsView.xaml`, playback code |
| Optional server-synced user preferences via verified `usersettings/{userId}` API (local mirror fallback) | `EmbyApiClient`, `SettingsManager`, `SettingsViewModel` |
| Notifications: gate toasts by prefs; implement or remove DesktopNotifications; server notifications deferred | `MainViewModel`, `Settings` |
| Server admin: Phase 0 cleanups in `ServerAdministrationService`; mutation tests on disposable server; optional API keys/devices/plugins/release notes only with verified APIs | `ServerAdministrationService.cs`, tests |
| Localisation note: language setting switches culture; UI strings remain untranslated (future) | — |

**Exit:** `Pages/Settings/*`, `Pages/Other/*`, `Server-Administration` acceptance pass; every
displayed setting affects behavior or is explicitly read-only/disabled with reason.

## Phase 9 — Performance & caching

- Lazy image loading in virtualized lists; verify recycled containers don't request images
  repeatedly; bounded concurrency honored.
- Image cache: TTL/LRU cleanup, memory LRU, width buckets, user avatar caching; tests for size
  cap, dedupe, eviction and no token logging.
- Cancellation tokens through page loads and background refresh; ensure in-flight dedupe keeps
  working; no duplicate Home loads (regression test).
- Split huge `SettingsView.xaml`/DataTemplates where it improves load time (careful: avoid
  breaking settings tests).
- Measure: request counts, timings via `Stopwatch` debug logs (no PII), verify no UI-thread
  blocking on network (`await` everywhere).

**Exit:** performance acceptance items in `08-Performance-and-Caching.md` pass; request-count
tests green.

## Phase 10 — UI polish & accessibility

- Apply design tokens (`04-Design-System.md`, `UI-Reference/Design-Tokens.md`) to `DarkTheme.xaml`,
  `LightTheme.xaml`, `Shared.xaml`; consistent card/pill/input/dialog/focus styles across pages.
- Fix all mojibake; consistent typography; truncation/ellipsis; high DPI; 1280×720 & 1920×1080.
- Focus order, keyboard reachability, access keys, AutomationProperties, contrast checks;
  light/system theme manual verification; animations disabled mode.
- Update docs and `Progess.md`; final full test runs (Debug + opt-in playback) and Release build
  check when release is prepared.

**Exit:** full acceptance test matrix executed; final report recorded in `Progess.md`.

## Explicitly deferred (not in this roadmap unless approved)

Emby Connect, Live TV guide/recordings (beyond read-only info), Sync/Downloads, Camera Upload,
Plugins/API Keys/Devices admin pages (optional later), Metadata Manager, Emby Premiere status,
DirectShow/MadVR/mpv/CEC/refresh-rate/OS-power integration, cross-platform, offline library
caching, full localization.
