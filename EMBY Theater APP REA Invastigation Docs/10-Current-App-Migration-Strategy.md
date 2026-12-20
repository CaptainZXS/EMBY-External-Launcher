# 10 — Current-App Migration Strategy

This is the bridge between the reference research and actual development. It was written without
changing any application code. Status references point to `Planned Features/Progess.md`; roadmap
and file names point to `src/`. Priority order follows the task brief: stability → auth/connections
→ API/data retrieval → homepage → libraries → media details → video playback → audio playback →
settings → performance → UI polish.

## 1. Target architecture decision

**Keep Emby External Launcher a native WPF .NET 8 application.** Do not embed Electron, the hosted
web client, a WebView2 wrapper of tv.emby.media, or the hosted app's code/assets.

Why (evidence-backed):

- The reference UI is a remote, unpinned web app (`main.js` hardcodes `https://tv.emby.media`;
  version observed today is 26.0.58 while the shell targets Electron ^9.4 and the bundled runtime
  is 8.5.2). Runtime launch with the bundled runtime stalled in the service worker until a
  research-only DevTools workaround. This is not a reliable product foundation. `[SRC-ELEC]` `[RUNTIME]`
- The Electron shell's security profile (`webSecurity:false`, `allowRunningInsecureContent:true`,
  `no-sandbox`, remote code) conflicts with the launcher's existing DPAPI/redaction posture.
- The launcher already has working native equivalents: official C# Emby client, LibVLC internal
  video/audio engine, image cache, settings center, playback session reporting, WebSocket commands.
- Licensing: reference repos are GPL-2.0 (one package.json says MIT); the web client is Emby
  proprietary/branded code. Behavioral reimplementation avoids both problems.

**What "parity" means here:** reproduce the *user experience and capabilities* documented in
`Pages/**` using WPF controls and the launcher's services. Where the reference has
Electron/Windows-host-only features (CEC, refresh-rate switching, OS shutdown, transparent
frameless shell, mpv vo/hwdec tuning, remote service worker), record them as out of scope unless
explicitly approved.

## 2. Current launcher map (what exists and where)

| Area | Current implementation (`src/`) | Maturity (per source + `Progess.md`) |
| --- | --- | --- |
| Composition root & startup | `EmbyLauncher.App/App.xaml(.cs)` — creates logger, settings, connection, 9 cached views, `MainViewModel`; restores session; applies culture/theme/appearance | Works; some persisted settings not consumed at runtime (B) |
| Shell/navigation | `MainWindow.xaml(.cs)`, `ViewModels/AppViewModels.cs` (`MainViewModel`, `AppPage`, `Navigate`) | Verified; duplicate home load fixed in G; mojibake strings remain in `AppViewModels.cs` (confirmed; audit other files as UTF-8 before editing) |
| Setup/connections | `Views/SetupView.xaml(.cs)`, `SetupViewModel`, `Services/ConnectionManager.cs`, `Services/EmbyApiClient.cs` | Verified auth/restore; gaps: no LAN discovery, no Emby Connect, WS AccessDenied not wired, background revalidation missing |
| API transport | `Services/EmbyApiClient.cs` over vendored `src/Emby.ApiClient`; `WebSocketManager.cs`; `ServerAdministrationService.cs` | Verified read-only live; a few raw endpoints (`/Sessions`, images, media URLs, subtitles) |
| Authentication | `EmbyApiClient` authenticators; `AuthenticationResults.cs`; `SetupViewModel` | Verified; identity rule implemented |
| Home | `CatalogViewModels.cs` `DashboardViewModel`; `Views/DashboardView.xaml` | Verified 5 sections, hero, caches; server home-sections API not used; loading/refresh UX partial |
| Libraries | `CatalogViewModels.cs` `LibraryViewModel`; `Views/LibraryView.xaml`; `Views/Shared.xaml` | Verified; sort change doesn't reload (B); list/grid not persisted |
| Search | `SearchViewModel`; `Views/SearchView.xaml` | Verified |
| Details | `DetailsViewModel`; `Views/DetailsView.xaml` | Verified metadata; fire-and-forget load, no loading state (B) |
| Playback core | `Services/PlaybackModels.cs`, `MediaSourceResolver.cs`, `PlaybackSessionManager.cs`, `PlaybackManager.cs`, `Services/MediaResolver.cs` | Verified internal engine + live sync; gaps in B (PlayMethod edge cases, remote Play fields, etc.) |
| Internal engine | `App/Services/Internal/LibVlcEngine.cs`, `PlaybackEngineRouter.cs`, `AppPlaybackFacade.cs` | Verified live stream start/advance/stop |
| Video UI | `Views/VideoPlayerView.xaml(.cs)`, `PlayerViewModels.cs` `VideoPlayerViewModel` | Verified; GUI clicking/fullscreen/aspect presets not manually exercised |
| Audio UI | `Views/AudioPlayerView.xaml(.cs)`, `Views/MiniPlayerView.xaml(.cs)`, `AudioPlayerViewModel` | Verified |
| External players | `Core/Players/*`, `PlayersViewModel`, `Views/PlayersView.xaml` | Works for local files; MPC-HC absent on this machine; listed gaps in B |
| Settings | `SettingsViewModels.cs` (`SettingsViewModel`, 21 sections), `Views/SettingsView.xaml` | Verified save/load/local apply; many unused fields & non-live theme application (B) |
| Server admin | `ServerAdministrationService.cs`, `SettingsViewModel` server sections, `ServerView.xaml` | Read-only verified; mutations untested |
| Images | `Services/ImageCache.cs`, `EmbyApiClient.GetImageBytesAsync` | Verified cache/dedupe; lazy loading missing |
| Observability | `Services/AppLogger.cs`, `Views/DiagnosticsView.xaml`, `ContextMenuBehavior` | Verified redaction/diagnostics |
| Tests | `tests/EmbyLauncher.Tests/Program.cs` (59 KB) | 119/125 checks pass per G.6; two always-true checks, weak live assertions |

## 3. Workstreams and sequencing

The phases below are ordered by dependency and risk. Each phase has a detailed file in
`Migration/Implementation-Roadmap.md`. **No phase is authorized to start by this document alone**;
this is the blueprint requested by the task.

### Phase 0 — Stabilisation prerequisites (no user-visible redesign)

- Fix the truth/fidelity issues already recorded in `Progess.md` B: test harness hygiene (remove
  two hardcoded `true` checks, strengthen live assertions, add SKIP lines and outer exception
  guard), mojibake in `AppViewModels.cs` (confirmed; check other files as UTF-8 before editing), `VlcHttpPassword` into DPAPI
  store, atomic settings writes.
- Dispose gaps: `WebSocketManager.Dispose` full teardown, `PlaybackManager.Dispose` await stop.
- Single-instance guard (reference: WinForms global mutex `EmbyTheater`; apply equivalent named
  mutex in `App.xaml.cs` if desired).
- Window placement persistence (reference: `windowstate.json`).
- **Exit criteria:** current checks pass + new baseline tests; no functional regressions.

### Phase 1 — Authentication & connections parity

Files: `Services/ConnectionManager.cs`, `Services/EmbyApiClient.cs`, `Services/WebSocketManager.cs`,
`ViewModels/AppViewModels.cs` (`SetupViewModel`), `Views/SetupView.xaml(.cs)`.

- LAN discovery service (UDP 7359, `"who is EmbyServer?"`) surfaced in Setup ("Find servers").
- Subscribe `WebSocketManager.AccessDenied` → session-expired state; background REST
  revalidation with backoff; duplicate-profile connect validates supplied secret.
- Align status messaging and restore flow with `Pages/Startup/*` and
  `Pages/Connections/*`; keep per-profile DPAPI secrets.
- Multi-user selection UX (already partially present) fully covered by tests.
- Defer Emby Connect unless approved (`Planned Implementation.md` §14).

### Phase 2 — API & data retrieval

Files: `Services/EmbyApiClient.cs`, `Models/Dtos.cs` if local DTOs needed, tests.

- Add evidence-backed endpoints needed for parity: `GetHomeSectionsAsync`,
  `GetHomeSectionItemsAsync`, `GetMovieRecommendationsAsync`, `GetIntrosAsync`,
  `GetThemeMediaAsync`, `GetSimilarAsync`, `GetLocalTrailersAsync`, `GetSpecialFeaturesAsync`,
  `GetCriticsReviewsAsync`, `GetAdditionalPartsAsync`, `GetUserSettingsAsync` /
  `SaveUserSettingsPartialAsync` (or `DisplayPreferences` equivalents matching the server
  version), `GetItemsByIdAncestorsAsync` (breadcrumbs), `GetPlaylist*Async` as needed for
  playlists, `GetUsersPublicAsync` for discovery/login (already via generated API?).
- Ensure PlaybackInfo POST (`GetPostedPlaybackInfo` via generated service) is used by
  `MediaSourceResolver`; record `PlaySessionId`.
- Accept `CancellationToken` end-to-end; map 401/403/offline consistently.
- Do not invent fields: use generated DTO properties and tolerant JSON handling.

### Phase 3 — Homepage parity

Files: `CatalogViewModels.cs` (`DashboardViewModel`, `HomeSection`, `ItemTile`),
`Views/DashboardView.xaml`, `Models/Settings.cs` (`HomeScreenSettings`), `Theater`.

- Integrate server home sections fast path with fallback to current queries; keep local
  visibility/order/limit preferences; add `NextUp` and other server section types where present.
- Hero/spotlight uses spotlight section data (currently hero from resume/recent).
- Add loading skeletons, refresh indicator, retry actions, empty-state text.
- Replace "Recently Watched" naming decision (`Progess.md` B) or rename to match real query.
- Ensure home fetch count: 1 user + N section requests, no whole-library query.

### Phase 4 — Libraries, search, and playlists

- Fix sort reload, persist grid/list, add view toggle parity; list row template.
- Library type-specific layouts: Movies, Shows → Seasons → Episodes, Music Artists → Albums →
  Tracks, Folders. Use `Pages/Libraries/*` as spec.
- Add breadcrumbs and ancestors API; keep paging 60.
- Add context menu parity for items (Play, Play from beginning, Favorite, Mark played/unplayed,
  Go to series/album, Copy info).
- Optional: Playlists list/detail/add-to-playlist; collections.
- Search: keep server-side search; align type filters (Movie, Series, Episode, MusicAlbum,
  MusicArtist, Audio, Person, Playlist, etc.) and empty/error states.

### Phase 5 — Media details parity

Files: `DetailsViewModel`, `Views/DetailsView.xaml`, `CatalogViewModels`.

- Add loading/error states and title refresh from full item (Progess B).
- Add More Like This (`/Similar`), Special Features, Local Trailers, theme media, critic
  reviews, additional parts (if any), external provider links (IDs only; open via shell if
  allowed).
- Season/episode and album/track navigation polish; next-up indicator.
- Artwork: logos/backdrops/thumbs; image lazy-loading.

### Phase 6 — Video playback parity

Files: `Core/Services/MediaSourceResolver.cs`, `PlaybackSessionManager.cs`, `PlaybackManager.cs`,
`App/Services/Internal/LibVlcEngine.cs`, `ViewModels/PlayerViewModels.cs`,
`Views/VideoPlayerView.xaml(.cs)`.

- PlaybackInfo negotiation + DirectPlay/DirectStream/Transcode selection with real DeviceProfile
  for LibVLC; local mapped file direct play when reachable.
- Player features: aspect presets (auto/cover/fill), playback rate, subtitle delay/offset,
  chapters (if LibVLC exposes), Up Next/next episode queue, playback info panel; keep keyboard
  controls.
- Progress reporting semantics: `EventName` pause/unpause; 10 s timeupdate throttle; stop once
  on natural end/close/stop.
- Remote control: full `Play`, `Playstate`, `GeneralCommand` coverage; repeat/shuffle/rate next/
  previous; session capabilities.
- Subtitle styling: apply `SubtitlePreferences` to LibVLC (font size/color/background if
  supported) or document the limitation honestly.

### Phase 7 — Audio playback parity

- Apply subtitle settings n/a; audio engine: keep LibVLC audio-only; queue next/previous,
  shuffle/repeat modes, mini-player continuation across pages, now-playing view layout parity.
- Add instant mix/play queue parity where server supports (`InstantMix`), album play-all
  (already partly via "♫ Play all" in library per `Progess.md` G.5).
- Ensure `Play`/`Playstate` remote commands work for audio too.

### Phase 8 — Settings parity

Files: `SettingsViewModels.cs`, `Views/SettingsView.xaml`, `Models/Settings.cs`,
`App.xaml.cs` (theme/culture application).

- Consume all persisted-but-unused fields listed in `Progess.md` B.
- Live-apply theme/poster/metadata changes; persist grid/list; keyboard shortcut focus search
  and global play/pause decision; notifications desktop/tray.
- Settings sections mapping: App (General, Playback, Keyboard & Remote), User (Display,
  Home Screen, Playback, Subtitles, Profile, Notifications), Server admin.
- Add per-user server settings where appropriate (user settings endpoint); keep local vs
  server clear.
- Subtitle mode (Default/Smart/OnlyForced/HearingImpaired/Always/None), resume rewind, skip
  lengths, audio language, clear saved track selections.
- Profile: change display name (exists), avatar upload/delete/password (new, generated APIs).
- Server admin: populate missing honest states; tests for mutations on disposable server.

### Phase 9 — Performance and image pipeline

- Lazy image loading in virtualized lists; confirm recycling; measure request counts.
- Server home sections and cancellation; cache TTL/in-flight dedupe per page; evict stale
  image files.
- Lazy section rendering in Settings (split monolithic `SettingsView.xaml` where beneficial).

### Phase 10 — UI polish & accessibility

- Apply design tokens from `04-Design-System.md`/`UI-Reference/Design-Tokens.md`; unify card,
  pill buttons, focus inversion, dialog and toast styles across views; fix mojibake.
- Verify light/system/dark themes and transitions on real display; high DPI; long titles;
  empty/loading/error states everywhere.
- Keyboard/remote focus order, accessible names, contrast.

## 4. Explicit non-goals / deferred items

| Item | Reason |
| --- | --- |
| Electron/WebView/hosted web UI | Remote unpinned code, security, licensing, runtime instability |
| DirectShow / MadVR | No source exists in reference clones |
| mpv native plugin / mpv-exclusive settings | Launcher uses LibVLC; map only applicable prefs |
| HDMI-CEC, refresh-rate switching, OS shutdown/sleep, transparent frameless window | Electron/OS integration not needed for the stated UX; large risk |
| HDMI CEC driver install, VC runtime install, server wizard | Server/installer concerns |
| Emby Premiere status | No verified API in client snapshot (`Progess.md` D.2) |
| Emby Connect | Listed future in `Planned Implementation.md` §14; requires approval |
| Live TV / Sync / Downloads / Plugins / API keys admin | Large surfaces; read-only placeholders or deferred; see `09-Feature-Inventory.md` |
| Server config edits (network/transcoding/database) | Official snapshot read-only (`Progess.md` D.3) |
| Cross-platform | WPF + DPAPI Windows-only by design (`Planned Implementation.md` §14) |

## 5. Risk register

| Risk | Likelihood | Mitigation |
| --- | --- | --- |
| Regression while touching core services | Medium | Phase 0 test harness fixes first; small PR-sized increments; live read-only + stub tests |
| Server version differences (4.10.2/4.10.3 vs newer) | Medium | Use `isMinServerVersion`-style capability checks; fallback to legacy endpoint shape; protocol stub tests |
| Home sections API non-generated in C# snapshot | High (needs raw request) | Add explicit raw request in `EmbyApiClient` (like `/Sessions`) documented as generated-client gap; verify live read-only |
| Token leakage in new endpoints/logs | Medium | Reuse `AppLogger` redaction, `CopyPayload` exclusions; tests for URLs/clipboard/log output |
| Unverified fields/page behaviors copied as fact | Medium | Every doc statement carries evidence tag; implementation starts from `Backend/API-Endpoint-Inventory.md` and verifies live |
| Scope creep into Live TV/Connect/Electron features | High | Non-goals table above; require explicit approval via roadmap update |
| UI polish changing too much at once | Medium | Tokens + component styles first in isolated resources; verify theme smoke tests |
| Existing machine lacks external MPC-HC and manual GUI verification | Medium | Internal LibVLC is primary; manual GUI checklist in `Migration/Acceptance-Tests.md` |

## 6. Definition of done for the migration (overall)

1. All "Verified"/"Hosted" user-facing features in `09-Feature-Inventory.md` sections A–H are
   either implemented in the launcher, or explicitly recorded as deferred with reason in
   `Planned Features/Progess.md` and `Migration/Implementation-Roadmap.md`.
2. Debug build passes; test host passes with strengthened assertions; live read-only checks and
   opt-in internal playback check pass; manual GUI checklist executed at least once.
3. No credentials in logs/clipboard/URLs copied out; DPAPI storage covers all secrets.
4. Documentation remains truthful: update `Progess.md` per §Update rules after each phase, and
   update this research folder only when evidence changes (do not silently rewrite findings).
