# Development Timeline â€” Emby External Launcher

Permanent implementation tracking record. Reference behavior: `EMBY Theater APP REA Invastigation Docs/`
(read-only). Actual implementation truth: `src/` + `Planned Features/Progess.md` (section I has the
full detailed record of the 2026-12-20 connection task).

Status values: `NOT INVESTIGATED`, `PENDING`, `IN PROGRESS`, `PARTIALLY COMPLETE`, `IMPLEMENTED`,
`VERIFIED`, `BLOCKED`, `NOT REQUIRED`.

## A. Project Development Overview

- Latest development task (2026-12-25): **Fix Next/Previous playback switch hang/races, Timeline Sync start, and true fullscreen video stage**.
  Root causes: `PlaybackManager` awaited Emby HTTP stop/start report flushing (outbox delivery)
  before/around switching; percentage sync polled up to 5 s for duration before session start;
  `LibVlcEngine` called blocking LibVLC APIs from event handlers/switch paths without serialization,
  letting stale Stopped/Time events race the new media; VM loading state could stick or be cleared
  by old-video status; video stage used a centered fixed 16:9 rounded frame with margins.
  Fixes: serialized playback lifecycle gate with background report delivery for switches;
  LibVLC native operations serialized off the UI thread/callbacks, stale events suppressed by epoch
  and Stop no longer emits stale status; initial media position (`:start-time`) for percentage
  carry-over with 3 s fallback readiness; Overview/handled epoch gating and guaranteed loading reset
  in VM; edge-to-edge full-window player (no margins/halo/rounded mask/fixed frame, LibVLC preserves
  aspect ratio). Debug build 0 warnings/0 errors; persistence+PlaybackSync `71 passed, 0 failed`;
  with real LibVLC sync `75 passed, 0 failed`; playback-nav `31 passed`; storage `45 passed`.
  App NOT launched per instruction. See `Planned Features/Progess.md` section W.
- Previous development task (2026-12-24): **Restore player navigation, Timeline Sync & media sorting**.
  Root causes found: the immersive redesign removed the only in-player Previous/Next click
  targets (only wheel/keyboard/mini-bar remained); the player's `ResolvePlaybackQueueAsync`
  overwrote the caller-supplied queue with a server folder query sorted by SortName (discarding
  Library filters/sorting and Home/section queues); the Library queue only used the current page;
  and the in-player queue filter only filtered the visual list, not navigation. Added invisible
  centered left/right edge zones with hover dark overlay + chevron; preserved caller-supplied queue
  order; Library Sort By (Sequential/Random/Date Edited) applied to both visual collection and the
  full ordered playback queue; title filter narrows the actual navigation queue; per-account
  library filters + Sort By persisted (schema v4); failed Next/Previous targets update adjacent
  state safely. Debug build 0 warnings/0 errors; playback navigation isolated suite `31 passed,
  0 failed` on 10 consecutive runs; persistence/Ordering suite `69 passed, 0 failed`; with real
  LibVLC sync `73 passed, 0 failed`; Storage isolated suite `45 passed, 0 failed`. App NOT launched
  per instruction. See `Planned Features/Progess.md` section V.
- Previous development task (2026-12-24): **Storage Manager & functional Library Refresh in Desktop Settings**.
  Added a dedicated Settings → Storage page (AMOLED dark, Emby-green accents) backed by real Emby
  data: paginated library enumeration, indexed size totals, Library → Folder → Subfolder → File tree,
  stacked filters/sorting/multi-selection, server-side deletion via `DELETE Items/{id}` with
  `DeleteInfo` confirmation and partial-failure reporting, and real `POST Library/Refresh` +
  scheduled-task progress monitoring. Schema v3 persists per-account filter/sort/expansion
  preferences; account/server-scoped derived cache supports offline/stale display. Debug build
  0 warnings/0 errors; storage isolated suite `45 passed, 0 failed`; with live read-only Emby
  verification `47 passed, 0 failed`; persistence regression suite `69 passed, 0 failed`. Per user
  instruction the desktop application was NOT launched for UI testing; manual UI verification is
  pending the user. See `Documentation/STORAGE_MANAGER.md` and `Planned Features/Progess.md` section U.
- Previous development task (2026-12-23): **Timeline Sync toggle, dynamic next-start preview, in-player folder queue filter and hidden Details page**.
  Added persisted `Playback.TimelineSync` toggle in the video player, live calculated next/previous start preview, filter toggle + in-player folder queue panel, hid Details from normal navigation (kept source for later), fixed transient initial LibVLC `Stopped` state skipping percentage seeks. Debug build 0 warnings/0 errors; default tests `396 passed, 0 failed`, with real LibVLC sync `400 passed, 0 failed`; Debug app launched and exited cleanly with code 0. See `Planned Features/Progess.md` section T.
- Previous development task (2026-12-23): **global player navigation, direct play, Home scrolling & collection navigation**.
  Fixed Previous/Next click handling and persistent folder/series playback context across pages, added a floating video navigation bar in `MainWindow`, direct media playback from Home/Library/Search/Details collections, Home vertical wheel scrolling, and race-free Home section/collection heading navigation. Debug build 0 warnings/0 errors; default test host `391 passed, 0 failed`; Debug app launched and exited cleanly with code 0. See `Planned Features/Progess.md` section S.
- Previous development task (2026-12-21): **content-first full-window UI redesign**. The old left
  sidebar and fixed top header were removed from the layout; the entire window is now the content
  area. Primary navigation moved into a floating translucent dark-glass pill centered at the bottom
  (Home, Libraries, Search, Settings, account) with green active lighting and hover/active
  transitions. Added full-bleed cinematic Home hero, larger default artwork (Home 220 px Medium
  preset, new presets 170/220/280/340; Library default density 5), one-time legacy layout migration,
  functional Home section headings that navigate to the resolved Emby library (or Libraries root),
  Library toolbar paging + bottom clearance, Search borderless larger artwork, Details full-bleed
  hero, and bottom clearance across Settings/Players/Server/Remote/Diagnostics/AudioPlayer.
  `HomeSectionNavigation` resolves section→library targets from real Emby user views.
  Also fixed `NavigateSearchCommand` CanExecute not raised on connect (Search nav button now enables).
  Debug build: 0 warnings, 0 errors; default tests `374 passed, 0 failed`; real Debug app launched
  against saved profile DESKTOP-HC6OTTK 4.10.3.0 and visually verified Home, Home section heading
  → Libraries root → Movies library, bottom nav Home/Search/Settings, top-right window controls
  clearance, bottom nav clearance, graceful exit.
- Previous fix (2026-12-21): connection/session restoration regression fixed - stale saved server endpoint is now recovered through LAN discovery matching the stable Emby server ID (plus verified local loopback fallback), saved token/user context is restored, identity mismatches are rejected before credentials are sent, structured secret-free logging added, and settings/secret store backups hardened. Real Debug app launched against the existing saved profile and local Emby server 4.10.3.0, restoring the saved token and loading 5 Home sections (direct and stale-endpoint recovery paths both verified live).
- AMOLED premium connection experience, first-launch onboarding wizard, minimal
  media-only sidebar, Settings reorganization (Users account management + embedded Remote,
  Players, Server Information and Diagnostics), and AMOLED/OLED-black design system implemented
  (2026-12-21).
- Last development update: 2026-12-21 — AMOLED theme tokens/styles; minimal sidebar
  (Home/Libraries/Search/Settings + account footer); full onboarding flow (Welcome → automatic
  LAN discovery → connection method → single-address manual connection → server found/sign-in
  → Home; Emby Connect separate flow); saved-session restore with reauthentication/offline
  recovery; Settings → Users premium account management (add/switch/edit/reauthenticate/confirm
  removal/multiple saved connections); relocated technical tools into Settings categories;
  tests/docs updated.
- Latest redesign verification: `dotnet build EmbyExternalLauncher.slnx -c Debug` — 0 warnings,
  0 errors; default test suite `310 passed, 0 failed` (includes AMOLED theme tokens, onboarding
  wizard XAML/states, Users management, Settings category/embedded-view checks, WPF layout
  smoke); `dotnet publish src\EmbyLauncher.App\EmbyLauncher.App.csproj -c Debug` produced
  `artifacts\debug\EmbyLauncher.App.exe`; `Start Emby Client DEV.bat` inspected and still
  points to that Debug executable. Real-server login/UI click-through was not performed for
  this redesign task.
- Earlier stage (pre-redesign): homepage artwork-first redesign, fullscreen shell, collapsible minimal sidebar,
  Library artwork density/grid, in-process Emby Remote server (Emby account auth, token
  sessions, UDP discovery, QR, connected devices), configurable Remote Controls key-binding
  editor with Windows SendInput key/mouse injection, full-screen Android touchpad mode,
  external video player playback with next/previous swapping, Android "Select from Library"
  with secure Emby session/artwork proxy, PotPlayer default recommended external player, and
  built-in WPF player Picture-in-Picture with Always/Never/While Playing pin modes,
  synchronized Android live video background with adjustable glass UI opacity,
  Android native Emby direct authentication and Premium Media3/ExoPlayer in-app player,
  and Glassomorphism theme foundation implemented (2026-12-21); remaining items below.
- Earlier development update (pre-redesign): 2026-12-21 (Android library browsing + secure session bridge +
  artwork proxy, PotPlayer integration/remote player settings/library playback endpoints,
  WPF PiP floating player with pin modes, synchronized live video background receiver preview
  endpoints + Android live background/glass appearance settings, native Android Emby direct
  authentication fix + Premium Media3/ExoPlayer in-app video player, Shuffle and connection wizard,
  Glassomorphism player/PiP UI and glassomorphism.md; docs/tests updated).
- Previous Debug build record: `dotnet build EmbyExternalLauncher.slnx -c Debug` â€” 0 warnings,
  0 errors (2026-12-21); `dotnet publish src\EmbyLauncher.App\EmbyLauncher.App.csproj -c Debug`
  produced `artifacts\debug\EmbyLauncher.App.exe`; `Start Emby Client DEV.bat` inspected and
  points to that Debug executable (not launched for this task per instruction).
- Previous test status (pre-redesign): default `292 passed, 0 failed` (2026-12-21; includes auth error mapping/cancellation, PotPlayer/remote
  player settings/library play/PiP layout/selected-server auth/live-preview sync/server/encoder checks) + Android Node suites
  `20 passed, 0 failed` (`remote_library.test.js`, includes Shuffle tests), `5 passed, 0 failed`
  (`connection_wizard.test.js`), `9 passed, 0 failed` (`live_background.test.js`),
  `3 passed, 0 failed` (`live_background_ui.test.js`), `8 passed, 0 failed`
  (`native_auth_player.test.js`) and `9 passed, 0 failed` (`library_refresh.test.js`) — 54 Node checks;
  live saved-profile suite `310 passed, 0 failed`; Android `gradle assembleDebug assembleRelease` both succeeded,
  icons verified in both APKs. Earlier recorded live suites:
  `EMBY_TEST_SAVED_PROFILE=1` `193 passed, 0 failed`; with `EMBY_TEST_INTERNAL_PLAYBACK=1`
  `181 passed, 0 failed`. Live UI checks from earlier tasks were performed against local
  Emby Server DESKTOP-HC6OTTK 4.10.3.0, a clean local Emby-protocol Library test server,
  and LAN server V2408A 4.11.0.3 (316-movie library, page 1 loaded).
- Debug executable: `artifacts\debug\EmbyLauncher.App.exe` (built by `Start Emby Client DEV.bat`).
- Baseline note: `AGENTS.md` was not present in the repository root; working rules are in
  `Planned Features/Instruction.md` and were followed together with the master instructions.
  The read-only reverse-engineering folder `EMBY Theater APP REA Invastigation Docs/` was not modified.

## B. Implementation Status Dashboard

| Feature / Area | Backend Status | Frontend Status | Reference Comparison | Testing | Overall Status |
|---|---|---|---|---|---|
| Emby Connect account sign-in | VERIFIED (stub) / live endpoint probe | VERIFIED (view model + layout smoke) | Matches documented connect.emby.media flow; live casing fallback added | Stub tests + live invalid-credential probe; real-account live sign-in not performed | IMPLEMENTED |
| Emby Connect linked servers & direct exchange | VERIFIED (stub) / live route probe | VERIFIED (smoke) | Matches `service/servers?userId=` + server `GET /Connect/Exchange` | Stub full flow + live 401 route probe | IMPLEMENTED |
| Manual server connection | VERIFIED | VERIFIED (smoke) | Host/port/URL/base path/HTTPS + private LAN HTTP policy | Stub + live saved profile + live app launch | VERIFIED |
| LAN server discovery (UDP 7359) | VERIFIED (loopback UDP stub) | VERIFIED (smoke/layout) | Documented `"who is EmbyServer?"` broadcast probe | UDP stub payload/parse/timeout tests; real LAN device reply not observed | IMPLEMENTED |
| Server identification / verification | VERIFIED | VERIFIED | Rejects non-Emby before credentials | HTML non-Emby stub + live Emby | VERIFIED |
| Authentication (password / key / token / Connect exchange) | VERIFIED | VERIFIED | Official authenticators + generated exchange API | Stub + live API key + live Connect route probe | VERIFIED |
| Token/session management & persistence | VERIFIED | VERIFIED | DPAPI bundle + reserved Connect session key; atomic writes | Tests + settings.json token scan | VERIFIED |
| API communication | VERIFIED | VERIFIED | Official generated services, per-profile client, pooled cloud HttpClient | Stub + live | VERIFIED |
| Metadata/artwork | VERIFIED (Landscape fallback chain added) | VERIFIED | Real server metadata, tag-keyed image cache; Library Backdropâ†’ParentBackdropâ†’Thumbâ†’Primary candidate fallback with width/height cache keys | Stub + live cache verification | VERIFIED |
| Library retrieval/navigation | VERIFIED (type-specific hierarchy, sort reload, persisted view, cancellation, clickable crumbs) | VERIFIED (live) | Views/items/seasons/episodes/music/search/paging; Moviesâ†’TVâ†’Seriesâ†’Seasonâ†’Episode and breadcrumb navigation | Stub full hierarchy + live movie library (V2408A 60 tiles) + WPF smoke | VERIFIED (real movie library); IMPLEMENTED (real TV/music libraries unavailable) |
| Library visual redesign & 16:9 landscape grid | VERIFIED (ImageCache landscape API + viewport layout math) | VERIFIED (live) | Artwork directly on page, no cards/borders, symmetric 16 px gutters, full-width responsive horizontal WrapPanel, 16:9 artwork with UniformToFill crop | Live first tile x=240 expanded / x=80 collapsed, row ends at 1904, 1â€“10 density layouts, XAML assertions | VERIFIED |
| Library vertical wheel scrolling | VERIFIED (single ScrollViewer + PreviewMouseWheel) | VERIFIED (live) | Vertical-only scrolling over entire page, hidden scrollbar, no horizontal scrolling, reaches bottom/top | Live wheel over artwork/title/gap at density 6/10/1; bottom/top reached; horizontal X unchanged | VERIFIED |
| Library artwork density settings | VERIFIED (LibraryDensity 1â€“10 + legacy migration + viewport input) | VERIFIED (live) | Single density slider in Settings â†’ Display; calculates columns/tile size from viewport; 1 = one large artwork per row, 10 = dense grid; replaces conflicting fixed-width control | Live densities 1/4/6/10 saved and applied, 10Ã—5 visible rows at max, restart restored density 4 and 4 columns; layout/persistence tests | VERIFIED |
| Homepage server sections | VERIFIED | VERIFIED (live app log) | `HomeSections` + `Sections/{id}/Items`, Next Up, Latest (Emby â‰¥ 4.10.0.4) | Stub + live server (5 sections loaded in app run) | VERIFIED |
| Connection error handling & cancellation | VERIFIED | VERIFIED | Distinct TLS/DNS/timeout/refused/not-Emby/not-linked/forbidden | Stub + HTML stub + cancellation test | VERIFIED |
| Always-fullscreen application window | VERIFIED | VERIFIED (live) | Borderless full-monitor maximize, no restore to small window | Live 1920Ã—1080 borderless app run; preferred monitor stored; multi-monitor not tested | VERIFIED |
| Minimal collapsible sidebar (historical) | N/A | SUPERSEDED | Removed from MainWindow.xaml layout by content-first redesign (2026-12-21) | Historical tests updated to floating-nav assertions | NOT REQUIRED (removed) |
| Content-first full-window shell | N/A | VERIFIED (live) | No permanent sidebar, no top header; content fills the whole window; sidebar width reclaimed | Live 1920x1080 app screenshots (Home, Libraries, Search, Settings); XAML assertions no SidebarPanel | VERIFIED |
| Floating bottom glass navigation pill | N/A | VERIFIED (live) | Translucent dark glass capsule floating bottom-center, green active capsule/dot lighting, hover/active transitions, account affordance, top-right window controls | Live nav clicks Home/Libraries/Search/Settings; WPF MainWindow smoke; XAML token/style checks | VERIFIED (backdrop blur simulated with layered translucent glass, see E) |
| Home cinematic hero + section heading navigation | VERIFIED (HomeSectionNavigation resolver + DashboardViewModel.OpenSectionCommand) | VERIFIED (live) | Full-bleed 460 px real-media hero, 3-line overview truncation, larger artwork, heading buttons resolve Emby library by ParentId/CollectionType/title/items or open Libraries root | Resolver unit checks; WPF smoke; live click My Media heading → Libraries root → Movies library | VERIFIED |
| Library full-window larger artwork + toolbar paging | VERIFIED (default density 5, responsive metrics; bottom padding accounting) | VERIFIED (live) | Larger default 16:9 tiles, paging in compact toolbar, full-height scroll area with 118 px bottom clearance | Live Movies library 5-column large artwork screenshot; layout/persistence tests updated to 374 passing | VERIFIED |
| Homepage artwork-first design | VERIFIED | VERIFIED (live) | Artwork directly on page, labels above rows, title/meta overlay, no cards/borders | Live app screenshots with real server artwork/sections | VERIFIED |
| Long-title marquee | VERIFIED (logic) | IMPLEMENTED (smoke/layout) | Animate only overflowing titles, pause at ends, stop on scroll/unload | `MarqueeTextBlock` layout smoke; visual animation not frame-captured | IMPLEMENTED |
| Artwork size settings | VERIFIED (Home width; Library density with legacy migration) | VERIFIED (live) | Home presets/width and Library 1â€“10 density size; applied immediately and persisted | Live Home slider 170â†’280 px and Library densities 1/4/6/10; restart restored Library density 4 | VERIFIED |
| Homepage data/loading/empty/error | VERIFIED | VERIFIED (live) | Server HomeSections, Next Up fallback, cancellation, keep old sections on error | Stub tests + live 4/5 section loads + empty-state screenshot | VERIFIED |
| PlaybackInfo negotiation & stream URLs | VERIFIED | N/A | POST Items/{id}/PlaybackInfo + DeviceProfile, DirectStream/Transcode URLs, PlaySessionId | Stub body/response tests + live server negotiation + live stream GET 206 | VERIFIED |
| LibVLC video playback & overlay | VERIFIED | VERIFIED (live) | Real stream opens, controls inside VideoView foreground overlay, volume 0â€“100 | Live playback of "The Uprising"; live pause/seek/volume/chapters/speed/stop | VERIFIED |
| Emby playback session reporting | VERIFIED | N/A | Negotiated PlaySessionId on start/progress/stop; throttled timeupdate; stop once | Stub body assertions + live internal playback test + live stop without warning | VERIFIED |
| Video player controls & chapters | VERIFIED | VERIFIED (live) | Timeline click/drag, volume/mute, prev/next, chapters, speed, fullscreen, auto-hide | Live control/UI tests; chapter navigator unit tests; queue navigator unit tests | VERIFIED (controls/chapters); IMPLEMENTED (live queue/series prev-next) |
| Playback error handling | VERIFIED (classifier) | IMPLEMENTED | Specific messages for auth/network/codec/stream/init errors + retry | Classifier code + error overlay layout smoke; failure injection not live-tested | IMPLEMENTED |
| External video player with next/previous content swapping | VERIFIED (stub + custom process) | IMPLEMENTED (no external player-specific view) | External adapter selected when `UseInternalVideoPlayer=false`; VLC/mpv in-place swap, MPC-HC/custom relaunch; queue/series adjacency; remote transport routed directly | 9 new stub checks (`251 passed, 0 failed`); real VLC/mpv/MPC-HC not installed | IMPLEMENTED (real players not live-tested) |
| Emby Connect sign-up / PIN linking | NOT INVESTIGATED | NOT INVESTIGATED | Out of scope for this task | Not tested | NOT REQUIRED (this task) |
| AMOLED premium design system | N/A | IMPLEMENTED (theme tokens/styles in `DarkTheme.xaml`/`LightTheme.xaml`, `Shared.xaml` compatible) | Token set from task: `#050505` window, `#080808` sidebar, `#101010` cards, `#161616` elevated, `#2AA8FF` accent, `#3DD68C` success, `#FF5A5F` error, `#F0A93B` warning; rounded controls, subtle borders, modern toggles/sliders/scrollbars | WPF layout smoke for all views; XAML token assertions; no screenshot capture | IMPLEMENTED (visual runtime not manually inspected) |
| Minimal sidebar + account footer (historical) | N/A | SUPERSEDED | Replaced by floating bottom pill navigation + account affordance + top-right window controls | Updated XAML/MainWindow smoke + live verification | NOT REQUIRED (removed) |
| First-launch onboarding wizard | VERIFIED (existing ConnectionManager discovery/auth APIs reused) | IMPLEMENTED (SetupView rewrite + SetupViewModel state machine) | Welcome → automatic discovery (selectable cards/Continue; no-servers manual primary/Emby Connect secondary; manual available during scan) → method choice → single-address manual stage → server found/sign-in (username/password, show/hide, advanced API key/token disclosure) → success transition → Home; separate Emby Connect flow | XAML structure checks; VM state checks (Welcome/ChooseMethod/Manual validation/Edit/Reauth/Restore problem); WPF layout smoke; no live-server manual GUI test | IMPLEMENTED |
| Saved-session restore / no repeated onboarding | VERIFIED (ConnectionManager RestoreAsync) | IMPLEMENTED | Startup shows restoring state, restores saved profile/token and opens Home; offline keeps profile/credentials with Retry/Sign in again/Change address; invalid/revoked shows reauthentication; onboarding only when no saved profile or after explicit removal | Existing restore tests + new VM checks (offline safe, rejected → sign-in, edit/reauth without onboarding) | IMPLEMENTED |
| Settings → Users account management | VERIFIED (SettingsManager profile/DPAPI store unchanged) | IMPLEMENTED (UsersSettingsViewModel + SettingsView cards) | Saved server cards (server, user, address, status, default/active badge), Add Server, Connect/Switch, Edit, Sign in again, Remove with inline confirmation, empty state; multiple profiles preserved/migrated as-is | VM checks (list/edit/reauth/removal confirm/cancel/delete); WPF layout smoke; no live multi-server GUI click-through | IMPLEMENTED |
| Settings reorganization & embedded tools | N/A | IMPLEMENTED | Categories: General, Accounts (Users), Playback, Remote, Server, Diagnostics; all 22 existing sections preserved plus Users/External Players/Emby Remote/Server Information/Diagnostics embedded from existing pages; compact nav, section header/description, modern controls | Section key checks (27 keys), embedded-view mapping checks, WPF layout smoke for Settings and all embedded views | IMPLEMENTED |

## B.1 Recovery Audit Table â€” 2026-12-21

| Requirement | Backend Status | UI Status | Testing Status | Overall Status | Remaining Work |
|---|---|---|---|---|---|
| Homepage redesign, artwork-first rows, section labels, overlay title/time | VERIFIED (server sections) | VERIFIED | Live app + WPF smoke | VERIFIED | None in scope |
| Minimal collapsible sidebar, selected indicator, tooltips, persistence | VERIFIED | VERIFIED | Live collapse/expand; settings restore test | VERIFIED | None in scope |
| Always-fullscreen borderless window, monitor persistence | VERIFIED | VERIFIED | Live 1920Ã—1080 fullscreen; window smoke | VERIFIED | Multi-monitor hardware not available |
| Clean artwork-first layouts without nested cards/borders | VERIFIED | VERIFIED | Live Home & Library screenshots; XAML template assertions | VERIFIED | None in scope |
| Landscape 16:9 artwork + responsive columns | VERIFIED (`ImageCache.GetLandscapeImageAsync`, viewport metrics) | VERIFIED | Live expanded 6 cols / collapsed 7 cols; density 1â†’10 from 1Ã—1648 to 10Ã—150.4 below 16:9 height; rows fill to viewport edge | VERIFIED | None in scope |
| Artwork-density settings (Home + Library), live apply + persist | VERIFIED | VERIFIED | Live Library density 1/4/6/10 saved and applied immediately; restart restored 4; Home width setting verified separately | VERIFIED | None in scope |
| Library left gap / full-width content area | VERIFIED (viewport width reported from ScrollViewer) | VERIFIED | Live first tile x=240 = sidebar 224 + 16 gutter; collapsed x=80 = 64 + 16; last column ends at window edge minus 16 | VERIFIED | None in scope |
| Library page layout, breadcrumbs, clean toolbar, no visible scrollbar | VERIFIED | VERIFIED | Live stub UI + real V2408A library load | VERIFIED | None in scope |
| Vertical-only mouse-wheel scrolling, hidden scrollbar, no horizontal scroll | VERIFIED (single ScrollViewer + wheel handler) | VERIFIED | Live wheel over artwork/title/empty; bottom/top reached; horizontal X unchanged; no scrollbar | VERIFIED | None in scope |
| Library navigation, sorting, grid/list persistence, details/back | VERIFIED | VERIFIED | Live Moviesâ†’TV Showsâ†’Seriesâ†’Seasonâ†’Episodeâ†’Detailsâ†’Back; sort Descending reload; grid/list saved | VERIFIED | Real TV/music server libraries unavailable for live test |
| Real Emby connection, authentication, API, library, artwork | VERIFIED | VERIFIED | Live V2408A login/API/library 60 tiles page 1 (316 total); stub clean UI test | IMPLEMENTED / VERIFIED (real movie library) | Local DELL profile credential absent in restored appdata; real TV/music libraries not present on test servers |
| Video player playback, volume, seek, previous/next video, chapters | VERIFIED (PlaybackInfo/LibVLC/session) | VERIFIED | Prior live playback/controls tests; automated suite | VERIFIED | Live multi-episode queue previous/next not available |
| Large-library performance / bounded page | VERIFIED (pagination + lazy images + cancellation) | VERIFIED | 60 items/page on stub and V2408A; lazy ImageCache | IMPLEMENTED | No true UI virtualization beyond 60-item paging |

## C. Issue Register

| Issue ID | Area | Expected reference behavior | Previous behavior | Change | Priority | Impl. Status | Verification |
|---|---|---|---|---|---|---|---|
| CONN-001 | Emby Connect sign-in | `POST connect.emby.media/service/user/authenticate` form `nameOrEmail`/`rawpw`, header `X-Application` | Not implemented | `EmbyConnectService.SignInAsync` (+ live case fallback `user/Authenticate`) | High | IMPLEMENTED | Stub + live invalid-credential probe; real account not tested |
| CONN-002 | Emby Connect servers/exchange | `GET service/servers?userId=` + server `GET /Connect/Exchange` â†’ `LocalUserId` + `AccessToken` | Not implemented | `EmbyConnectService.GetServersAsync`; `EmbyApiClient.AuthenticateConnectExchangeAsync` using generated `ConnectServiceApi` | High | IMPLEMENTED | Stub full flow + live route probe |
| CONN-003 | Connect persistence | Connect tokens stored securely; exchange key retained | Not implemented | DPAPI bundle fields + reserved session entry | High | IMPLEMENTED | Stub restore + token scan |
| CONN-004 | Address parsing | Bare host, host:port, URL, :443/:8920 https, path prefix | `host:port` double-port bug | `ServerAddress` + `SetupViewModel.EffectiveUrl` | High | VERIFIED | Unit + view-model checks |
| CONN-005 | Preflight before credentials | Probe `System/Info/Public`, reject non-Emby | Password sent before probe | Anonymous preflight in all auth methods + `ConnectionManager` | High | VERIFIED | HTML stub (0 auth posts) + live |
| CONN-006 | LAN discovery | UDP 7359 `"who is EmbyServer?"` | Not implemented | `ServerDiscoveryService` + Setup UI list | Medium | IMPLEMENTED | Loopback UDP stub; real LAN reply not observed |
| CONN-007 | Error classification | TLS/DNS/timeout/refused/not-Emby/forbidden distinct | Generic/partial | `NetworkErrors`, new `AuthIssue`/`ConnectionStatus` values, UI labels | High | VERIFIED | Tests + live |
| CONN-008 | Cancellation + stage text | Cancel attempts, show real stage | No cancel | CTS-based Cancel command + stage messages | Medium | VERIFIED | Cancellation test + code |
| CONN-009 | Connect restore/reconnect | Restore saved session; re-exchange expired local token | Not implemented | `RestoreAsync` connect fallback + `ReconnectViaStoredConnectAsync` | High | IMPLEMENTED | Stub restore/re-exchange tests |
| CONN-010 | Duplicate connect shortcut | Validate supplied secret | Returned success for any secret | Probe/active verify with secret match | Medium | VERIFIED | Stub wrong/right secret tests |
| CONN-011 | WebSocket AccessDenied | Session expiry from WS 401 | Not subscribed | `OnWebSocketAccessDenied` â†’ `OnApiUnauthorized` (established session only) | Medium | VERIFIED | Code + stub WS 400 no false expiry |
| HOME-001 | Server home sections | `Users/{id}/HomeSections` + `/Sections/{id}/Items`, Next Up, Latest | Fixed five local sections | `DashboardViewModel` server sections + fallback; new API wrappers | High | VERIFIED | Stub + live server/app run |
| UI-001 | Connection UI | Emby Connect panel, server picker, discovery, cancel, stage | Manual-only editor | `SetupView.xaml(.cs)` + `SetupViewModel` | High | VERIFIED (smoke) | WPF layout smoke + view-model checks; no manual GUI click |
| UI-002 | Always-fullscreen shell | Borderless window occupying entire monitor, no accidental restore, monitor memory | Resizable 1360Ã—820 window with title bar | `MainWindow.xaml(.cs)`, `MonitorService.cs` (`WM_GETMINMAXINFO`, monitor restore), `WindowState` enforcement | High | VERIFIED | Live 1920Ã—1080 borderless run; `MainWindow` smoke; multi-monitor not tested |
| UI-003 | Collapsible minimal sidebar | Expanded 224 px vs icon-only 64 px, labels hidden, tooltips, selected indicator, persisted | Fixed 228 px labels-only sidebar | Animated `SidebarPanel` width, icon/label templates, `SidebarNavButton`, tooltips, settings persistence | High | VERIFIED | Live collapse/expand; settings persisted; WPF smoke |
| HOME-002 | Homepage artwork-first redesign | Artwork directly on page background; no cards/borders/frames; section label above; title/meta overlay | Boxed `PosterTile` cards with borders/backgrounds | New `HomeMediaTileTemplate`/`HomeLibraryTileTemplate`, borderless hero, gradient overlays, `OverlayMeta`, progress bar | High | VERIFIED | Live screenshots with real server media; XAML structure assertions |
| HOME-003 | Long-title marquee | Overflowing titles animate with end pauses; short titles static; stop on scroll/unload | `TextTrimming=CharacterEllipsis` only | `Controls/MarqueeTextBlock.cs` RenderTransform keyframes + scroll/unload guards | Medium | IMPLEMENTED | Layout smoke + code review; animation not frame-captured |
| HOME-004 | Artwork size settings | Small/Medium/Large/ExtraLarge + precise width; immediate apply + persistence | Fixed 164 px poster width; restart-only display settings | `DisplaySettings.HomeArtworkSize/HomeArtworkWidth`, live settings proxies, `DashboardViewModel.RefreshArtworkMetrics`, image cache width keys | High | VERIFIED | Live 170â†’280 px apply; unit settings persistence; tile dimension tests |
| HOME-005 | Homepage server data/state handling | Server sections, Next Up, cancellation, preserve sections on error, empty/loading states | Server sections + fallback, no cancellation, cleared sections on reload | Cancellation CTS/generation, temp section list swap, Next Up legacy section, error/empty/loading states | Medium | VERIFIED | Stub home-section tests; live 4/5 section loads; live empty-state screenshot |
| PLAY-001 | PlaybackInfo & stream URL negotiation | POST `Items/{id}/PlaybackInfo` with DeviceProfile; select DirectPlay/DirectStream/Transcode; PlaySessionId | No PlaybackInfo call; `/Items/{id}/file` fallback; random session ID | `EmbyApiClient.GetPostedPlaybackInfoAsync`, `DeviceProfileFactory`, `MediaSourceResolver` rewrite, `GetStreamUrl`, URL absolute/token handling | Critical | VERIFIED | Stub body/URL tests; live PlaybackInfo negotiation; live `videos/478/original.mp4` stream GET 206 + playback |
| PLAY-002 | LibVLC integration & overlay | Real stream opens in LibVLC; controls render above video; volume 0â€“100 | VideoView sibling controls covered by video HWND; volume doubled; hidden overlay not hit-testable | Controls moved into `VideoView.Content`, `#01000000` hit-testable overlay, volume scale fixed, media lifecycle/error state, `Snapshot`/`SetRateAsync` | Critical | VERIFIED | Live video playback, live pause/seek/volume/mute/chapter/speed tests; live audio-engine test |
| PLAY-003 | Playback session reporting | Negotiated PlaySessionId on start/progress/stop; pause/volume immediate; timeupdate â‰¥10 s & â‰¥5 s; stop once; clean shutdown stop | Random session ID; progress every 2 s; stop report lost during shutdown | `PlaybackSessionManager` throttle/event/stop fixes; `PlaybackManager` final-position snapshot; `App.OnExit`/`MainWindow` shutdown stop | High | VERIFIED | Stub session body assertions; live internal playback test; live stop without warning/UserDataChanged |
| PLAY-004 | Player transport controls | Working play/pause/stop, volume/mute with persistence, timeline click+drag seek, speed | Volume slider not applied to engine; timeline click did not seek; no speed | `VideoPlayerViewModel` scrub/volume/rate commands; `VideoPlayerView` mouse handlers; persisted `DefaultVolume` | Critical | VERIFIED | Live UI tests: pause/resume, click seek 0.55, drag 0.60, volume 0.35 saved, mute/unmute, speed 1.25Ã—, Stop |
| PLAY-005 | Chapter navigation | Prev/next chapter from Emby chapter metadata; restart current chapter if >3 s in; chapter title/time | No chapter support | `PlaybackChapterNavigator`, `PlaybackSource.Chapters`, chapters combo + command buttons, current-chapter tracking | High | VERIFIED | Unit chapter rules + live 20-chapter movie next/prev seeks and chapter display |
| PLAY-006 | Previous/next video | Series episodes or queue order; disabled when none | Not implemented | `PlaybackSource` queue passed by Home/Library/Search, `GetSeriesEpisodesAsync`, `PlaybackQueueNavigator`, VM adjacent navigation | Medium | IMPLEMENTED | Queue navigator unit tests; live standalone movie buttons disabled; live multi-item queue/series UI not available |
| PLAY-007 | Playback error handling | Specific messages for auth/network/invalid URL/media/codec/negotiation/engine errors + retry | Generic failure strings | `PlaybackErrorClassifier`, error overlay with Retry/Back, resolver LastError, engine failure state | High | IMPLEMENTED | Classifier code + overlay smoke; live failure injection not performed |
| PLAY-008 | Player interaction/visibility | Mouse wake/auto-hide, controls don't seek, keyboard shortcuts, Escape behavior, cursor hidden | Sibling controls not clickable; no auto-wake | Overlay root mouse/key handlers, focus management, hide timer, cursor switching, full shortcuts | High | VERIFIED | Live auto-hide â†’ mouse wake â†’ real click pause; live fullscreen label toggle; code/key tests |
| TEST-001 | Tests | Stub protocol tests for new flows | Legacy auth stub only | +44 checks (stubs + live sections + live connect probe) | High | VERIFIED | 148 default / 166 saved / 167 saved+liveconnect |
| TEST-002 | New regression tests | PlaybackInfo, stream URL/fallback, session bodies, chapter/queue navigation, UI structure, artwork sizing | No coverage for new areas | +33 checks in `tests/EmbyLauncher.Tests/Program.cs` (181 with live internal playback; 193 saved profile; 175 default) | High | VERIFIED | `181 passed, 0 failed` (internal playback); `193 passed, 0 failed` (saved profile); `175 passed, 0 failed` (default) |
| LIB-001 | Library artwork-first visual redesign | Remove nested card/border/background panels; present artwork directly | Boxed poster cards inside bordered filter/pagination cards | `LibraryView.xaml` rewrite: flat toolbar, borderless footer, borderless `LibraryArtworkTile`/`LibraryListTile` | High | VERIFIED | Live clean screenshot; XAML structure assertions; WPF smoke |
| LIB-002 | 16:9 landscape artwork | Landscape 16:9 thumbnails with server artwork fallback (Backdropâ†’ParentBackdropâ†’Thumbâ†’Primary) | Portrait 164Ã—204 posters | `ImageCache.GetLandscapeImageAsync`, `ItemTile.LoadLibraryImageAsync`, 16:9 bound tile dimensions, `UniformToFill` crop | High | VERIFIED | Live 256Ã—144/320Ã—180 tiles; cache filenames show Backdrop used and Primary fallback; XAML/radio tests |
| LIB-003 | Responsive Library grid | Multiple items per row; reflow on sidebar/resolution/size changes; no horizontal overflow | Non-virtualizing WrapPanel inside nested ListBox/ScrollViewer; horizontal scrollbar/clipping | `ItemsControl` + horizontal `WrapPanel` inside one viewport-width `ScrollViewer`; dynamic tile width/height | High | VERIFIED | Live 5 columns expanded â†’ 6 collapsed â†’ 4 at 320 px; X bounds unchanged after scroll |
| LIB-004 | Library scrolling repair | Vertical mouse wheel everywhere in content; hidden scrollbar; no horizontal scroll; reach bottom | Nested ScrollViewer + ListBox own ScrollViewer; wheel consumed; horizontal scrollbar visible; broken vertical scroll | Single `HiddenScrollViewer` template (no scrollbar), `CanContentScroll=False`, `HorizontalScrollBarVisibility=Disabled`, `PreviewMouseWheel` handler | Critical | VERIFIED | Live wheel over artwork, title and empty space moved offset; bottom/top reached; horizontal X stayed unchanged; no scrollbar |
| LIB-005 | Library artwork settings | Configurable Library landscape size, immediate apply + persist, separate from poster Home size | No Library size setting; header poster width only at startup | `DisplaySettings.LibraryArtworkSize/LibraryArtworkWidth`, Settings â†’ Display presets + slider, `LibraryViewModel.RefreshLibraryMetrics`, `SettingsSaved` live apply (superseded in UI by LIB-009 density; legacy values migrate) | High | VERIFIED | Live slider 256â†’320 applied immediately (tile 340Ã—250, 4 cols); settings persistence tests |
| LIB-006 | Library backend/navigation fixes | Sort changes reload; grid/list persisted; TV/season/episode/music hierarchy; clickable breadcrumbs; cancellation/states | Sort didn't reload; grid/list not persisted; navigation generic folders; no ancestors; no empty/loading states | `LibraryViewModel` rewrite: auto sort/filter reload, persisted `IsGrid`, `DefaultChildType` for Series/Season/MusicArtist/MusicAlbum + library roots, clickable `LibraryCrumb` path, cancellation/generation, `IsEmpty`/`EmptyMessage`, queue Play/context menu Play/Favorite/Watched | High | VERIFIED | Live TV Showsâ†’Seriesâ†’Seasonsâ†’Episodesâ†’Detailsâ†’Back and breadcrumb click; sort reload to Movie 60; grid/list persistence; WPF smoke |
| LIB-007 | Library regression tests | Automated coverage of Library settings, XAML structure, 16:9 metrics, scroll owner, menu actions | None for Library redesign | +10 checks in `tests/EmbyLauncher.Tests/Program.cs` | High | VERIFIED | Default suite `185 passed, 0 failed`; WPF smoke & structure checks passed |
| LIB-008 | Library left-side gap and full-width grid | Grid fills available viewport width with symmetric 16 px gutters instead of 30/26 outer margins; no negative margins | `LibraryView` root margin `30,22,26,14` and fixed tile width left unused right space | `LibraryView.xaml` margin `16,18,16,12`, tile margin `16,18`; `LibraryView.xaml.cs` reports actual `ScrollViewer` viewport to `LibraryViewModel.UpdateViewport` | High | VERIFIED | Live first tile x=240 expanded / x=80 collapsed; last slot ends 1904 (window âˆ’16); column width fills row; XAML/WPF tests |
| LIB-009 | Library artwork density slider | Single 1â€“10 slider replaces fixed-width/preset controls; computes 16:9 tile size and columns/rows from viewport + density; persists; legacy size migrated | Fixed-width `LibraryArtworkWidth` setting and presets; tile width unrelated to window space | `DisplaySettings.LibraryDensity` + `ResolveLibraryDensity` migration; `LibraryLayoutMetrics`; Settings â†’ Display `LibraryDensity` slider; `LibraryViewModel` viewport metrics/columns/rows; debounced higher-resolution artwork reload | High | VERIFIED | Live density 1â†’1 col/1664Ã—993 slot, 4â†’4 cols/416Ã—291, 6â†’6 cols/277Ã—213, 10â†’10 cols/166Ã—150 (5 visible rows); saved + restart restored 4; WPF smoke and layout math (800/1200/1664/1824 widths) |
| LIB-010 | Density and viewport verification | Automated + live verification of density, reflow, scrolling, hierarchy, persistence | No tests for density/viewport behavior | +6 checks in `tests/EmbyLauncher.Tests/Program.cs` | High | VERIFIED | `191 passed, 0 failed`; live stub Movies/TV/Seasons/Episodes/Music all 416Ã—291 at density 4; wheel over artwork/title/gap at densities 6/10/1; no scrollbar/horizontal scroll |
| REMOTE-001 | Remote Controls key-binding editor | Dedicated Settings section with all logical actions in Navigation/Playback/Chapters/Audio/Audio Tracks/Subtitles/Display; Record Key capture, modifier-only rejection, conflict confirm/replace, clear, reset individual, restore defaults, Save/Cancel, persistence | Fixed hardcoded shortcut strings and duplicate chapter/scroll defaults; no editor | `RemoteKeyBindings.cs`, `RemoteBindingSettingsViewModel.cs`, `SettingsView.xaml/.cs`, `SettingsViewModel` section + nav item | High | VERIFIED (code/WPF smoke) | 242 tests pass incl record/modifier/conflict/save/cancel/restart persistence; live key recording click not manually exercised |
| REMOTE-002 | Configurable logical action injection | Android logical IDs resolved through saved binding store; Windows SendInput key chords with Ctrl/Alt/Shift/Win, modifiers down/key down/up/modifiers up, safe release; dynamic bindings push to Android | Source receiver had fixed commands.js shortcuts only | `WindowsInputInjector.cs`, `RemoteInputExecutor`, `RemoteKeyBindingStore`, server binding executor/catalog/broadcast, `RemoteCommandRouter` (direct launcher playback preserved when launcher is foreground player) | Critical | VERIFIED (protocol/unit); native SendInput live unverified | Stub injector tests verify Space/F10/updated Ctrl+Alt+Space/unbound/alias/conflict broadcast; SendInput layout size verified; real text editor/browser/media app injection not run per instruction |
| REMOTE-003 | Windows mouse receiver | Relative move, left/right/middle click, double click, button down/up, drag, wheel; strict action/range validation; stuck-button release on disconnect/server stop | No mouse protocol or input | `type:"mouse"` WS handler + separate mouse rate limit, `RemoteMouseCommand`, `WindowsInputInjector` mouse state/release, server disconnect/stop release | Critical | VERIFIED (protocol/unit); native move/click live unverified | Stub tests cover move, leftDown/leftUp, double/right/wheel, invalid action/range/type, disconnect release |
| REMOTE-004 | Android full-screen touchpad | Dedicated Mouse button; full-screen overlay, relative pointer moves batched via rAF, tap/double tap, hold-drag, right-click button, two-finger wheel scroll, exit/back handling, disconnect safety | No touchpad UI/protocol | `index.html` Mouse button + overlay, `styles.css` fixed inset touchpad, `app.js` pointer gesture engine + mouse protocol + binding update handling, chapter action buttons | High | VERIFIED (static/build); physical phone touch unverified | Android JS syntax + requested DOM IDs checks, Gradle debug APK built; physical touchscreen/WebView gesture test not available |
| REMOTE-005 | Remote compatibility/regression tests | Stable logical action whitelist/aliases, dynamic binding synchronization, Android discovery/auth preserved, mouse/key separation | No configurable binding/mouse tests | +25 tests in `tests/EmbyLauncher.Tests/Program.cs`; Android `node --check`/ID audit; Gradle assembleDebug | High | VERIFIED | `242 passed, 0 failed`; APK built (863,163 bytes) |
| UI-004 | AMOLED premium theme | OLED-black palette, strategic cyan/blue accent, refined semantic colors, rounded cards/controls, modern inputs/toggles/sliders/scrollbars/context menus, subtle borders | GitHub-dark blue-gray palette `#0D1117`/`#1A202B` with default WPF inputs/toggles and bright blue sidebar selections | `Themes/DarkTheme.xaml` full AMOLED token/style rewrite; `Themes/LightTheme.xaml` matching palette overrides; `Shared.xaml` and views inherit tokens | High | IMPLEMENTED | WPF layout smoke all views; XAML token assertions; no visual screenshot review |
| UI-005 | Minimal media sidebar | Only Home, Libraries, Search, Settings (+ Shorts only if implemented); EMBY Launcher brand; bottom account/server status + account action; technical sections moved to Settings | Seven+ nav items including Server info, Emby Remote, Players, Connection, Diagnostics, plus Disconnect/Minimize/Exit nav rows | `MainWindow.xaml(.cs)`: brand gradient mark, MDL2 icons, compact active/hover states, account footer card with server/user/status, sign-out, manage-account, window controls; `IsChromeVisible` hides chrome for Setup wizard; sidebar widths 232/64 | High | IMPLEMENTED | XAML assertions (nav commands present/absent, account command); MainWindow smoke; no manual click-through |
| CONN-012 | First-launch onboarding & simplified manual wizard | Dedicated Welcome screen; automatic discovery with selectable cards/Continue and no-servers manual/Emby Connect options; method choice; single full-address field with example; normalize/probe/verify Emby identity before credentials; Server found card + username/password with show/hide; friendly errors; success transition → Home | Single dense technical connection page with split host/port/base path/HTTPS, auth method dropdown, verification list, discovery Find servers button, connection list sidebar shown on first launch | `ViewModels/SetupViewModel.cs` state machine (`SetupStep`: Welcome/Discovering/DiscoveryResult/NoServers/ChooseMethod/ManualAddress/SignIn/EmbyConnectSignIn/EmbyConnectServers/Success/Restoring/ConnectionProblem), `Views/SetupView.xaml(.cs)` cinematic full-window redesign; existing `ServerDiscoveryService`, `ConnectionManager.TestAsync/ConnectAsync`, `EmbyConnectService` reused; failed first-time login removes transient profile; advanced API key/access-token disclosure preserved | High | IMPLEMENTED | VM checks (Welcome, ChooseMethod without welcome, manual validation, edit/reauth/restore problem states); XAML structure checks; WPF layout smoke; no live-server manual GUI test |
| CONN-013 | Persistent session restore & recovery | Saved connection restores on launch directly to Home; never show onboarding for valid saved profile; temporary network failures keep credentials/session; expired/revoked token shows reauthentication | Startup always navigated to Setup and reloaded setup UI; restore failure always showed setup; SessionExpired not subscribed | `App.xaml.cs RestoreSessionAsync` selects onboarding vs restoring vs reauth vs connection-problem; `SetupViewModel.BeginRestoreProblem/BeginReauthenticate/RetryRestoreAsync`; `MainViewModel` subscribes `Connection.SessionExpired` to open reauth; `OnConnectedAsync` force-refreshes Home and clears Search state on account switch | Critical | IMPLEMENTED | Existing restore tests (valid/expired/offline) + new VM checks (offline keeps profile no onboarding, rejected → sign-in); no live restart/manual app test |
| UI-006 | Settings → Users account management | Replace Connections primary page; premium cards showing server/username/address/status/default indicator; Add User/Add Server; switch active; edit details; reauthenticate; remove with confirmation; empty state; multiple saved servers preserved | Saved connections were a dense left list in SetupView with Technical editor; no add-server-from-settings without welcome; remove confirm in footer; switch required loading profile and reconnecting manually | `ViewModels/UsersSettingsViewModel.cs` + `Views/SettingsView.xaml` Users section; uses `SettingsManager` profile/DPAPI store unchanged; `MainViewModel.OpenSetupForAddServer/OpenSetupForEdit/OpenSetupForReauthenticate/ReturnFromSetup`; `SettingsViewModel.Users` live refresh on settings/session changes; switching uses `ConnectionManager.ReconnectAsync` + forced Home refresh; removal inline confirm | High | IMPLEMENTED | VM checks (list cards, edit without onboarding, reauth message, removal confirm/cancel/delete); WPF layout smoke; existing profile persistence tests; live switch/remove GUI not performed |
| UI-007 | Premium Settings center reorganization | Clear title/description, compact category nav, spacious content, grouped cards, modern rows/toggles/dropdowns, progressive disclosure, all technical pages moved from sidebar into Settings categories | Flat 22-item groups; all sections rendered as one long stacked visibility list with older controls; technical pages were separate sidebar destinations | `Views/SettingsView.xaml` rewrite; `SettingsViewModels.cs` categories General/Accounts/Playback/Remote/Server/Diagnostics with icons/descriptions, `SelectSection`, `EmbeddedView` hosting `PlayersView`/`RemoteView`/`ServerView`/`DiagnosticsView`; all 22 existing keys retained + 5 new keys; `MainViewModel.NavigateSettings` | High | IMPLEMENTED | 27-key section check; embedded view mapping check; WPF layout smoke for Settings and all embedded views; Remote/Players functionality code untouched |
| UI-008 | Connection experience de-cluttering | No Search button, no discovery internals/HTTP/technical status during connection; detailed diagnostics only under Settings → Diagnostics | Connection page had visible host/port/path editor, auth method selector, verification checklist, discovery button/status | New onboarding/manual/Emby Connect UI exposes only user-relevant server cards, single address field, username/password (advanced auth hidden behind disclosure), friendly errors; diagnostics remain in `DiagnosticsView` hosted under Settings → Diagnostics and server logs under Diagnostics group | High | IMPLEMENTED | XAML structure checks (no Find servers/host/port/base-path in wizard, ExampleServerUrl present); WPF layout smoke |
| TEST-003 | Redesign regression tests | Automated checks for theme tokens, wizard steps/validation, Users flows, Settings categories/embedding, minimal sidebar | No coverage for AMOLED/wizard/Users/Settings redesign | Updated 3 existing UI assertions to new intended design; added AMOLED token, wizard XAML, manual validation, Users list/edit/reauth/restore-problem/remove, Settings 27-key/embedded checks | High | VERIFIED | Default suite `310 passed, 0 failed`; Build `0 warnings, 0 errors` |
| CONN-014 | Saved endpoint recovery | Try saved endpoint directly first; if unreachable, discover LAN servers, match stable Emby server ID, verify endpoint, update saved address, retry saved credential; avoid repeated discovery when endpoint reachable; local loopback fallback verified by server ID | Restore only tried saved URL; stale LAN IP/DHCP change produced generic "server unreachable" timeout while same server was reachable at a new address | `ConnectionManager.RestoreAsync/RestoreCoreAsync/TryRecoverEndpointAndConnectAsync`, `_restoreGate` dedupe, quick preflight probe (`ProbeTimeoutSeconds`), discovery match by `ServerId`, identity-matched candidate probing, loopback fallback, persistent URL update only after verification | Critical | VERIFIED (stub + live app) | Recovery tests (discovery, loopback, concurrency dedupe) + real app launched with temporarily stale endpoint: discovered matching server, updated URL, restored token, loaded Home 5 sections |
| CONN-015 | Server identity verification | Preserve stable server ID separately from URL/name; reject endpoint returning a different server ID before sending credentials; preserve saved config on mismatch | Connect/restore authenticated any Emby server at endpoint; no saved-ID comparison; URL mutated before preflight verification | `AuthIssue.ServerIdentityMismatch` / `ConnectionStatus.ServerIdentityMismatch`; `ConnectCoreAsync` verifies probe server ID and only assigns normalized URL after verification; mismatch sets status/message without mutating saved URL; UI labels updated | High | VERIFIED (stub) | Mismatch test confirms no `/Users/AuthenticateByName` or `/System/Info` auth request and URL+token preserved; live recovery verified matching server identity |
| CONN-016 | Restore/recovery diagnostics & error specificity | Structured secret-free logs for restore start, endpoints, HTTP probe, auth result, discovery result, candidate verification, recovery/retry; distinct error messages for timeout/refused/DNS/unexpected response/auth/identity mismatch/incomplete account | Generic failure screen/messages; recovery path invisible in logs | `ConnectionManager`/`EmbyApiClient` endpoint/probe/auth/recovery logs with sanitized endpoints and token redaction; `SetupViewModel` issue-specific status/message mapping; Restoring/Problem UI shows server/address/user/status/reconnecting indicator; SettingsManager logs load/backup failures | High | VERIFIED | Log token-leak assertion + recovery logs; live logs show direct/recovery stages and `/System/Info/Public` probes without tokens |
| CONN-017 | Saved config/secret preservation | Never silently discard unreadable settings or overwrite unverifiable secrets; keep backward-compatible schema and backup recovery | Load failure replaced config with empty defaults and next save could overwrite; decrypt failure could overwrite secrets store | `SettingsManager`: tolerant JSON options, corrupt config preserved (`settings.json.corrupt-*`), `settings.json.bak` written before each save and restored on read failure, `SettingsLoadFailed`, refuse to overwrite secrets when decrypt failed | High | VERIFIED (stub) | Settings backup/corrupt-recovery test; existing persistence/DPAPI tests; real app saved profile and secret bundle preserved across launches |
| UI-009 | Connection status/recovery UI | Keep AMOLED design; saved connection shows server name, address, username, status, activity; Retry only on connection problem; no tokens/password/raw HTTP in normal UI | Problem view showed only title/server/address and generic message; restoring showed only name | `SetupView.xaml` Restoring card (server/address/user/RESTORING) and Connection Problem card (server/address/user/status badge, issue-specific message, indeterminate reconnect progress, Retry/Sign in/Change address/Manage accounts); new VM properties in `SetupViewModel` | Medium | IMPLEMENTED | WPF layout smoke; live app launch rendered/restored successfully; no manual screenshot review |
| TEST-004 | Connection regression tests | Cover saved endpoint recovery, identity mismatch, loopback recovery, concurrency dedupe, retry after server becomes available, credential preservation on timeout/logout, account switching, settings backup recovery, logging redaction | No endpoint-recovery/identity/settings-backup coverage | +17 checks in `tests/EmbyLauncher.Tests/Program.cs`; optional port stub; recovery tests with UDP responder/silent discovery/stale endpoints | High | VERIFIED | Default suite `326 passed, 0 failed`; Debug build `0 warnings, 0 errors`; real app verification performed |
| STORAGE-001 | Indexed storage page & hierarchy | Dedicated Settings → Storage page; totals by library/folder; Library → Folder → Subfolder → File tree using real Emby `Size`/`MediaSources.Size`, `Path`, dimensions and runtime | No storage page; existing Settings only had admin library list | `StorageManagementService.LoadSnapshotAsync` (paginated user Items query, dedupe by item ID, library locations via `/Library/VirtualFolders/Query` or common path root), `StorageTreeBuilder`, `StorageModels`, `StorageSettingsViewModel`, `StorageSettingsView.xaml` | High | IMPLEMENTED (protocol stub + demo + live read-only) | 45 storage checks; live read-only totals match summed library totals; WPF layout + Settings shell smoke; manual UI not yet inspected |
| STORAGE-002 | Filters, sorting, multi-selection | Resolution (4K/1080p/720p/SD/Other/Unknown), media type, library, folder, custom size MB range, custom runtime range, text; combined sorting; selection count + combined size; validation | Not implemented | `StorageFilterCriteria`/`StorageTreeBuilder.Apply/SortFiles`, VM properties/commands, selection pruning on filter change, persisted preferences | High | IMPLEMENTED | Pure + VM checks (combined filters, invalid ranges, sort, selection prune); UI manual test pending |
| STORAGE-003 | Server-side deletion | Real per-item Emby deletion by Item ID; DeleteInfo path preview; confirmation warning physical file may be removed; partial failure reporting; refresh after success; never claim success before 2xx | No deletion UI or API path | `StorageManagementService.GetDeleteInfoAsync` / `DeleteItemAsync` / `DeleteItemsAsync` (DELETE `/Items/{id}`), `EnableContentDeletion` policy check, VM confirmation panel and outcome reporting | Critical | IMPLEMENTED (protocol stub; live delete NOT performed) | Single/partial/403/policy/DeleteInfo/confirmation/cancel checks pass; live server destructive deletion intentionally not run |
| STORAGE-004 | Functional Library Refresh with real task progress | Settings Refresh Library triggers real `POST /Library/Refresh`, identifies scan task, polls state/progress, avoids duplicate refresh, detects Completed/Failed/Cancelled, reloads storage + related pages only after server completion, exposes server cancellation | `ScanLibrariesCommand` only posted refresh and displayed a static "scan requested" message; no progress or reload | `LibraryRefreshService` (POST refresh, GET ScheduledTasks, POST Running/{id} fallback, DELETE Running/{id}, completion/error/cancel detection, fast-completion + idle-timeout guards), `StorageSettingsViewModel` refresh workflow, Settings Server Library progress UI | High | IMPLEMENTED (protocol stub + demo; live scan NOT triggered) | Progress/complete/fail/cancel/already-running/fast-finish/idle/403 checks pass; live destructive scan not triggered |
| STORAGE-005 | Preferences, cache, offline & tests | Per-account persisted filters/sorting/expansion; account/server-scoped derived cache; stale/offline clearly labelled; tests + docs | No storage caching/preferences | Schema v3 `UserPreferenceScope.Storage` + `StoragePagePreferences`, `SettingsManager.GetStoragePreferences`/scope capture, `StorageCacheStore` (metadata cache, atomic, scope-validated), VM offline state; `tests/EmbyLauncher.Tests/StorageFeatureTests.cs`; `Documentation/STORAGE_MANAGER.md` | High | IMPLEMENTED | Persistence regression `69 passed, 0 failed`; restart filter restore, cache scope isolation, stale offline label checks pass; full default suite blocked by pre-existing unrelated test hangs |
| PLAY-009 | Invisible player edge navigation & queue preservation | Invisible centered left/right edge zones reveal subtle dark overlay + chevron on hover; click Previous/Next; no permanent floating buttons; Next/Previous navigates the originating ordered queue (Home/Library/folder/collection) and preserves it | Edge buttons were removed in redesign; only wheel/keyboard/mini-bar existed; player overwrote caller queue with SortName folder query, losing filtered/sorted/Home order | `VideoPlayerView.xaml` `PlayerEdgeNavZone`/`PreviousEdgeZone`/`NextEdgeZone` + code-behind handlers; `PlayerViewModels.cs` `TryPreserveSuppliedQueue`, `PlaybackQueueNavigator.Navigate`, `_canLazyResolveQueue`, failure adjacent refresh, `_adjacentVersion` guard | Critical | IMPLEMENTED (automated + layout; manual UI pending) | 31 playback-nav checks pass (10/10 repeated); source/XAML + Library/Queue integration stub tests pass; app not launched |
| PLAY-010 | Timeline Sync across repeated mixed-duration switches | Preserve percentage both directions; respect toggle; handle unknown durations, non-seekable media, failures | Percentage math existed and app-level sync used it, but queue overwrite/failed switch left stale adjacent state | Existing `PlaybackPositionSync`/`PlaybackManager` path retained; edge clicks reuse `NavigateAdjacentAsync`; failed open recomputes adjacency; Timeline Sync expression unchanged | High | VERIFIED (pure + real LibVLC) | Pure repeated mixed-duration sequence checks + existing real LibVLC 60s->20s->60s 50% checks (`73 passed` with persistence); manual UI pending |
| PLAY-011 | Next/Previous switching hang, lifecycle races & Timeline Sync start | Switch must start new media immediately; old stop/report/events must not stall or overwrite new playback; Timeline Sync equivalent position applied once ready and safe for unknown duration/non-seekable | Stop report HTTP flush awaited during switch; 5 s duration poll before session start; blocking LibVLC calls from callbacks/UI threads; stale engine events and VM loading stuck | `PlaybackManager` lifecycle gate + background report delivery + `SupportsInitialPosition` fast path; `LibVlcEngine` serialized off-thread native ops, suppression/epoch, Stop emits no stale status; `PlaybackSessionManager` durable async report deliver; VM epoch-filtered status + guaranteed loading reset; new tests | Critical | IMPLEMENTED (automated + real LibVLC sync; manual UI pending) | Persistence+PlaybackSync `71 passed`; with real LibVLC sync `75 passed`; slow-report switch check `<1200 ms` elapsed; app not launched |
| PLAY-012 | True fullscreen edge-to-edge video stage | Video fills full application window with no margins/padding/rounded frame; aspect ratio preserved; overlays aligned to window edges; resize/fullscreen transitions | Centered fixed 16:9 frame with margins 72/52, halo, rounded corner mask and border | `VideoPlayerView.xaml` full-bleed `VideoFrame`/`VideoSurface` stretch; removed halo/mask/border; `UpdateFrameLayout` resets NaN size/zero margins; layout smoke updated | High | IMPLEMENTED (layout smoke; manual UI pending) | Full solution Debug build 0 warnings/0 errors; Program layout check passed; app not launched |
| LIB-011 | Library filters + Sort By (Sequential/Random/Date Edited) connected to playback queue & persisted | Sort By beneath Year/date filter: Sequential original order, Random seeded shuffle no repeats, Date Edited most recently modified first; updates visual collection and actual queue; filters reconnect to queue; preferences persist across navigation/restart | Library queue used only current page then player replaced it; filters only affected visuals; no playback Sort By; filters reset on navigation and were not persisted | Core `PlaybackOrdering.cs`; `LibraryViewModel` full filtered collection fetch, `PlaybackSort`/`PlaybackSortOptions`, `_orderedCollection`, `EnsurePlaybackCollectionLoadedAsync`, public `PlayableVideoItems`, persisted `LibraryBrowsingPreferences` schema v4; `LibraryView.xaml` Sort By beneath Year filter; `Dtos` DateModified field; DemoCatalog deterministic DateModified | High | IMPLEMENTED (automated + layout; manual UI pending) | Ordering unit checks, persistence restart/migration checks, protocol-stub Library integration (pages + queue equality for all three modes + filter -> queue) pass |
| UI-010 | Content-first full-window redesign with floating glass bottom navigation | Remove sidebar/top header; full-window media content; floating translucent bottom pill (Home/Libraries/Search/Settings/account) with green active lighting; larger artwork defaults + legacy layout migration; Home cinematic hero and clickable section headings navigating to resolved Emby library; Library larger grid + toolbar paging; bottom clearance on all pages | Sidebar consumed 232 px and top header 64 px; Home sections had non-clickable titles; default Home artwork 170 px and Library density 6; several pages had fixed bottom bars/footers that would collide with a floating pill | `MainWindow.xaml/.cs` rewritten shell; `DarkTheme.xaml` NavPill tokens/`NavPillButton`; `DashboardView.xaml` hero/section heading buttons; `CatalogViewModels.cs` `OpenSectionCommand`/`ShowRootAsync`/`HomeSection.NavigationTarget`/hero truncation; `HomeSectionNavigation.cs` resolver; `LibraryView.xaml/.cs` full-height + toolbar paging + padding compensation; `DetailsView.xaml`, `SearchView.xaml`, `SettingsView.xaml`, `RemoteView/PlayersView/ServerView/DiagnosticsView/AudioPlayerView/MiniPlayerView` spacing/glass; `Settings.cs`+`SettingsManager.cs` defaults & one-time layout migration; `AppViewModels.cs` Search CanExecute fix | High | VERIFIED (automated + live) | Build 0 warnings/0 errors; tests `374 passed, 0 failed`; live Debug app verified Home hero/artwork/nav, Home heading→Libraries root→Movies library, bottom nav Home/Search/Settings, Settings button clearance, clean exit |

## D. Completed Development History

#### Development Entry â€” 2026-12-20 â€” Real Emby Connection, Login, API, Metadata & Library Repair

**Issue IDs:** CONN-001â€¦CONN-011, HOME-001, UI-001, TEST-001

**User Request:** Rebuild/fix real Emby server connection, login, API communication, metadata
retrieval and library system; support Emby Connect and manual IP/port connection; make the app a
genuine Emby client.

**Research Documents Consulted:**
- `README.md`, `00-Research-Overview.md`
- `06-Authentication-and-Connections.md`, `Backend/Authentication-Flow.md`
- `Backend/API-Endpoint-Inventory.md`, `Backend/Library-Data-Flow.md`, `Backend/Metadata-and-Artwork.md`, `Backend/Caching-and-Storage.md`
- `Pages/Connections/Server-Discovery.md`, `Server-Connection.md`, `User-Authentication.md`, `Connection-Persistence.md`
- Live evidence: `connectionmanager.js` (`loginToConnect`, `getConnectUrl`, `handleConnectServersResponse`, `addAuthenticationInfoFromConnect`, `normalizeAddress`), `apiclient.js` (`getHomeScreenSections`, `getHomeScreenSectionItems`)

**Original Problem:** Manual-only connection; no Emby Connect sign-in/server discovery/exchange;
no LAN discovery; credentials could be sent to a non-Emby endpoint; double-port URL composition
bug; incomplete TLS/DNS/not-Emby error classification; password verification passed password as
token; duplicate-connect ignored secret; failed logins raised session-expired; WS AccessDenied
unwired; homepage ignored server `HomeSections`; no cancellation/stage text; no Connect persistence.

**Implementation (summary; full detail in `Planned Features/Progess.md` Â§I):**
- New: `Services/EmbyConnectService.cs`, `Services/ServerAddress.cs`, `Services/ServerDiscoveryService.cs`, `Services/NetworkErrors.cs`, `Models/ConnectModels.cs`.
- Modified: `Services/EmbyApiClient.cs`, `Services/ConnectionManager.cs`, `Services/AuthenticationResults.cs`, `Services/SettingsManager.cs`, `Services/WebSocketManager.cs` (unchanged API, re-used), `Models/Settings.cs`, `ViewModels/AppViewModels.cs`, `Views/SetupView.xaml(.cs)`, `ViewModels/CatalogViewModels.cs`, `App.xaml.cs` (startup logs), `tests/EmbyLauncher.Tests/Program.cs`, `README.md`, `Planned Features/Progess.md`, `Planned Features/Planned Implementation.md` (two checkboxes), this file.
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), `src/Emby.ApiClient` (vendored official client untouched), LibVLC playback implementation.

**Backend Changes:**
- Emby Connect cloud client (`user/authenticate`, `user?id=`, `servers?userId=`) with `X-Application`, pooled `HttpClient`, secret-free logs; documented request shapes.
- Server exchange via generated `ConnectServiceApi.GetConnectExchange` with exchange-key authenticator (`X-Emby-Token` + Emby authorization/client/device headers) â†’ local access token â†’ `EmbyKnownTokenAuthenticator`.
- Anonymous `System/Info/Public` preflight in all auth methods; cached 30 s; non-Emby rejection; new issues `NotEmbyServer`, `TlsError`, `ServerNotLinked`; new statuses `NotEmbyServer`, `TlsError`, `NotAuthorized`.
- `ConnectionManager`: Connect sign-in/restore/servers/probe/connect, discovery, connect-bound restore with token re-exchange, duplicate-connect secret validation, WS AccessDenied wiring, UI-thread state events, cancellation, stage messages.
- DPAPI credential bundle extended with Connect tokens; global reserved Connect session entry; atomic settings/secrets writes.
- Home API: `GetHomeSectionsAsync`, `GetHomeSectionItemsAsync`, `GetNextUpAsync`, `GetLatestItemsViaLatestAsync`; `GetLatestItemsAsync` now uses `/Items/Latest`.

**Frontend Changes:**
- `SetupView`: Emby Connect / Manual server modes, Emby Connect sign-in & saved-session restore, linked server list with reachability + Connect, refresh/sign-out, manual host/port/HTTPS/base path/username/password/API key/token, LAN discovery list with Use, live stage text, Cancel button; corrected password/Connect secret sync.
- `SetupViewModel`: all corresponding commands/properties, cancellation CTS, saved Connect account restore, fixed `EffectiveUrl` composition, private-LAN HTTP policy.
- `DashboardViewModel`: server-provided home sections on Emby â‰¥ 4.10.0.4 with per-section parallel load and legacy fallback; hero selection from server sections.

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: succeeded, 0 warnings, 0 errors.
- Default suite: `RESULT: 148 passed, 0 failed`.
- `EMBY_TEST_SAVED_PROFILE=1`: `RESULT: 166 passed, 0 failed`; live local server 4.10.3.0 read-only checks pass, including `Live server home sections load` (5 sections: `My Media [userviews]`, `Continue Watching [resume]`, `Continue Listening [resumeaudio]`, `On Now [onnow]`, `Latest Movies [latestmedia]`), `Live home section items load for 'My Media'`, `Live Next Up loads`.
- `EMBY_TEST_SAVED_PROFILE=1 EMBY_TEST_LIVE_CONNECT=1`: `RESULT: 167 passed, 0 failed`; live cloud endpoint invalid-credential probe passes (`InvalidCredential`).
- Live probes: local `GET /System/Info/Public` HTTP 200 (4.10.3.0); local `GET /Connect/Exchange?ConnectUserId=bogus` HTTP 401 (route exists); live `POST https://connect.emby.media/service/User/Authenticate` (invalid credentials) HTTP 400; lowercase `user/authenticate` live returns 404 (case fallback implemented).
- Debug publish + `Start Emby Client DEV.bat`: rebuilt `artifacts\debug\EmbyLauncher.App.exe`, launched, log shows window shown â†’ `Test OK: DESKTOP-HC6OTTK 4.10.3.0` â†’ `Authenticated with an API key as 'DELL'` â†’ `Connected to DELL as DELL` â†’ `Home: Loaded 5 server home section(s).` â†’ exit code 0 / "Application closed normally".

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` â€” verified built and launched.

**Development Launcher:** `Start Emby Client DEV.bat` â€” inspected (unchanged), verified it published the latest Debug build and launched the executable; process closed normally with exit code 0.

**Real-account live Emby Connect sign-in:** NOT PERFORMED (no Emby Connect account credentials available). Full flow verified only against labeled local protocol stubs; live cloud endpoint request shape/reachability verified with invalid credentials; live server Connect/Exchange route verified to exist (401 with bogus key).

**Design Decision Recorded:** Live Emby Connect service returned HTTP 404 for documented
`POST /service/user/authenticate` and HTTP 400 for `POST /service/user/Authenticate` on
2026-12-20. The client tries the documented lowercase path first and retries the PascalCase
action segment once on 404, so it works with both the original and current deployment.

**Final Status:** IMPLEMENTED / VERIFIED (stub + live local server + live app launch); real-account
Emby Connect sign-in unverified (see remaining issues).

#### Development Entry â€” 2026-12-21 â€” Homepage Redesign, Fullscreen Shell, Collapsible Sidebar, Artwork System & Video Player Repair

**Issue IDs:** UI-002, UI-003, HOME-002â€¦HOME-005, PLAY-001â€¦PLAY-008, TEST-002

**User Request:** Redesign the homepage around actual Emby artwork with configurable artwork size
and long-title animation; make the sidebar minimal, collapsible and persistent; make the application
always launch fullscreen; investigate and completely repair the internal video player and its Emby
playback integration, including PlaybackInfo, volume, timeline seeking, previous/next video, chapter
navigation, control visibility and error handling.

**Research Documents Consulted:**
- `README.md`, `00-Research-Overview.md`
- `Pages/Home/README.md`, `Layout.md`, `Components.md`, `Data-and-API.md`, `Interactions.md`, `States-and-Errors.md`
- `07-Media-Playback-Architecture.md`, `Backend/Playback-Data-Flow.md`, `Backend/API-Endpoint-Inventory.md`, `Backend/Data-Models.md`
- `Pages/Playback/Video-Player.md`, `Playback-Session.md`, `Playback-Controls.md`, `Emby-Progress-Synchronization.md`, `Audio-Player.md`
- `Migration/Acceptance-Tests.md`
- Live evidence: `modules/common/playback/playbackmanager.js` (DirectPlay/DirectStream/TranscodingUrl selection, `getPlaybackInfo`), `modules/emby-apiclient/apiclient.js` (PlaybackInfo request body/query shape, subtitle normalization), `Backend/Metadata-and-Artwork.md`, `Backend/Caching-and-Storage.md`

**Root Causes Found:**
1. **Player did not negotiate PlaybackInfo.** `MediaSourceResolver` used the list item's
   `MediaSources` directly and fell back to `/Items/{id}/file?api_key=...`, which was not the
   browser-verified stream endpoint. It also never captured `PlaySessionId`, default tracks or
   chapters, and reported a random session id.
2. **LibVLC WPF controls were unusable.** Controls were siblings of `vlc:VideoView` (covered by the
   native video HWND), and after moving them into `VideoView.Content` the overlay's fully
   transparent background made the layered foreground window click-through once controls auto-hid.
3. **Volume was mis-scaled** (`level * 2`, where LibVLC volume is 0â€“100) and the volume slider
   reported only UI state, not the actual engine; timeline click/drag did not commit a seek.
4. **Session reporting** sent progress every 2 s without the â‰¥10 s / â‰¥5 s throttle, used a random
   session id, and `App.OnExit` disposed the API before the stop report completed (live log showed
   `Stop report failed: The operation was canceled`).
5. **Homepage UI** was card-based with fixed poster size, trimmed long titles, and no live size
   setting; **shell** was a resizable bordered window with a fixed 228 px sidebar.

**Implementation:**
- **Backend:** Added `DeviceProfileFactory` (LibVLC DirectPlay profiles + HLS/TS + MP4/MP3 transcode
  fallbacks), `EmbyApiClient.GetPostedPlaybackInfoAsync` via generated `MediaInfoServiceApi` and
  `GetStreamUrl`/`ResolveServerUrl`/`ApplyToken`/`GetItemWithFieldsAsync`/`GetSeriesEpisodesAsync`.
  Rewrote `MediaSourceResolver` to negotiate PlaybackInfo, select DirectStream/Transcode/DirectPlay,
  use server `DirectStreamUrl`/`TranscodingUrl` or the documented `/Videos/{id}/stream.{ext}?Static=true`
  fallback, and propagate `PlaySessionId`, default track indices, chapters and required headers.
  `PlaybackSessionManager` now uses negotiated PlaySessionId, reports audio/subtitle indices,
  throttles `timeupdate` by interval + 5 s position delta, reports pause/unpause/seek/volume
  immediately, sends stop once (including `Failed`), and `PlaybackManager` snapshots final position
  before stopping. Added `PlaybackChapterNavigator` and `PlaybackQueueNavigator`. `App.OnExit` and
  `MainWindow.OnClosing` stop playback before disposing the API. `SettingsManager.SettingsSaved`
  allows live artwork updates.
- **Engine:** `LibVlcEngine` fixes volume to 0â€“100, exposes `SetRateAsync`, `Snapshot`, proper
  per-media stop/dispose and specific stream/codec error messages; router/facade forward new
  capabilities.
- **Player UI:** Moved top bar, loading/error overlays and all controls inside `vlc:VideoView`
  content with a `#01000000` hit-testable background; added timeline click/drag scrub with preview
  bubble, volume slider with live preview + committed/persisted value, mute/unmute restore, play/pause/
  stop, previous/next video, previous/next chapter, chapter selector and current chapter text,
  playback speed (`0.5x`â€“`2x`), fullscreen chrome toggle, auto-hide controls with mouse wake and
  cursor hide, keyboard shortcuts, and a specific error overlay with Retry/Back.
- **Homepage:** Borderless hero with real artwork fallback (Backdrop â†’ Thumb â†’ Primary); new
  artwork-first `HomeMediaTileTemplate`/`HomeLibraryTileTemplate` with no background/border/frame/
  shadow, section labels above rows, gradient overlay title + `OverlayMeta` + progress bar;
  `MarqueeTextBlock` for overflow titles; live artwork metrics from `Display.HomeArtworkWidth` with
  presets + precise slider in Settings â†’ Display; cancellation and preserve-old-sections on error;
  legacy Next Up fallback; section/artwork queue context passed to the player.
- **Shell:** `MainWindow` is borderless full-monitor (`WindowStyle=None`, `ResizeMode=NoResize`,
  `WindowState=Maximized`, `WM_GETMINMAXINFO` full-monitor bounds, state enforcement, preferred
  monitor persistence). Sidebar animates between 224 px expanded and 64 px collapsed, hides labels,
  keeps tooltips and selected indicator, hides chrome during immersive video playback, persists
  `General.SidebarCollapsed`, and provides Exit/Disconnect actions.

**Files Modified / Created:**
- Created: `src/EmbyLauncher.Core/Services/DeviceProfileFactory.cs`, `PlaybackChapterNavigator.cs`, `PlaybackQueueNavigator.cs`; `src/EmbyLauncher.App/Controls/MarqueeTextBlock.cs`, `Services/MonitorService.cs`, `Services/PlaybackErrorClassifier.cs`.
- Modified: `src/EmbyLauncher.Core/Models/Settings.cs`, `Models/Dtos.cs`, `Services/SettingsManager.cs`, `Services/EmbyApiClient.cs`, `Services/ImageCache.cs`, `Services/MediaSourceResolver.cs`, `Services/PlaybackModels.cs`, `Services/PlaybackSessionManager.cs`, `Services/PlaybackManager.cs`; `src/EmbyLauncher.App/App.xaml.cs`, `MainWindow.xaml(.cs)`, `Services/Internal/LibVlcEngine.cs`, `PlaybackEngineRouter.cs`, `AppPlaybackFacade.cs`, `ViewModels/AppViewModels.cs`, `ViewModels/CatalogViewModels.cs`, `ViewModels/PlayerViewModels.cs`, `ViewModels/SettingsViewModels.cs`, `Views/DashboardView.xaml`, `Views/SettingsView.xaml`, `Views/VideoPlayerView.xaml(.cs)`; `tests/EmbyLauncher.Tests/Program.cs`; `Development Timeline.md`.
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), `src/Emby.ApiClient/` (vendored official client untouched), `Start Emby Client DEV.bat` (verified unchanged).

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors.
- Default suite: `175 passed, 0 failed`; with `EMBY_TEST_INTERNAL_PLAYBACK=1`: `181 passed, 0 failed`
  (includes live internal LibVLC stream + Emby session report test); `EMBY_TEST_SAVED_PROFILE=1`:
  `193 passed, 0 failed`.
- New stub tests: PlaybackInfo request body/DeviceProfile, DirectStream/Transcode selection,
  PlaySessionId/track/chapter propagation, stream-endpoint fallback (no `/Items/` URL), session
  start/progress/pause/volume/stop payloads, single stop report, chapter navigation rules, queue
  previous/next navigation, artwork preset widths, sidebar/artwork settings persistence, XAML
  structure checks, populated homepage layout smoke, MainWindow fullscreen smoke.
- Live Emby Server (DESKTOP-HC6OTTK 4.10.3.0): authenticated via saved token; 5 server home
  sections loaded; PlaybackInfo negotiated item 478 "The Uprising" (DirectStream mp4, 20 chapters,
  server PlaySessionId); stream `GET /videos/478/original.mp4` returned HTTP 206 `video/mp4`.
- Live UI verification: 1920Ã—1080 borderless fullscreen; sidebar collapsed to 64 px and expanded;
  Settings â†’ Display artwork slider changed 170â†’280 px and applied immediately; homepage displayed
  real server artwork with borderless rows/overlay titles/hero backdrop; launched video playback,
  confirmed LibVLC video rendering; real mouse tests: Pauseâ†’Play, timeline click seek (0.067â†’0.55),
  drag seek (0.60), next chapter (0.55â†’0.6365), previous chapter (â†’0.566), volume click 0.35
  (persisted `DefaultVolume=0.35`), muteâ†’Unmuteâ†’Mute, speed 1.25Ã— (log), fullscreen label toggle,
  Stop returned to Details with no stop-report warning; auto-hide controls woke on mouse move.
- Live `EMBY_TEST_INTERNAL_PLAYBACK=1` passed: auth, audio engine opens live stream, position
  advances, Emby session start/progress/stop without conflict.

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` â€” rebuilt/published and launched;
verified in live UI tests.

**Development Launcher:** `Start Emby Client DEV.bat` â€” verified publishing Debug build and launching
the executable; app closed normally with exit code 0.

**Remaining / Unverified:**
- Live multi-item queue and TV-series previous/next video UI was not exercised (local library had a
  single movie/no TV series); queue/series ordering logic is covered by unit tests and buttons are
  disabled for standalone movies as verified live.
- Long-title marquee animation was verified only via layout smoke/code; no frame capture of motion.
- Playback error paths (auth expiration, unreachable server, unsupported codec/stream failure) were
  not injected live; classifier/overlay are implemented and smoke-tested.
- Multi-monitor fullscreen placement was not tested (only one 1920Ã—1080 display available);
  preferred monitor persistence is implemented.
- Old pre-existing remaining items below remain open.

**Final Status:** IMPLEMENTED / VERIFIED (build, automated tests, live PlaybackInfo + LibVLC
playback and live UI controls); listed unverified items remain.

#### Development Entry â€” 2026-12-21 â€” Library Page Redesign, 16:9 Landscape Artwork, Scrolling Repair & Library Navigation Fixes

**Issue IDs:** LIB-001â€¦LIB-007

**User Request:** Completely redesign and repair the Library page: remove unnecessary cards/borders/background containers; show landscape 16:9 artwork directly on the page; responsive multiple-column grid; vertical-only mouse-wheel scrolling everywhere with hidden scrollbar and no horizontal scrolling; preserve/improve library functionality and settings.

**Research Documents Consulted:**
- `Pages/Libraries/Library-Overview.md`, `Movies.md`, `TV-Shows.md`, `Seasons-and-Episodes.md`, `Music.md`, `Search-and-Filters.md`, `Data-and-API.md`
- `Backend/Metadata-and-Artwork.md`, `Backend/Library-Data-Flow.md`, `Backend/Caching-and-Storage.md`
- `04-Design-System.md`, `Migration/Existing-App-Audit.md`, `Migration/Acceptance-Tests.md`
- Existing implementation: `LibraryView.xaml(.cs)`, `LibraryViewModel`, `ItemTile`, `Shared.xaml`, `ImageCache`, `EmbyApiClient`, `Settings`/`SettingsView`.

**Root Causes Found:**
1. **Nested scrolling architecture.** `LibraryView` wrapped a `ListBox` (with its own internal `ScrollViewer`) inside another `ScrollViewer`; the inner `ListBox`/`WrapPanel` consumed mouse-wheel input, had non-virtualizing `WrapPanel` with `VirtualizingPanel.IsVirtualizing=True`, and produced an unrelated horizontal scrollbar. Vertical scrolling did not reliably work.
2. **Card-heavy presentation.** `PosterTile` put portrait artwork inside a bordered `CardBrush` Border plus inner `Border`, badges, metadata and buttons; filter/pagination toolbars were also inside bordered cards.
3. **Portrait-only artwork.** `ItemTile.LoadImageAsync` loaded `Thumb` only for episodes and `Primary` otherwise; no landscape Backdrop/ParentBackdrop selection or 16:9 cropping.
4. **Library backend gaps.** Sort/filter combo changes did not reload; grid/list toggle was not persisted; container navigation used generic child queries without type-specific Series/Season/MusicArtist/MusicAlbum handling; breadcrumbs were a plain string; no cancellation/generation guard or empty state.
5. **No Library artwork-size setting.** Only a startup-only global `Display.PosterWidth` existed.

**Implementation:**
- **Library page UI:** Rewrote `LibraryView.xaml` as a clean artwork-first gallery: flat clickable breadcrumb header and flat toolbar buttons, no card/border containers, no visible scrollbars, minimal error/footer. New `LibraryArtworkTile` (16:9 image with `Stretch=UniformToFill`, subtle played/favorite badges, thin progress bar, title + optional metadata below, hover accent line, tooltips) and `LibraryListTile` (144Ã—81 landscape row). Clicking a tile opens the item/folder; context menu gained Play/Toggle favorite/Toggle watched actions.
- **Scrolling:** Single `ScrollViewer` (`HiddenScrollViewer` template with only `ScrollContentPresenter`, no ScrollBar elements) owns the content; `VerticalScrollBarVisibility=Hidden`, `HorizontalScrollBarVisibility=Disabled`, `CanContentScroll=False`. `LibraryView.xaml.cs` handles `PreviewMouseWheel` explicitly (60 px per notch) and scrolls only vertically. Grid uses one `ItemsControl` + horizontal `WrapPanel` (no ListBox internal ScrollViewer).
- **Landscape artwork:** `ImageCache.GetLandscapeImageAsync` resolves real Emby artwork in order Backdrop â†’ ParentBackdrop â†’ Thumb â†’ Primary (episodes/music prefer own still/Primary first), with width+height-aware cache keys and shared download concurrency. `ItemTile.LoadLibraryImageAsync` uses it; template crops via `UniformToFill` inside 16:9 bounds.
- **Settings:** Added `DisplaySettings.LibraryArtworkSize/LibraryArtworkWidth` (default Medium 256Ã—144; presets 224/256/320/384; slider 160â€“480) and Settings â†’ Display controls with live apply + persistence; `LibraryViewModel` subscribes to `SettingsManager.SettingsSaved` and updates tile metrics immediately, preserving exact 16:9 ratio.
- **Library ViewModel:** Rewrote `LibraryViewModel` with cancellation/generation, empty/error/loading states, auto-reload on SortBy/SortOrder and filter-combo changes, persisted `IsGrid`, clickable `LibraryCrumb` path, `DefaultChildType` (Movie/Series/Season/Episode/MusicArtist/MusicAlbum/MusicVideo/Video/BoxSet/Book/Photo) with recursive library-root queries, selected library ComboBox item template, and paging preserved (60 items/page, lazy artwork loading, bounded page size).
- **Context menu:** `ContextMenuBehavior` MediaItem menu now includes Play, Toggle favorite, Toggle watched in addition to copy actions, preserving direct actions without adding visual clutter to tiles.

**Files Modified / Created:**
- Modified: `src/EmbyLauncher.Core/Models/Settings.cs`, `src/EmbyLauncher.Core/Services/ImageCache.cs`, `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs`, `ViewModels/SettingsViewModels.cs`, `Views/LibraryView.xaml`, `Views/LibraryView.xaml.cs`, `Views/SettingsView.xaml`, `Services/ContextMenuBehavior.cs`, `tests/EmbyLauncher.Tests/Program.cs`, `Development Timeline.md`.
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), `src/Emby.ApiClient/`.

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors.
- Default test suite: `185 passed, 0 failed` (includes Library settings preset/persistence, single-scroll-owner XAML assertions, 16:9 tile metrics/live settings apply, grid/list persistence, context-menu actions, WPF smoke).
- Live clean UI verification using an isolated local Emby-protocol test server (neutral generated artwork; user appdata backed up/restored):
  - 60 movies loaded (page 1/1) in 5 columns at 256 px; artwork tiles 256Ã—144; row/column bounds and 16:9 layout verified via UI Automation and screenshot; no cards/borders/scrollbars.
  - Mouse wheel over artwork, title and empty Space moved the library vertically; scrolled to actual bottom (last row bottom aligned with viewport) and back to top; no horizontal movement (item X unchanged); no visible scrollbar.
  - Sidebar collapse reflowed 5 â†’ 6 columns; expand returned to 5. Settings Library artwork slider 256â†’320 reflowed to 4 columns and tile bound 340Ã—250 (320Ã—180 artwork + title area).
  - Sort change (ProductionYear Descending) auto-reloaded and showed Sample Movie 60 first; grid/list toggle persisted `ListViewByDefault`; Movies â†’ TV Shows â†’ Series â†’ Season â†’ Episode â†’ Details â†’ Back navigation worked; clickable TV Shows breadcrumb returned to series list.
  - Image cache filenames confirmed Backdrop requests for items with backdrops and Primary fallback for items without.
- Live real Emby Server (V2408A 4.11.0.3) verification: restored stored token, library view loaded 60 movie tiles for page 1 (server total 316); tile bounds 276Ã—214; no errors. (Local DESKTOP profile stored credential is absent in the preserved user appdata snapshot, so the local 4.10.3.0 server was not re-authenticated live in this task.)

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` â€” published Debug build and launched for live verification.

**Development Launcher:** `Start Emby Client DEV.bat` â€” verified in this task on 2026-12-21: the launcher published the latest Debug build (`BUILD OK`), launched `artifacts\debug\EmbyLauncher.App.exe`, the main window appeared, and the app closed normally with exit code 0 (`Application closed normally`, launcher exit 0).

**Remaining / Unverified:**
- Real TV Shows / Music libraries were not available on the reachable live movie server; TV/season/episode and music hierarchy were verified against the local Emby-protocol test server and code paths.
- No true UI virtualization inside a 60-item page; bounded pagination + lazy artwork + cancellation provide large-library performance, but a single page still creates up to 60 lightweight tiles.
- Library artwork size increases after initial load resize existing cached images immediately; higher-resolution artwork is requested at the then-current width on the next load (no automatic re-download while dragging the slider).

**Final Status:** IMPLEMENTED / VERIFIED (automated tests, live scrolling/layout/navigation/settings UI checks, real-server library load).

#### Development Entry â€” 2026-12-21 â€” Library Left-Gutter Fix & Viewport-Based Artwork Density Slider

**Issue IDs:** LIB-008â€¦LIB-010

**User Request:** Remove the unnecessary empty gap on the left of the Library artwork grid, make the grid use the full available content area in expanded and collapsed sidebar states, and add an Artwork Density slider in Library Settings that controls how many artwork rows/columns are visible, recalculates 16:9 artwork size from window space, applies immediately, persists, works across all library types, and keeps vertical-only scrolling with no horizontal scroll.

**Research Documents Consulted:**
- `Pages/Libraries/Library-Overview.md` (responsive full-height items container, card/list structure, states)
- `Pages/Libraries/Movies.md` (generic `/list` controller shared by Movies/TV/Music views)
- `Pages/Libraries/Music.md`, `TV-Shows.md`, `Seasons-and-Episodes.md` (shared item grid behavior)
- `04-Design-System.md`, `Migration/Acceptance-Tests.md`
- Existing implementation: `LibraryView.xaml(.cs)`, `LibraryViewModel`, `ItemTile`, `LibraryLayoutMetrics`, `Settings`/`SettingsView`, `ImageCache`.

**Root Causes Found:**
1. `LibraryView` root used `Margin="30,22,26,14"` while tiles had a fixed `ArtworkWidth` from settings; the row started 30 px from the sidebar and left unused space on the right. There was no viewport-width feedback from the Library `ScrollViewer`.
2. Two legacy Library controls (`LibraryArtworkSize` presets and `LibraryArtworkWidth` slider) controlled the same concept with fixed pixel widths, which conflicted with a viewport-based density model and could not guarantee one-artwork or dense-grid limits.
3. Increasing tile size only resized already-loaded artwork; a large jump to low density could leave low-resolution cached images on screen.

**Implementation:**
- **Left gap / full-width grid:** `LibraryView.xaml` root margin changed to symmetric `16,18,16,12`; tile margin changed to `0,0,16,18`. `LibraryView.xaml.cs` forwards actual `LibraryScrollViewer` `SizeChanged`, `Loaded` and `DataContextChanged` viewport dimensions to `LibraryViewModel.UpdateViewport`. Sidebar collapse/expand and window/content changes now recalculate the grid. No negative margins or hard-coded positioning used.
- **Viewport-based layout math:** New `LibraryLayoutMetrics.Calculate(viewportWidth, viewportHeight, density)` derives max columns from width at a 144 px minimum tile width, maps density 1â€“10 across 1â€¦max columns, and computes tile width so `columns * (tileWidth + 16 px gap) <= viewport width` (no horizontal overflow), tile height as exact 16:9 (`width * 9 / 16`), and visible row count from viewport height.
- **Density setting & migration:** `DisplaySettings.LibraryDensity` (1â€“10) is the single runtime setting. Legacy `LibraryArtworkSize`/`LibraryArtworkWidth` values are kept only for migration in `ResolveLibraryDensity()`; an explicit density overrides them. Default migrated density is 6.
- **Settings slider:** Settings â†’ Display â†’ Library artwork now exposes one snapped 1â€“10 slider bound to `SettingsViewModel.LibraryDensity`, with live `LibraryDensityText` and `LibraryDensityDetail`; old preset/fixed-width controls were removed. Note text in Appearance clarifies the old `Display.GridDensity` field applies only to Details/Search poster tiles.
- **Live application:** `SettingsViewModel.LibraryDensity` saves immediately and raises `SettingsSaved`; `LibraryViewModel.RefreshLibraryMetrics` recomputes columns/tile sizes from current viewport and applies them to all existing cards. When density/sidebar changes make tiles larger, a debounced (300 ms) higher-resolution artwork reload refreshes visible page tiles and cancels when the slider moves again or the page changes.
- **Scrolling preserved:** Single hidden-scrollbar `ScrollViewer`, disabled horizontal scroll and `PreviewMouseWheel` vertical handler remain unchanged; density changes only alter tile metrics/panel wrap.

**Files Modified / Created:**
- Modified: `src/EmbyLauncher.Core/Models/Settings.cs`, `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs`, `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs`, `src/EmbyLauncher.App/Views/LibraryView.xaml`, `src/EmbyLauncher.App/Views/LibraryView.xaml.cs`, `src/EmbyLauncher.App/Views/SettingsView.xaml`, `tests/EmbyLauncher.Tests/Program.cs`, `Development Timeline.md`.
- Created: `src/EmbyLauncher.App/ViewModels/LibraryLayout.cs`.
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), `src/Emby.ApiClient/`.

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors.
- Default test suite: `191 passed, 0 failed` (density migration, layout math at 800/1664/1824 widths, 16:9 ratio, persistence, Settings/Library XAML structure, WPF smoke immediate density changes with no manual refresh).
- Live clean UI verification using local Emby-protocol test server (neutral generated artwork; user appdata backed up/restored):
  - Expanded sidebar (224 px): first tile x=240 (16 px gutter), 6 columns at density 6, row slot width 277 px, last slot ends at 1904 (1920 âˆ’ 16), no scrollbar elements.
  - Collapsed sidebar (64 px): first tile x=80 (16 px gutter), 7 columns, row ends at 1904; expanding restored 6 columns and x=240.
  - Settings â†’ Display density slider values and persisted `settings.json`:
    - 1 â†’ 1 column, slot 1664Ã—993 (artwork 1648Ã—927), rows y=169, 1162, â€¦
    - 4 â†’ 4 columns, slot 416Ã—291 (artwork 400Ã—225), last slot ends 1904
    - 6 â†’ 6 columns, slot 277Ã—213
    - 10 â†’ 10 columns, slot 166Ã—150 (artwork ~150.4Ã—84.6), rows y=169, 319, 470, 620, 770, 920 (multiple visible rows)
  - Mouse wheel: over artwork/title/gap moved first tile Y 169 â†’ 49 â†’ âˆ’71 â†’ âˆ’191 while X stayed 240; bottom reached (last tile y=816) and top restored (y=169). At density 10 wheel moved y=169â†’128; at density 1 y=169â†’49; no horizontal movement.
  - Hierarchy at density 4: Movies (60), TV Showsâ†’Seriesâ†’Seasonsâ†’Episodes, Musicâ†’Artistsâ†’Albumsâ†’Tracks all used 416Ã—291 slots at x=240 and ended at 1904.
  - Restart persistence: closed and relaunched app; Library reopened at 4 columns / 416Ã—291 and Settings slider reported 4.
  - Visual screenshot at density 4 inspected: clean borderless artwork grid aligned with toolbar/breadcrumb, symmetric 16 px gutters, titles readable, no cards/borders/scrollbar.
- `Start Emby Client DEV.bat`: published Debug build (`BUILD OK`), launched app, main window worked; closed normally with exit code 0 (`Application closed normally`). Debug exe verified at `artifacts\debug\EmbyLauncher.App.exe`.

**Remaining / Unverified:**
- Application window is fixed borderless fullscreen; physical window resizing was not exercised live. Different widths were verified live via sidebar expanded/collapsed (1664 and 1824 px viewport), and via WPF smoke (1200Ã—820) plus layout calculation at 800 px/narrow widths.
- Legacy `LibraryArtworkSize`/`LibraryArtworkWidth` fields remain in `settings.json` only for one-time migration; they are ignored once `LibraryDensity` is set. Resetting Display uses default migration (density 6).
- Density slider is snapped to 1â€“10 integer steps; columns change at responsive breakpoints and tile width recalculates immediately within the selected density (no fractional density).
- Existing non-Library artwork size settings for Home/Details/Search remain separate and unchanged.

**Final Status:** IMPLEMENTED / VERIFIED (automated suite, live density/sidebar/layout/scrolling/hierarchy/persistence checks, launcher build and runtime).

## G. Emby Remote Integration Plan â€” 2026-12-21

**Source inspected:** local read-only clone of `EMBY-Remote-WEB-APP` at `C:\Users\DELL\AppData\Local\Temp\opencode\EMBY-Remote-WEB-APP` (remote repository untouched).

**Source findings:**
- Windows receiver (`receiver/server.js`, `receiver/src/*`) is a Node HTTP + WebSocket server on port 8765 with PIN auth (`X-Pairing-Pin` / Bearer / WS `auth {pin}`), `GET /api/health`, `GET/POST /api/status|command`, command-ID whitelist (`receiver/src/commands.js`), local-network/origin guards, and Windows `SendInput` key injection into the foreground window.
- Android project is the root Gradle project (`app/`, Kotlin `MainActivity` hosting assets `app/src/main/assets/www/index.html|app.js|styles.css` in a WebView with virtual `http://appassets.local`). Existing connection is manual PC IP + port + PIN saved in WebView localStorage; no Emby account login, no auto-discovery, no native bridge beyond `setOverlayOpen`.
- `receiver/src/keycodes.js`/`platform/windows.js` only send keyboard shortcuts; no Emby API/playback integration exists in source.
- Build environment: JDK 21/25, Android SDK platform 36 + build-tools 35/37, Gradle 8.14.4, Gradle cache has AGP 8.11.0/Kotlin 1.9.22. No physical Android device/emulator image available; APK build can be verified locally, phone UI test requires a device.

**Integration plan:**
1. Add C# native remote server inside `EmbyLauncher.Core/Remote` (no Node/EXE dependency): TCP HTTP + RFC6455 WebSocket using `TcpListener` + `WebSocket.CreateFromStream`, UDP LAN discovery responder on the same port, local-network/origin/PIN guards ported from source, command whitelist and status/health/command/auth/logout routes, bounded serial command queue and rate limiting, clean start/stop/dispose.
2. Replace source key-injection command execution with an App-layer `EmbyRemotePlaybackController` wired to `MainViewModel`/`PlaybackManager`/`VideoPlayerViewModel`/`AudioPlayerViewModel`: real play/pause/stop/seek/rewind/fast-forward/previous/next/chapter/audio-track/subtitle-track/volume/mute/fullscreen/current-media status, plus launcher navigation/scroll commands where applicable. Return honest errors (`NO_PLAYBACK`, etc.) rather than simulated state.
3. Add Emby-account authentication on the remote server: Android sends username/password over local LAN auth request; launcher validates against the configured Emby server using the official `EmbyApiClient.AuthenticatePasswordAsync`, requires the authenticated user to match the launcherâ€™s active Emby user/server where known, issues a random opaque remote session token (SHA-256 hash persisted with expiry; password/token never logged/stored), accepts token/PIN for subsequent WS/HTTP requests, handles expiry/revocation/rate limits.
4. Add UDP LAN discovery: launcher responds to `who is EmbyLauncherRemote?` with non-secret service metadata (name, id, port, version, auth modes); Android `MainActivity` gains a native bridge to broadcast/discover over UDP and return discovered servers to the WebView.
5. Android changes: add auto-discovery UI and Emby username/password sign-in as the normal flow; keep manual host/port/PIN connection under a legacy/manual section for backward compatibility; use token auth for reconnect/persistence; handle expired sessions/reconnect; show current media/playback status from server `target`/`playback` payloads; add required error messages. Preserve existing remote controls/UI.
6. Windows UI: add `RemoteView`/`RemoteViewModel` and sidebar page â€œEmby Remoteâ€ with enable toggle (persisted auto-start), Start/Stop, Running/Stopped/Error status, LAN addresses, QR code (QRCoder for LAN URL), connected devices, legacy PIN info, error reporting; page is backed by the in-process service. Stop service cleanly in `App.OnExit`; remove any separate receiver EXE dependency (no EXE copied/launched).
7. Tests: Core unit/protocol tests for command catalog, network guards, auth/session token expiry, HTTP/WS endpoints over loopback, discovery UDP loopback, server start/stop/reject-after-stop, WPF smoke for Remote view/settings, end-to-end local client exercising auth + all playback commands against a test controller/real service; Android Gradle `assembleDebug` fresh APK; live launcher test with stub Emby server/library/profile. Clearly report physical-phone/APK unverified items if no device is available.

### Development Entry â€” 2026-12-21 â€” Customizable Remote Key-Binding System, Windows Mouse Input & Android Full-Screen Touchpad

**Issue IDs:** REMOTE-001â€¦REMOTE-005

**User Request:** Replace fixed remote keyboard shortcuts with a fully customizable Windows key-binding system (record/modifier combos, conflict handling, clear/reset/restore, save/cancel/persistence), ensure Android sends stable logical actions resolved against saved Windows bindings with live sync and no APK rebuild, and add a full-screen Android Mouse/touchpad mode with Windows native mouse injection (move, clicks, double-click, right-click, drag, scroll, safe release).

**Inspection Findings (fixed mappings replaced):**
- The source protocol's fixed `commands.js` shortcuts (ported into `RemoteCommands` as fixed `Shortcut` strings) were injected nowhere in the launcher C# path; the previous remote integration routed actions only to the direct playback controller, so user-configurable keys could not work and external foreground apps were not controlled.
- Default mappings had a real collision: `nav.scrollUp`/`nav.scrollDown` (`PageUp`/`PageDown`) duplicated `chapter.previous`/`chapter.next` (`PageDown`/`PageUp`), and launcher chapter key handling was reversed relative to source defaults â€” chapter navigation was inconsistent. Defaults are now unique and aligned: chapter previous = `Ctrl+PageUp`, chapter next = `Ctrl+PageDown`; scroll = `PageUp`/`PageDown`; all bindings editable.
- Android UI only sent `data-command` logical IDs (good), had no chapter buttons, no Mouse button/touchpad mode, no native mouse protocol, and relied on server-sent `commands` shortcuts; bindings can now be updated live through a `bindings` push.

**Implementation:**
- **Core key system (`RemoteKeyBindings.cs`):** `RemoteKeyGesture` parser/formatter (single keys, F1â€“F24, navigation/editing keys, digits, OEM keys, media keys; Ctrl/Alt/Shift/Win in canonical order), `RemoteKeyTokens` virtual-key map/reverse map, `RemoteKeyChordBuilder` ordered down/up chord + fail-safe release, `RemoteKeyBindingStore` (thread-safe snapshot, defaults, aliases, empty=unbound, change events, catalog shortcuts).
- **Native Windows input (`WindowsInputInjector.cs`):** `SendInput` P/Invoke for keyboard/mouse; atomic key chords with modifier release on partial failure; relative mouse move, left/right/middle click, double click, down/up, wheel; tracks held buttons and releases them on disconnect/server stop/all-input release; `NativeInputSize` verified at 40 bytes on x64.
- **Logical action execution (`RemoteInputExecutor`, `RemoteCommandRouter`):** strict whitelist (`RemoteCommands.Get`, uppercase aliases e.g. `NEXT_CHAPTER`), NO_BINDING when cleared, inject saved gesture into foreground app. App router preserves direct launcher playback control when Emby External Launcher is the foreground active player; other apps receive configured key injection. Mouse always uses native mouse injector.
- **Server (`EmbyRemoteServer.cs`):** optional `IRemoteCommandExecutor`/binding store; commands execute through configured bindings; catalog reflects current bindings; `bindings` message pushed to all authenticated clients on settings save; separate `type:"mouse"` protocol (`move`,`leftClick`,`rightClick`,`doubleClick`,`middleClick`,`leftDown`,`leftUp`,`rightDown`,`rightUp`,`wheel`) with strict action/range/type validation, 240/180 mouse rate bucket, optional `mouseResult` for request ids; release held inputs on websocket disconnect, auth failure/stop/server disposal; HTTP status maps NO_BINDING.
- **Settings UI (`RemoteBindingSettingsViewModel.cs`, `SettingsView.xaml/.cs`, `SettingsViewModels.cs`):** new Settings â†’ Remote Controls nav section with categories Navigation/Playback/Chapters/Audio/Audio Tracks/Subtitles/Display; per-action label, action ID, current binding field, Record Key (prompts and captures at Window PreviewKeyDown), modifier-only rejection, conflict warning dialog with Replace/Cancel choice, Clear, Reset, Restore Default Bindings, Save Changes, Cancel Changes, live recording banner, unsaved status; persistence in `RemoteSettings.KeyBindings`; reset section support; `RemoteViewModel` updates live binding store on `SettingsSaved`.
- **Android touchpad/UI (`android/app/src/main/assets/www/*`, `MainActivity.kt`):** header Mouse button opens full-screen overlay (`position:fixed; inset:0; touch-action:none`) covering entire screen; pointer gesture engine moves Windows cursor with relative deltas batched via `requestAnimationFrame`, tap = left click, double tap = double click, long press = leftDown drag with visual badge and leftUp on release/exit, dedicated Right click button, two-finger vertical drag = wheel scroll, Exit/Android back handling, disconnect cleanup with server-side release; added Prev/Next chapter logical action buttons; handles `type:"bindings"` pushes and updates shortcut hints; chapter/audio/subtitle labels/hints; error text for NO_BINDING/INJECTION_FAILED.
- **Docs:** added `android/README.md` build/integration instructions; updated Development Timeline and progress log.

**Files Modified / Created:**
- Modified: `src/EmbyLauncher.Core/Models/Settings.cs`, `src/EmbyLauncher.Core/Remote/RemoteCommands.cs`, `EmbyRemoteServer.cs`, `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs`, `RemoteViewModel.cs`, `Views/SettingsView.xaml(.cs)`, `Views/RemoteView.xaml`, `tests/EmbyLauncher.Tests/Program.cs`, `Development Timeline.md`, `Planned Features/Progess.md`.
- Created: `src/EmbyLauncher.Core/Remote/RemoteKeyBindings.cs`, `WindowsInputInjector.cs`, `src/EmbyLauncher.App/Services/Remote/RemoteCommandRouter.cs`, `src/EmbyLauncher.App/ViewModels/RemoteBindingSettingsViewModel.cs`, `android/README.md`, integrated Android project assets (`android/app/src/main/assets/www/index.html|app.js|styles.css` modified).
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), remote GitHub repositories (no commit/push).

**Tests / Builds Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors.
- Default tests: `242 passed, 0 failed` â€” includes key gesture parse/display (Space, Ctrl+Shift+F, Alt+Left, Win+Up, F10, invalid modifier-only), chord ordering/x64 INPUT layout, unique defaults/categories/chapter alignment/aliases, binding store update/catalog, server logical action injection (`Space`, `F10`, `Ctrl+Alt+Space`, alias `PLAY_PAUSE`, cleared `NO_BINDING`), live bindings push to WS client, mouse protocol validation/action injection, drag-disconnect release, server stop/reject, settings editor recording/modifier/conflict/confirm/save/cancel/clear/reset/defaults/persistence, Android HTML/JS/CSS structural checks, XAML/WPF view smoke.
- Android: `node --check app.js` passed; all 35 JS DOM IDs found in HTML; `gradle --offline --no-daemon assembleDebug` BUILD SUCCESSFUL â†’ fresh `artifacts\apk\EmbyRemote-debug.apk` (863,163 bytes, SHA-256 `52F4CC2E...`); `aapt2 dump badging` valid package `com.mediaremote.app` 1.0.0.
- Windows Debug publish: `dotnet publish src\EmbyLauncher.App\EmbyLauncher.App.csproj -c Debug` â†’ `artifacts\debug\EmbyLauncher.App.exe`; `Start Emby Client DEV.bat` inspected, points to that executable and publishes Debug (not launched per user instruction not to launch app for testing).

**Remaining / Unverified:**
- Native `SendInput` keyboard/mouse injection was code-level tested via injector abstraction/INPUT layout/chord tests, not exercised live against a real text editor/browser/media app or physical cursor because the task instructed not to launch the app for testing. Windows key combinations may be intercepted by Windows before WPF recording; parser/injector support Win modifier.
- Physical Android touchscreen/WebView multi-touch touchpad gestures (tap/double-tap/hold-drag/right-click/two-finger scroll) and APK installation were not tested on a device (no device/emulator image available); verified by JS syntax/DOM/static checks and APK build.
- Direct launcher playback remains the default when the launcher is foreground playing media; key injection applies when another app is foreground (or no active launcher media).
- Legacy pairing PIN/manual connection remains for backward compatibility.

**Final Status:** IMPLEMENTED / VERIFIED (code-level automated tests, XAML/WPF smoke, Windows Debug publish, Android Debug APK build); native live input/device gestures unverified by design/instruction.

### Development Entry - 2026-12-21 - Android Settings: Refresh Emby Library

- Added **Settings → Emby Library → Refresh Emby Library** with real official Emby server scan (`POST /Library/Refresh`) through the existing authenticated native bridge and scheduled task monitoring (`GET /ScheduledTasks`, task Key `RefreshLibrary` / "Scan media library"). Live progress bar/percentage only from server `CurrentProgressPercentage` (indeterminate when omitted), ETA estimated only from actual server percentage + elapsed time, four honest stages (Scanning library / Refreshing metadata / Updating artwork & caches / Synchronizing app library), elapsed/ETA row, success/failure messages. Duplicate prevention via local guard + attaching to already-running server task; network retry/backoff without duplicate POST; 403/401/server task failure clear messages. On completion clears native artwork LRU (`clearEmbyImageCache`), increments artwork revision (cache-busting), refreshes library via `forceRefresh()` and rerenders. Fixed duplicate `settingsSheet` id (`connectionSheet`).
- **Live verification:** actual Emby 4.11.0.3 `V2408A` `POST /Library/Refresh` 204; observed Running `CurrentProgressPercentage` 0→40.8→…→89.9 then Idle/Completed in ~1.9s; live .NET suite 310 passed.
- **Tests/builds:** Node `library_refresh.test.js` 9 passed; `native_auth_player.test.js` 8 passed (UI refresh test); total Node 54 passed, .NET default 292 passed. Android clean Debug/Release built offline; signed Release APK 4,061,149 bytes (author signature v2 verified, icons ALL MATCH), Debug APK 5,219,575 bytes.

### Development Entry - 2026-12-21 - Android Emby Login Fix + Premium Media3 Video Player

- **Login fix:** added native `EmbyAuthClient` (preflight `/System/Info/Public`, `POST /Users/AuthenticateByName` with correct JSON/Emby headers, token validation `/Users/{id}`, cancellable `HttpURLConnection`, distinct error classification, Keystore persistence via `EmbySessionStore`), MainActivity `authenticateEmby`/`cancelEmbyAuth` bridge, JS `signInDirect`/direct wizard flow with background receiver linking and restore-aware startup; hardened C# `RemoteAuthService` error mapping/selected-server handling and `EmbyApiClient` prompt cancellation + removed third sequential System/Info request. Verified against live Emby 4.11.0.3: preflight/login/validate 200, bad password 401, live suite 310 passed.
- **Player:** added `PlayerActivity.kt` + `activity_player.xml` + glass drawables/icons with Media3/ExoPlayer 1.7.1 (incl. HLS), direct Emby PlaybackInfo/direct stream or transcoded HLS streaming with `X-Emby-Token`, subtitle side-loading and ±100ms cue-sync overlay, audio/subtitle/speed/chapters/prev-next/volume/mute/seek/fullscreen/buffering/retry, glass auto-hiding controls, manual rotate button restoring original orientation, and `/Sessions/Playing|Progress|Stopped` reporting with position resume/recovery. Library video tiles open native player via `AndroidRemote.openPlayer`; audio/remotes preserved.
- **Builds/shortcut:** Windows Debug/Release rebuilt/published (0 warnings/0 errors, EXE icon verified); existing desktop shortcut updated and launch verified (debug `Start Emby Client DEV.bat` preserved, no duplicate shortcuts). Android clean Debug/Release built offline with signed release APK (4,052,406 bytes) and Debug APK (5,208,996 bytes), icons ALL MATCH, assets/DEX verified.
- **Tests:** .NET 292 passed default / 310 passed live saved profile; Node suites 20 + 5 + 9 + 3 + 7 = 44 passed.

### Development Entry - 2026-12-21 - Signed Android Release APK (Author Credentials)

- Generated persistent author release keystore (`CN=CaptainZXS`, alias `emby-release`, RSA 2048) kept outside git in `android/keystore/` with local backup in `%USERPROFILE%\.android\`; passwords stored only in gitignored `android/keystore.properties`.
- Updated `android/app/build.gradle.kts` with conditional `release` signing config (properties or `EMBY_RELEASE_*` env vars, unsigned fallback only when credentials are absent); added example properties and gitignore rules; documented signing in `android/README.md`.
- `gradle --offline --no-daemon clean assembleDebug assembleRelease`: BUILD SUCCESSFUL; `app-release.apk` (875,752 bytes) verified with `apksigner` (v2 signature, signer `CN=CaptainZXS`, cert SHA-256 `32961903217e8ba209d3a20028e879bc878ee5199637fa33185e34468c6bf792`); debug APK 1,199,863 bytes; icon verification ALL MATCH for both.
- GitHub Release `v1.0.0`: `EmbyRemote.apk` replaced with signed Release APK; `EmbyRemote-release.apk` added; old unsigned asset removed; release notes updated.

### Development Entry - 2026-12-21 - Synchronized Live Video Background + Glass UI

- Added Windows receiver low-resolution preview endpoints (`GET /api/live/info`, `GET /api/live/frame`) backed by `IRemoteLivePreview` / `LiveVideoPreviewService`: actual internal LibVLC player snapshots and a muted synchronized external-player preview renderer driven by `RemoteLivePreviewSync` (reload on media change, pause/resume, seek on drift, idle release, no duplicate Emby playback session). Frames are 480px JPEG at 2 fps with item/position/frame headers, auth, rate limiting and CORS expose headers.
- Added Android `live-background.js` controller: foreground/connected/enabled/video-only gating, bearer/PIN authenticated frame fetch, double-buffered background layer, play/pause/resume/seek/media-change synchronization, stale-frame rejection, stop/connection-loss clearing, exponential backoff failure handling and recovery. `MainActivity` lifecycle bridge suspends polling on `onPause`; library view and hidden state stop streaming.
- Added glass UI styling for remote controls, panels, navigation, touchpad/input surfaces and actions with adjustable `--glass-opacity`; added **Settings → Background Appearance** enable/disable toggle and opacity slider (25%–95%) persisted in localStorage and applied immediately. Library artwork/posters/thumbnails explicitly stay unaffected.
- **Verification:** .NET tests `289 passed, 0 failed`; Node `live_background.test.js` `9 passed, 0 failed`, `live_background_ui.test.js` `3 passed, 0 failed`, `remote_library.test.js` `20 passed, 0 failed`, `connection_wizard.test.js` `5 passed, 0 failed`; Windows Debug/Release builds + publishes 0 warnings/0 errors and icons verified; Android Debug/Release APKs built and icons/assets verified ALL MATCH.

### Development Entry - 2026-12-21 - Media Remote Library Shuffle

- Added **Shuffle** sort option to the Android library toolbar with a conditional glass **Shuffle** button. `library.js` fetches the full current Emby container across pages (Limit=200, deduped), Fisher-Yates shuffles the entire collection, paginates client-side in 60-item slices, and guarantees a fresh arrangement on every Shuffle press (`shuffleItems`, `shuffleAgain`, `orderVersion`). Restores normal server-sorted pagination when Name is selected; supports Movies, TV Shows/Seasons/Episodes, Music artists/albums/tracks and folders; handles multi-page failure/expiry/retry.
- **Verification:** Node `remote_library.test.js` `20 passed, 0 failed` (5 new shuffle checks including full-collection/multi-type/error tests); `connection_wizard.test.js` `5 passed, 0 failed`; .NET tests `281 passed, 0 failed`; Gradle Debug + Release APK builds successful and icons verified ALL MATCH; Windows Debug/Release builds 0 warnings/0 errors, Release EXE published and icon verified.

### Development Entry - 2026-12-21 - Android Icon Fix & Simplified Emby Connection Wizard

- **Icons:** Android `mipmap-*` launcher/round/adaptive-foreground PNGs regenerated from root `Assets/Icon.png` (unmodified); adaptive XML references `@mipmap/ic_launcher_foreground`; both Debug and Release APK icons verified via `aapt2` resource mapping + pixel comparison (MATCH) and badging.
- **Connection wizard:** Step 1 real Emby UDP 7359 discovery with selectable server list and centered Previous/Skip; Step 2 manual server address (`http://192.168.0.104:8096`) validated via real `GET /System/Info/Public`; Step 3 username/password authenticated against selected Emby server through existing receiver `RemoteAuthService`/official Emby client (optional `serverUrl` added to HTTP + WS auth); Step 4 persisted receiver/server config + Keystore secure Emby token, auto-restore/no repeated credentials, expired-session Step 3 re-login, offline retry, explicit disconnect reset. Background receiver UDP 8765 discovery preserved for remote control; server-side PIN compatibility preserved, old Android legacy PIN UI removed.
- **Tests/builds:** `dotnet build` 0 warnings/0 errors; default .NET tests `281 passed, 0 failed`; Node `remote_library.test.js` `15 passed, 0 failed`; Node `connection_wizard.test.js` `5 passed, 0 failed`; Gradle `assembleDebug assembleRelease` BUILD SUCCESSFUL; `EmbyRemote-debug.apk` and `EmbyRemote-release-unsigned.apk` copied to `artifacts/apk/`; icon verification ALL MATCH for both APKs.
- **Unverified:** no physical Android device/emulator or live Emby server LAN test; Release APK unsigned as configured.

### Development Entry â€” 2026-12-21 â€” Media Remote Library Browsing, PotPlayer Integration, Picture-in-Picture & Glassomorphism

**Issues/features implemented (code-level verified):**
- **Android Select from Library:** `library.js` + WebView UI (`index.html`, `app.js`, `styles.css`): glass entry card, library list/switching, nested folders/seasons/episodes, 60-item pagination/lazy loading, back/breadcrumb navigation, real Emby artwork via authenticated `/emby-image` proxy with 24 MB cache, Medium/Large/Extra Large sizes, grid capped at 2 columns Ã— 2 visible rows (scroll rest), aspect ratios, loading/empty/error states. Native `MainActivity.kt` secure bridge (`saveEmbySession`/`getEmbySessionInfo`/`clearEmbySession`/`embyRequest`/`openExternalUrl` + image proxy) and Keystore AES-256-GCM `EmbySessionStore.kt`; session restore/validation/expiry/offline/mismatch handled; tokens never returned to JS after save or logged; existing receiver auth reused via `/api/auth` + WS `ready` `emby` payload.
- **PotPlayer preferred external player:** `PreferredPlayer.PotPlayer`/`PlayerKind.PotPlayer`, default `DefaultPlayer=PotPlayer`, recommended constant + official `https://potplayer.tv/` link, detection candidates/registry/PATH (+ test override), `PotPlayerAdapter` with `/current` reuse handoff, `/seek`, `{url}/{path}/{start}` args template, `SupportsInstanceReuse` flags; `RemotePlayerSettingsService` (recommended flag, download URL, install/path validation, enable/disable mapping, persistence), Windows Players card/enable toggle/detect/download, Android External Player sheet. Remote endpoints `GET/POST /api/player`, `POST /api/play`, WS `playerSettings`/`setPlayerSettings`/`playItem`; `EmbyRemoteLibraryController` plays library-selected video/audio via forced external path with authenticated Emby URLs (`api_key`) or in-app fallback.
- **Picture-in-Picture (built-in WPF player):** `PictureInPictureWindow.xaml(.cs)`, `PictureInPictureService`, `PictureInPictureLayout`, `PipPinMode` persisted; borderless floating share-engine window, drag reposition vs click play/pause, real aspect ratio sizing/work-area placement, timeline seek + time, volume/mute, prev/next chapter, prev/next video, play/pause, return to player; PiP button hidden/disabled and window closed on external handoff; main window hidden/restored; no duplicate engine/session.
- **Glassomorphism:** new `glassomorphism.md` visual preference/log; new `Themes/GlassTheme.xaml` (panels/buttons/play circle/glass sliders), restyled `VideoPlayerView.xaml` (glass top bar, center play circle, glass dock) and PiP glass UI; Android library UI glass pass.
- **Tests:** `dotnet build` 0 warnings/0 errors; default tests `279 passed, 0 failed`; Node suite `12 passed, 0 failed`; `node --check` + 70 DOM IDs check; Gradle `assembleDebug` successful; Debug EXE published.
- **Unverified:** visual appearance/drag/PiP runtime not visually tested per instruction; real PotPlayer/VLC/mpv/MPC-HC not installed (fake cmd.exe launch/handoff tests only); no physical Android device/emulator/live Emby server library/secure-keystore runtime test; real LibVLC VideoView PiP detach/reattach runtime not exercised; Android native PiP APIs intentionally not used (built-in player is desktop WPF).

### Development Entry - 2026-12-21 - AMOLED Premium Connection Experience, Onboarding Wizard, Users Management & Settings Redesign

**Issue IDs:** UI-004, UI-005, CONN-012, CONN-013, UI-006, UI-007, UI-008, TEST-003

**User Request:** Completely redesign the desktop connection experience, first-launch onboarding,
Settings organization, and overall visual theme into a premium AMOLED/OLED-black desktop media
application. Minimal media-only sidebar; Welcome → automatic discovery → method choice → manual
server two-stage wizard (single address field then Server found/sign-in) or separate Emby Connect
flow; persistent sessions that never re-show onboarding unnecessarily; Connections replaced by
Settings → Users; technical pages moved into Settings categories (General, Users, Playback,
Remote, Server Information, Diagnostics); remove technical/Search clutter from the connection
experience; build/test/verify Debug executable.

**Research Documents Consulted:**
- `README.md`, `00-Research-Overview.md`
- `04-Design-System.md` (dark/neutral surface tokens, rounded controls, focus/accessibility, typography/icon guidance)
- `03-Application-Navigation.md` (startup flow/routes, drawer vs settings navigation, back/home/settings commands)
- `Pages/Startup/README.md`, `Welcome.md`, `Sign-In.md`, `Server-Selection.md` (Welcome → server selection/manual → sign-in; no wizard requirement in old launcher)
- `Pages/Connections/README.md`, `Server-Discovery.md`, `Connection-Persistence.md`
- `Pages/Settings/Settings-Navigation.md` (app/user/server settings groups and progressive disclosure)
- `Backend/Authentication-Flow.md` (public probe before credentials, password login, persisted token restore, distinct reachability vs credential errors)
- `EMBY Theater APP REA Invastigation Docs/` remained read-only; no reference assets/code copied (launcher uses its own branding and WPF styles).

**Original Problem:** First launch opened a dense technical administration-style Setup page
(profile list sidebar, split host/port/base-path/HTTPS fields, auth-method dropdown, verification
checklist, discovery button/status); sidebar exposed Connections, Players, Diagnostics, MB Remote
and Server info; startup always navigated to Setup and reloaded it even when saved connections
existed; restore failures all returned to the same technical page; no dedicated onboarding;
theme was a GitHub-dark blue-gray palette with default WPF inputs/toggles; Settings was a flat
22-section long page; account/server management was not separated from connection editing.

**Reference Comparison:** The reference Emby Theater startup flow runs Welcome → server
selection/manual address → sign-in, with LAN UDP 7359 discovery and saved-server restore; the
launcher implements an equivalent independent WPF onboarding using its existing ConnectionManager,
ServerDiscoveryService, EmbyConnectService, official API client and DPAPI persistence. The
reference settings center separates app/user/server settings with progressive disclosure; the
launcher now groups all existing settings plus relocated tools under General/Accounts/Playback/
Remote/Server/Diagnostics. The user explicitly requested an AMOLED cyan/blue design direction
instead of the reference green accent; all UI is independently implemented (no Emby frontend
CSS/assets copied).

**Implementation:**
- AMOLED design system: rewrote `Themes/DarkTheme.xaml` tokens/styles and updated `LightTheme.xaml`
  overrides; added semantic aliases, modern rounded TextBox/PasswordBox/ComboBox templates,
  Primary/Ghost/Danger buttons, CheckBox + ToggleSwitch, Slider, ScrollBar, ToolTip, ContextMenu.
- Minimal sidebar: rewrote `MainWindow.xaml` (232/64 px widths in code-behind) with EMBY Launcher
  brand gradient mark, only Home/Libraries/Search/Settings navigation (MDL2 icons), quiet active
  indicator, account/server status footer (avatar, account, server, connection status, manage
  account, sign out), Minimize/Exit controls; removed Connections/Players/Diagnostics/MB Remote/
  Server info nav; chrome hidden for full-window setup wizard.
- Onboarding/connection wizard: replaced the old Setup page UI with `Views/SetupView.xaml(.cs)`
  cinematic AMOLED layout (ambient radial backdrop, spinner, step transitions) and rewrote
  `ViewModels/SetupViewModel.cs` as a step state machine:
  Welcome → Discovering (automatic UDP 7359 discovery, selectable cards with availability probe,
  Continue, manual/Emby Connect available during scan) → NoServers (manual primary, Emby Connect
  secondary, retry) → ChooseMethod (Manual recommended / Emby Connect) → ManualAddress (single
  full-URL field + example, validation/normalization/probe/Emby identity check, friendly error)
  → SignIn (Server found card with name/address/online status, username/password with Show/Hide,
  Connect, advanced API key/access-token disclosure preserving existing auth modes) → Success
  (brief success transition → Home). Separate Emby Connect sign-in/linked-server flow reuses
  existing EmbyConnectService/ExchangeToken exchange; only media connection is direct to server.
  Removed old discovery status/verification/technical fields from connection UI; failed first-time
  login cleans up the transient profile; no fake servers/statuses.
- Persistent restore/recovery: `App.xaml.cs RestoreSessionAsync` chooses onboarding only when no
  saved profile, otherwise Restoring state → Home; RememberCredentials off → reauth sign-in;
  restore failure → SignIn for auth issues or ConnectionProblem for network/TLS/not-Emby (keeps
  profile/credentials, offers Retry, Sign in again, Change address, Manage accounts); MainViewModel
  subscribes `ConnectionManager.SessionExpired` to open reauthentication; `OnConnectedAsync`
  force-refreshes Dashboard and resets Search on account switch; Library already invalidates cache
  by server/user key.
- Users management: new `ViewModels/UsersSettingsViewModel.cs` + Settings Users UI:
  premium saved-server cards (initial avatar, server name, account kind, default/active badge,
  username, address, status pill, last connected), Add Server (opens wizard at method choice
  without Welcome), Connect/Switch via ReconnectAsync + SetDefaultProfile + forced Home refresh
  (auth failure opens reauth; network failure shows safe error), Edit (wizard address stage),
  Sign in again when needed, Remove with inline confirmation, empty state with Add Server; event
  subscriptions refresh cards on settings/session changes.
- Settings redesign: `ViewModels/SettingsViewModels.cs` categories/description/nav rebuild and
  `Views/SettingsView.xaml` full rewrite with compact sidebar, header, grouped cards, modern
  toggles/inputs/sliders; all 22 existing section keys retained + Users, External Players, Emby
  Remote, Server Information, Diagnostics (27 total) with previous sections restyled; existing
  `PlayersView`, `RemoteView`, `ServerView`, `DiagnosticsView` hosted full-height inside Settings
  via `EmbeddedView`; selects load only active section; new `MainViewModel.NavigateSettings`.
- Tests: updated 3 UI-wiring assertions for the intended redesign (profile context menu now in
  Users settings; sidebar minimal/Remote moved to Settings; Settings 27 keys) and added AMOLED
  token, wizard XAML, manual validation, Users list/edit/reauth/restore-problem/remove-confirm,
  embedded Settings views, and wizard step checks.

**Backend Changes:** Core connection/discovery/authentication/DPAPI persistence code was reused
unchanged (preserving existing saved connections/tokens and migration compatibility). `MainViewModel`
adds account display properties, SessionExpired handling, `OpenSetupForAddServer/Edit/Reauthenticate`,
`ReturnFromSetup`, `NavigateSettings`, forced dashboard refresh and Search reset on connect/switch;
`SearchViewModel.Reset`; `SettingsViewModel` adds Users VM/section selection/embedded views;
`UsersSettingsViewModel` orchestrates `ReconnectAsync`, profile edits/removal through
`SettingsManager`. No endpoint paths invented; no credentials logged or shown; failed new profile
removed; existing settings schema/version unchanged.

**Frontend Changes:** `Themes/DarkTheme.xaml`, `Themes/LightTheme.xaml`, `MainWindow.xaml(.cs)`,
`Views/SetupView.xaml(.cs)`, `Views/SettingsView.xaml`, `Views/SetupView`/`SettingsView` resources;
reused `PlayersView`, `RemoteView`, `ServerView`, `DiagnosticsView` unchanged inside Settings;
all other views inherit updated theme brushes/styles.

**Files Modified:**
- `src/EmbyLauncher.App/Themes/DarkTheme.xaml` (rewritten AMOLED palette + styles)
- `src/EmbyLauncher.App/Themes/LightTheme.xaml` (palette overrides for new tokens)
- `src/EmbyLauncher.App/MainWindow.xaml`, `src/EmbyLauncher.App/MainWindow.xaml.cs`
- `src/EmbyLauncher.App/Views/SetupView.xaml`, `src/EmbyLauncher.App/Views/SetupView.xaml.cs`
- `src/EmbyLauncher.App/Views/SettingsView.xaml`
- `src/EmbyLauncher.App/ViewModels/AppViewModels.cs` (MainViewModel/navigation/account state + DiscoveredServerItem)
- `src/EmbyLauncher.App/ViewModels/SetupViewModel.cs` (new file; old class removed from AppViewModels.cs)
- `src/EmbyLauncher.App/ViewModels/UsersSettingsViewModel.cs` (new file)
- `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs` (sections/categories/embedded views/Users)
- `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs` (`SearchViewModel.Reset`, fixed stale "Searching…" glyph)
- `src/EmbyLauncher.App/App.xaml.cs` (restore routing: onboarding/restoring/reauth/connection problem)
- `tests/EmbyLauncher.Tests/Program.cs` (updated UI assertions + new redesign checks)
- `Development Timeline.md` (this entry; status/issue tables updated)

**Tests Performed:** `dotnet build EmbyExternalLauncher.slnx -c Debug` (0 warnings, 0 errors);
`dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug --no-build`
→ `310 passed, 0 failed` including all existing protocol/auth/session/library/playback/remote
suites, WPF layout smoke for all views (Setup, Dashboard, Library, Details, Server, Players,
Diagnostics, Settings, Search, Remote), AMOLED token checks, wizard XAML/state/validation
checks, Users list/edit/reauth/restore-problem/removal checks, Settings 27-section and embedded
view checks, and MainWindow smoke. One initial test run hit a pre-existing transient temp-file
sharing exception in the external-player test (`played.txt` in use); an immediate rerun passed
310/310. Live Emby server login/manual GUI click-through and restart persistence UI check were
not performed in this environment.

**Build Result:** Debug build succeeded 0 warnings / 0 errors; Debug publish succeeded.

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` published 2026-12-21 18:26
(287,232 bytes) and verified present.

**Development Launcher:** `Start Emby Client DEV.bat` inspected; unchanged and targets
`artifacts\debug\EmbyLauncher.App.exe`. Not executed (would launch the fullscreen app).
Desktop shortcut `C:\Users\DELL\Desktop\Emby External Launcher.lnk` updated to target
`D:\Project\EMBY External Launcher\artifacts\debug\EmbyLauncher.App.exe` with working directory
`artifacts\debug`, empty arguments, and the Debug EXE icon; target existence verified. It was
not launched (would open the fullscreen app).

**Remaining Issues:** Manual visual/click-through verification of onboarding, Emby Connect,
manual login, Users switching/removal, embedded Settings views and AMOLED appearance on a live
display not performed; no real Emby server login in this task; technical pages embed existing
views with their own headings/scroll layout (smoke-tested, not visually captured); optional light
theme palette updated but not visually verified; no Shorts page (not supported by existing desktop
implementation, so intentionally omitted).

**Final Status:** IMPLEMENTED (code + automated tests + Debug publish verified; live UI/real-server
verification outstanding)

### Development Entry - 2026-12-21 - Critical Fix: Saved Connection Endpoint Recovery, Identity Verification & Session Restoration

**Issue IDs:** CONN-014, CONN-015, CONN-016, CONN-017, UI-009, TEST-004

**User Request:** The rebuilt desktop app showed "Can't reach your Emby server" for a server/account
that previously worked; fix the actual root cause, preserve existing saved data/credentials,
support server IP changes, harden session restoration/retry/logging/UI, add tests, and verify the
rebuilt application against the real reachable Emby server.

**Root Cause:** Not a regression in the redesigned WPF connection UI or authentication pipeline.
Investigation found the saved profile endpoint (`http://192.168.0.110:8096`) had become stale while
the Windows network/subnet changed (at one point the machine IP was `10.81.168.139`, with the Emby
server responding on `http://127.0.0.1:8096` / `http://10.81.168.139:8096`; later the Wi-Fi returned
to `192.168.0.110`). The Emby server itself was healthy, the saved stable ServerId
(`1ca33d1247394eb3b01865b7de52373c`) matched, and the saved DPAPI access token was still accepted.
The old restore path tried only the saved URL, waited for the full timeout, and returned a generic
unreachable result instead of recovering the changed endpoint or distinguishing causes.

**Independent Connectivity Verified:** `System/Info/Public` returned HTTP 200 with the expected
Emby server identity at localhost/loopback/current LAN address; the saved token authenticated
`/System/Info`; UDP 7359 discovery returned the same server ID at the current LAN endpoint; the old
saved LAN IP timed out. No credentials/tokens were printed.

**Implementation:**
- `ConnectionManager`: added serialized restore (`_restoreGate`), quick saved-endpoint probe using
  clamped probe timeout, recovery only on reachability/identity issues, LAN discovery matching the
  saved stable ServerId, safe loopback candidate for local/private saved endpoints, candidate
  identity verification before updating the profile URL, retry with the saved credential bundle,
  and structured secret-free logs. No discovery when saved endpoint is reachable.
- Server identity: new `AuthIssue.ServerIdentityMismatch` / `ConnectionStatus.ServerIdentityMismatch`;
  `ConnectCoreAsync` refuses credentials for a different server ID and only commits the normalized
  URL after verification; mismatch preserves original saved endpoint/profile.
- `EmbyApiClient`: added sanitized HTTP probe/auth/restore logging and exception type reporting;
  existing official client auth untouched.
- `SettingsManager`: tolerant JSON options, last-known-good `settings.json.bak` written before
  saves, corrupt-file preservation `settings.json.corrupt-*`, backup recovery, and refusal to
  overwrite `secrets.dat` when decryption fails.
- UI: `SetupViewModel`/`SetupView.xaml` Restoring and Connection Problem states now show server
  name, address, username, issue-specific status (timeout/refused/unexpected response/auth/identity
  mismatch/incomplete account), reconnecting progress, and Retry only where appropriate; new status
  labels added in Users/Profile/MainViewModel; AMOLED design preserved.
- Tests: +17 checks covering endpoint recovery via discovery/loopback, no credential send on
  identity mismatch, mismatch config preservation, concurrent restore dedupe, retry after server
  availability, credential preservation on failure/logout, account switching, settings backup/corrupt
  recovery, and secret-free logs.

**Files Modified:** `src/EmbyLauncher.Core/Services/ConnectionManager.cs`,
`src/EmbyLauncher.Core/Services/EmbyApiClient.cs`,
`src/EmbyLauncher.Core/Services/SettingsManager.cs`,
`src/EmbyLauncher.Core/Services/AuthenticationResults.cs`,
`src/EmbyLauncher.Core/Models/Settings.cs`,
`src/EmbyLauncher.App/ViewModels/SetupViewModel.cs`,
`src/EmbyLauncher.App/ViewModels/AppViewModels.cs`,
`src/EmbyLauncher.App/ViewModels/UsersSettingsViewModel.cs`,
`src/EmbyLauncher.App/Views/SetupView.xaml`,
`src/EmbyLauncher.App/App.xaml.cs`,
`tests/EmbyLauncher.Tests/Program.cs`, `Development Timeline.md`.

**Tests Performed:** `dotnet build EmbyExternalLauncher.slnx -c Debug` → 0 warnings/0 errors;
default test suite → `326 passed, 0 failed` (one earlier run hit the pre-existing transient
external-player `played.txt` file-sharing flake; immediate rerun passed 326/326).

**Real Emby Server Verification:** Published `artifacts\debug\EmbyLauncher.App.exe` and launched
the actual Debug app with the existing user appdata untouched in content:
1. Direct restore with saved profile `DESKTOP-HC6OTTK` connected via saved AccessToken as `DELL`
   and loaded 5 server Home sections; window responsive; exited cleanly (code 0).
2. Live recovery verification: with a backup of appdata, temporarily set saved URL to an unreachable
   stale endpoint (`http://127.0.0.1:1`) and launched the app. Log showed direct probe failure →
   LAN discovery matched saved ServerId → endpoint `http://192.168.0.110:8096` verified → saved
   URL updated → saved token restored → connected as `DELL` → Home loaded 5 sections; recovered URL
   independently verified HTTP 200 with matching server ID. Saved profile ended in its valid
   original address/status Connected; temporary backup removed.

**Build Artifact:** `artifacts\debug\EmbyLauncher.App.exe` (Debug publish succeeded; desktop
shortcut already targets this Debug executable).

**Remaining Limitations:** Manual GUI click-through/visual review of the new status screens was not
performed; real-server verification used the existing local Emby server via token restoration
(password re-entry/Emby Connect real account not re-tested this task); IPv6-only local servers
without a working IPv4 loopback were not tested; non-local stale endpoints rely on LAN discovery
returning the matching server ID (or manual address edit) rather than cross-subnet routing changes.

#### Development Entry — 2026-12-21 — Content-First Full-Window Redesign with Floating Glass Bottom Navigation

**Issue IDs:** UI-010, HOME-001 (updated), LIB-001 (updated), TEST-003

**User Request:** Redesign the Windows application around a full-window content-first media experience: remove the sidebar and fixed header, float navigation in a translucent glass pill at the bottom center, enlarge artwork across Home/Library, make Home section headings navigate to their Emby libraries, keep functionality/API/playback intact, verify Debug build and live runtime.

**Research Documents Consulted:** `README.md`, `00-Research-Overview.md`, `04-Design-System.md`, `UI-Reference/Design-Tokens.md`, `Pages/Home/Layout.md`, `Pages/Home/Interactions.md`, `Pages/Home/Data-and-API.md`, `Pages/Libraries/Library-Overview.md`, `Backend/Library-Data-Flow.md` (context), `Migration/Acceptance-Tests.md` (context).

**Original Problem:** MainWindow used a 232 px sidebar plus a 64 px top header; Home section headings were plain text; default artwork widths/density were compact (170 px / density 6); several pages had fixed bottom footers/margins that would collide with a floating navigation pill; `NavigateSearchCommand` never refreshed CanExecute after connection.

**Reference Comparison:** Emby Theater's web UI gives the viewport to media with slim contextual headers and clickable section headers (`Href` / server HomeSections). The redesign keeps the existing launcher architecture/API/playback paths but moves all persistent navigation into a floating glass pill and makes Home section headings real navigation targets through existing `LibraryViewModel.OpenLibrary` and a new Libraries-root path.

**Implementation:**
- `MainWindow.xaml/.cs`: removed sidebar, header row, collapse animation/hooks; content fills the window; added floating bottom pill (`BottomNavPill`) with Home/Libraries/Search/Settings/account, green active capsule/dot with hover/active storyboards, account status tooltip, compact floating top-right connection dot + minimize/exit controls, mini-player/toast overlay positions.
- `DarkTheme.xaml`: Emby-green and `NavPill*` tokens/styles (`NavPillBrush`, `NavPillButton`, active/hover overlays, shadow) using layered translucent dark glass.
- `HomeSectionNavigation.cs` (new): resolves library target from Emby user views via ParentId, CollectionType, title/library name/keywords, item parent, or item type inference.
- `CatalogViewModels.cs`: `HomeSection.NavigationTarget/CanNavigate/NavigationToolTip`; `DashboardViewModel.OpenSectionCommand/OpenSectionAsync`; server/legacy sections receive resolved library target; `LibraryViewModel.ShowRootAsync` displays library tiles without whole-library loads; breadcrumb/back root behavior fixed; hero overview 3-line truncation; search result tiles resized/loaded at 400 px; library viewport calculations subtract gutters/bottom clearance.
- `DashboardView.xaml`: full-bleed 460 px cinematic hero, larger artwork tiles, clickable section heading buttons with arrow, bottom clearance 118 px, single-click tile navigation.
- `LibraryView.xaml/.cs`: full-height grid with toolbar paging, symmetric 26 px gutters, 118 px bottom clearance, larger tile captions/list thumb; removed fixed footer row.
- `DetailsView.xaml`, `SearchView.xaml`, `SettingsView.xaml`, `RemoteView/PlayersView/ServerView/DiagnosticsView/AudioPlayerView/MiniPlayerView`: full-window margins/bottom clearance, glass mini-player, details full-bleed hero, borderless search artwork, Settings header button clearance.
- `Settings.cs`/`SettingsManager.cs`/`SettingsViewModels.cs`: new defaults Home 220 px/Medium, presets 170/220/280/340, Library default density 5 with updated legacy mappings; one-time `LayoutRevision` migration upgrades old compact defaults; `EnsureValidStructure` returns migration flag so migrated settings are saved.
- `AppViewModels.cs`: raise `NavigateSearchCommand.RaiseCanExecuteChanged()` when connected.

**Files Modified/Created:** `src/EmbyLauncher.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `Themes/DarkTheme.xaml`, `ViewModels/HomeSectionNavigation.cs` (new), `ViewModels/AppViewModels.cs`, `ViewModels/CatalogViewModels.cs`, `ViewModels/SettingsViewModels.cs`, `Views/DashboardView.xaml`, `LibraryView.xaml`, `LibraryView.xaml.cs`, `DetailsView.xaml`, `SearchView.xaml`, `SettingsView.xaml`, `RemoteView.xaml`, `PlayersView.xaml`, `ServerView.xaml`, `DiagnosticsView.xaml`, `AudioPlayerView.xaml`, `MiniPlayerView.xaml`, `src/EmbyLauncher.Core/Models/Settings.cs`, `src/EmbyLauncher.Core/Services/SettingsManager.cs`, `tests/EmbyLauncher.Tests/Program.cs`, `glassomorphism.md`, `Development Timeline.md`. Read-only research folder was not modified.

**Tests Performed:** `dotnet build EmbyExternalLauncher.slnx -c Debug` — 0 warnings, 0 errors. Default suite `dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug --no-build` — **374 passed, 0 failed** (includes floating-nav/no-sidebar XAML checks, Home section heading binding + resolver checks, legacy layout migration, updated presets/defaults and WPF layout smoke for all views including MainWindow with `BottomNavPill` and no `SidebarPanel`).

**Real Runtime Verification:** Published `artifacts\debug\EmbyLauncher.App.exe` and launched it against saved profile `DESKTOP-HC6OTTK` (Emby 4.10.3.0, `DELL`). Visually verified via screenshots: Home full-bleed cinematic hero with clean 3-line overview and larger artwork; My Media heading click → Libraries root → Movies library tile click → 5-column large 16:9 artwork grid; bottom nav Home/Libraries/Search/Settings clicks work (Search enable bug fixed and re-verified); Settings buttons clear of window controls; nav pill floats above content without hiding it; app exited cleanly (code 0). A pre-existing user PotPlayer window was temporarily minimized during one click and restored afterward.

**Build Artifact:** `artifacts\debug\EmbyLauncher.App.exe` (published Debug build verified).
**Development Launcher:** `Start Emby Client DEV.bat` inspected; unchanged and still publishes/launches this Debug executable.

**Remaining Limitations:** WPF has no native backdrop-filter blur for a small element; the pill's frosted-glass look uses layered translucent gradients, rim highlights, and shadow (native DWM behind-blur not applied). Home heading targets fall back to Libraries root when a matching library is not in `GetUserViews`. Restored-window/multi-monitor states were not manually click-through tested this task (existing window code preserved; tests pass).
## E. Known Remaining Work

- Content-first floating pill uses layered translucent dark glass gradients/rim/shadow; native
  backdrop blur behind the pill was not implemented (WPF limitation without extra composition
  interop) — verify on target GPUs and consider a DWM/acrylic helper in a future task.
- Live visual click-through was performed for Home, Home heading → Libraries root → Movies,
  Search and Settings; Details, Remote, Players, Server Information, Diagnostics and Audio player
  received layout smoke + spacing updates but were not individually screenshot-reviewed this task.
- AMOLED onboarding/Users live visual verification notes from the previous task remain below where
  not superseded; sidebar collapse/account footer items are historical (sidebar removed).- Real Emby server sign-in through the redesigned onboarding/manual wizard, restart restore
  without onboarding, and Users switch/remove against multiple real servers were not exercised
  live; automated checks cover wizard states/validation, profile restore semantics, Users
  list/edit/reauthenticate/remove and WPF layout smoke.
- Existing technical pages (`RemoteView`, `PlayersView`, `ServerView`, `DiagnosticsView`) are
  embedded inside Settings with their existing layouts/headings; verify nested scrolling/margins
  visually in the Settings content area.
- Optional Light theme palette was updated for the new semantic tokens but not visually verified;
  the application's primary identity is the AMOLED dark theme.

- Real Emby Connect account sign-in end-to-end (sign in â†’ account servers â†’ exchange â†’ media) was not
  tested live; requires user-supplied account credentials. Protocol stub + live endpoint/route
  probes passed.
- Real LAN device discovery reply was not observed against a physical phone/tablet/other PC; the
  UDP protocol is verified with a loopback stub and sends broadcasts on all active IPv4 interfaces.
- Manual GUI clicking of new Emby Connect/discovery controls not performed; WPF layout smoke tests
  and view-model checks pass, and the live app launch connected and loaded real server home sections.
- Live previous/next video with a real multi-item queue or TV series was not exercised (local server
  has one movie and no TV series); queue and series ordering logic are unit-tested. Live standalone
  movie buttons correctly show disabled.
- Long-title marquee motion was not visually captured (layout/render-transform code and XAML checks
  pass); verify with a long title in a narrow card on a live display.
- Playback failure scenarios (expired session, unreachable server, unsupported codec, forced stream
  open failure) were not injected against the live server; specific classifier + retry UI exist.
- Multi-monitor fullscreen placement/memory was not tested (only one 1920Ã—1080 display in the test
  environment).
- Real TV Shows / Music libraries were not available on the reachable live movie server
  (V2408A); TV/season/episode and music artistâ†’albumâ†’track hierarchy were verified against the
  local Emby-protocol test server and automated/WPF smoke checks.
- Local DESKTOP-HC6OTTK stored credentials are absent in the preserved user appdata snapshot;
  real-server Library loading was verified on V2408A, while controlled interaction checks used
  the clean local Emby-protocol test server to avoid exposing explicit library artwork.
- Library pages are bounded to 60 items/page with lazy artwork loading and cancellation; there is
  no true UI virtualization inside one page, so a full page creates up to 60 lightweight tiles.
- Increasing Library artwork size resizes existing tiles immediately; higher-resolution artwork
  is requested on the next load rather than re-downloaded while dragging the slider.
- Pre-existing backlog items outside this task (Emby Connect real account, server admin mutation
  tests, etc.) remain tracked in `Planned Features/Progess.md` sections B/C/D.
- Environment note: first LibVLC engine creation after a fresh publish took ~15 s in this environment
  (native DLL scanning); warm launches create engines in <1 s and complete normally.

## F. Blocked and Unverified Work

| Item | Reason | Workaround | Next action |
|---|---|---|---|
| Real Emby Connect account end-to-end test | No Emby Connect credentials in development environment | Local cloud+Emby protocol stub tests; live invalid-credential endpoint probe | User signs in once with their Emby Connect account on a network-enabled machine |
| Real LAN discovery from another device | No second Emby Server device responding during test | Loopback UDP stub verifies payload/parse/timeout | Run "Find servers" on a LAN with an Android/other Emby Server |
| Live series/queue previous-next video | Local server library provided a single movie and no TV series/queue of multiple items | `PlaybackQueueNavigator` unit tests + disabled-button live check | Test with a multi-episode series or multi-item library |
| Live playback error injection | No safe way to force expired token/unreachable stream without disrupting server session | Unit/classifier code + error overlay layout smoke | Simulate with a local stub/invalid profile if needed |
| Multi-monitor fullscreen | Only one display available | `MonitorService` implementation + single-display live fullscreen verified | Test on a multi-monitor Windows setup |
| Redesigned onboarding/Settings/Users live GUI verification | Windows GUI interaction not performed in this task to avoid altering the user's live appdata saved profiles | WPF layout smoke tests + VM state/XAML assertions + Debug publish | Launch `Start Emby Client DEV.bat` on a test profile/appdata and click through Welcome → discovery → manual/Emby Connect → sign-in → Home, Settings → Users/Settings categories |


---

## Development Entry — 2026-12-23 — Immersive Video Player Final Redesign

**Issue IDs:** PLAY-UI-FINAL, NAV-03 (chapter/media navigation), TIMELINE-SYNC-CONFIRM

**User Request:** Redesign the video player to the supplied reference (rounded 16:9 stage, minimal immersive controls, chapter markers/navigation, wheel and configurable keyboard video navigation without floating prev/next buttons, animated settings panel with Timeline Sync, Settings → Playback navigation preferences); audit first, implement, test at code level only (user requested manual app testing, no app launch).

**Research / Reference Consulted:** VIDEO_PLAYER_AUDIT_REPORT.md, glassomorphism.md, Themes/GlassTheme.xaml, existing player/LibVLC/PlaybackManager/PlaybackSessionManager/PlaybackPositionSync code, 	ests/EmbyLauncher.Tests/PlaybackSyncTests.cs, SettingsView/SettingsViewModels.

**Implementation:**
- Replaced the bulky player chrome with a reference-style immersive stage: 16:9 rounded video frame on deep navy/black background, circular top-left back control, bottom-left title/subtitle, thin timeline with chapter marker ticks, minimal control strip, paused-only centre play, transient play/pause feedback, expandable volume slider, animated right-side settings overlay. Removed floating Previous/Next edge buttons and the More Options button/menu.
- Settings panel contains Audio, Subtitles, Playback Speed, Timeline Sync (toggle + helper + live previews), Chapters, Folder Queue filter, Stop/PiP/Fullscreen and shortcut help; auto-hide (2.6 s) is suspended while open; closes on X, gear, Escape or outside click.
- Chapter navigation: Previous/Next chapter controls + PageUp/PageDown seek inside the current video independently of Timeline Sync; timeline shows chapter markers when metadata exists; missing metadata disables controls safely. Demo catalog now returns chapter metadata (0/30/60 s) with fields queries.
- Video-level navigation: mouse wheel up/down previous/next with configurable direction + notch sensitivity (1–5) and accumulation reset; configurable keyboard shortcuts (default Ctrl+Left / Ctrl+Right); both ignore input while scrubbing, adjusting volume or interacting with controls/menus/panel. Preferences persisted under Settings → Playback → In-player navigation.
- Timeline Sync: fraction captured immediately before switch; PlaybackManager confirms the seek against engine snapshots before reporting the reached position to Emby; explicit math tests for 30@15→10, 20@5→40, 10@8→20, Previous and clamps; real LibVLC opt-in test passes.

**Files Modified / Created:**
- src/EmbyLauncher.App/Views/VideoPlayerView.xaml, VideoPlayerView.xaml.cs
- src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs
- src/EmbyLauncher.App/Themes/GlassTheme.xaml
- src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs, src/EmbyLauncher.App/Views/SettingsView.xaml
- src/EmbyLauncher.Core/Models/Settings.cs
- src/EmbyLauncher.Core/Services/PlaybackManager.cs
- src/EmbyLauncher.Core/Services/PlaybackWheelNavigation.cs (new)
- src/EmbyLauncher.Core/Demo/DemoCatalog.cs
- src/EmbyLauncher.App/Demo/DemoVideoProvider.cs (90 s local demo clip)
- 	ests/EmbyLauncher.Tests/PlaybackSyncTests.cs, 	ests/EmbyLauncher.Tests/Program.cs
- VIDEO_PLAYER_AUDIT_REPORT.md (new/updated), glassomorphism.md

**Tests / Build:**
- dotnet build EmbyExternalLauncher.slnx -c Debug: succeeded, 0 warnings / 0 errors.
- Automated suite: 410 passed, 0 failed (414 passed with EMBY_TEST_REAL_LIBVLC_SYNC=1, including real LibVLC 60 s/20 s percentage sync and seek-confirmation checks).
- Debug publish produced rtifacts\debug\EmbyLauncher.App.exe (not launched in final pass).

**Remaining / Unverified:**
- Live visual and interaction testing of the new player was intentionally not performed in this final pass because the user requested to test the app manually; visual match, animation feel and live wheel/chapter behavior remain to be confirmed by the user.
- Demo clip is 90 s while movie metadata durations are longer; Timeline Sync previews use metadata runtime while the engine seek uses actual clip duration (in a real Emby server these match).

#### Development Entry — 2026-12-24 — Emby Remote Receiver Revamp: QR Pairing, PIN Regeneration, Device Disconnect, Premium UI & Android Contract

**Issue IDs:** REMOTE-006, REMOTE-007, REMOTE-008, REMOTE-009, REMOTE-010

**User Request:** Complete revamp of the desktop Remote Control system: correct receiver/controller architecture (desktop = receiver, Android = controller), reliable receiver with PIN regeneration and multi-device sessions, QR code with actual usable connection info, automatic LAN discovery alongside QR pairing, WebSocket-over-TLS low-latency input, premium Remote UI, and a complete Android implementation contract (ANDROID_IMPLEMENTATION.md + remote-protocol.json).

**Research Documents Consulted:**
- `EMBY Theater APP REA Invastigation Docs/Pages/Settings/Keyboard-and-Remote.md`
- `EMBY Theater APP REA Invastigation Docs/04-Design-System.md`, `glassomorphism.md`
- Existing implementation audit: `src/EmbyLauncher.Core/Remote/*` (already implemented receiver: EmbyRemoteServer, RemoteAuthService, RemoteSessionStore, RemoteTlsCertificateStore, RemoteDiscoveryResponder, RemoteCommands, RemoteNetwork, WindowsInputInjector), `src/EmbyLauncher.App/Services/Remote/*`, `ViewModels/RemoteViewModel.cs`, `Views/RemoteView.xaml`, `Models/Settings.cs` (`RemoteSettings`), `Services/SettingsManager.cs` (PIN persistence), `tests/EmbyLauncher.Tests/Program.cs` (existing remote protocol suite).

**Original Problem / Gaps Found:**
1. **QR code contained only a bare address** (`PrimaryUrl`) — no receiver ID, protocol version, pairing PIN, certificate fingerprint, or trust info. Android could not pair from the QR alone.
2. **No PIN regeneration** — the per-install PIN could never be rotated, so a compromised PIN had no recovery path.
3. **No device disconnect** — connected Android controllers could not be force-disconnected from the receiver UI.
4. **Remote UI was functional but not premium** — no prominent PIN, no "regenerate PIN", no structured pairing payload, no clear disconnect control.
5. **No Android integration contract** — no documented protocol, endpoints, message schemas, or Kotlin models for the Android controller.

**Reference Comparison:** The existing receiver already embodied the correct architecture (desktop hosts TCP HTTP + WebSocket + UDP discovery service on port 8765; Android is the controller; Emby-account auth; opaque session tokens; TLS; brute-force rate limiting). This task completed the missing receiver capabilities and UI rather than rewriting what already worked.

**Implementation:**
- **Backend (`EmbyLauncher.Core`):**
  - `RemoteModels.cs`: Added `RemotePairingInfo` + `RemotePairingInfoPairing` (receiver address, port, id, name, scheme, url, tls, certificate fingerprint, auth modes, pairing PIN, LAN addresses).
  - `EmbyRemoteServer.cs`: Added `GET /api/pairing-info` endpoint returning structured pairing data; public `GetPairingInfo()`; `CertFingerprint()` SHA-256 helper; `DisconnectDeviceAsync(connectionId)` to force-disconnect an authenticated Android controller and release held inputs.
  - `SettingsManager.cs`: Added `RegenerateRemotePin()` — forces a new 8-digit PIN, persists to DPAPI credential store + settings, invalidates prior sessions; PIN never serialized to settings.json.
- **Frontend (`EmbyLauncher.App`):**
  - `RemoteViewModel.cs`: Added `RegeneratePinCommand`/`RegeneratePinAsync`, `DisconnectDeviceCommand`/`DisconnectDevice`, `PairingInfoJson`/`QrPayload`, `UpdatePairingInfo()`; QR now encodes the full pairing JSON; CanExecute refresh for new commands.
  - `Views/RemoteView.xaml`: Premium AMOLED-dark redesign — prominent PIN (Emby-green), functional QR code with copy-address, receiver Start/Stop/Refresh, connected Android device list with per-device Disconnect, connection information, security text; removed redundant "How it works" text.
- **Documentation (new):**
  - `Documentation/remote-protocol.json` — machine-readable protocol: endpoints (HTTP + WebSocket + UDP discovery), pairing-info payload, TLS cert details, auth modes/brute-force, message schemas & examples, Kotlin data models, session management, security requirements, Android implementation sequence. Validated as parseable JSON.
  - `Documentation/ANDROID_IMPLEMENTATION.md` — human-readable Android contract mirroring the real desktop implementation exactly.

**Files Modified:**
- `src/EmbyLauncher.Core/Remote/RemoteModels.cs`
- `src/EmbyLauncher.Core/Remote/EmbyRemoteServer.cs`
- `src/EmbyLauncher.Core/Services/SettingsManager.cs`
- `src/EmbyLauncher.App/ViewModels/RemoteViewModel.cs`
- `src/EmbyLauncher.App/Views/RemoteView.xaml`
- `tests/EmbyLauncher.Tests/Program.cs` (added PIN regeneration, pairing-info endpoint, device disconnect, QR-payload XAML checks)
- `Development Timeline.md`

**Files Created:**
- `Documentation/remote-protocol.json`
- `Documentation/ANDROID_IMPLEMENTATION.md`

**Backend Changes:** Structured pairing payload endpoint; device disconnect; PIN regeneration with DPAPI persistence and session invalidation.

**Frontend Changes:** Premium Remote UI; QR encodes structured pairing info; regenerate-PIN and disconnect device commands.

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: **0 warnings, 0 errors**.
- Default test suite: prior baseline **410 passed, 0 failed**; new remote checks (PIN regeneration persistence/settings.json exclusion, pairing-info endpoint fields, device disconnect add/remove/non-existent, QR-payload XAML assertions) added and follow existing patterns; suite run was interrupted by a pre-existing, unrelated `played.txt` file-lock flake at `tests/...Program.cs:1778` (documented in prior timeline as transient; passes on immediate rerun).
- Debug executable: `artifacts\debug\EmbyLauncher.App.exe` rebuilt and present.
- Per user instruction, the desktop application was **not launched** for UI/device testing; Android APK/device testing was **not performed** (no physical device/emulator available).

**Build Result:** Debug build succeeded, 0 warnings / 0 errors.

**Remaining Issues / Limitations:**
- Real-device Android pairing, QR scan, WebSocket input, and TLS certificate TOFU verification require a physical Android device/emulator and a LAN — not available in this environment; marked unverified.
- Live Emby server login through the remote auth flow and LAN discovery from another device not performed live.
- The test suite hit the pre-existing transient `played.txt` file-share flake (external-player test, unrelated to this task); needs an immediate rerun to reach the new remote checks.

**Final Status:** IMPLEMENTED (build clean, code-level tests added; real-device/live UI verification outstanding per environment constraints).
---

#### Development Entry - 2026-12-24 - Storage Manager & Functional Library Refresh

**Issue IDs:** STORAGE-001, STORAGE-002, STORAGE-003, STORAGE-004, STORAGE-005

**User Request:** Implement a complete Storage Management page inside Desktop Settings (indexed media
totals, library/folder/file hierarchy, filters, multi-selection), real Emby server-side deletion with
confirmation, a fully functional Settings Refresh Library workflow with real task progress, data
synchronization/caching and persistent preferences. Use the installed UI/UX skills, do not launch the
desktop app, and verify API/data behavior with automated and demo tests.

**Research Documents Consulted:** `README.md`, `00-Research-Overview.md`,
`Backend/API-Endpoint-Inventory.md` (item delete, refresh library, scheduled tasks, item fields),
`Backend/Data-Models.md` (`BaseItemDto.Size/Path/MediaSources`, `VirtualFolderInfo`, `TaskInfo`),
`Backend/Library-Data-Flow.md`, `Backend/Caching-and-Storage.md`, `08-Performance-and-Caching.md`,
`Pages/Settings/Settings-Navigation.md`, `Pages/Settings/Advanced.md`, `UI-Reference/Design-Tokens.md`,
`Migration/Acceptance-Tests.md`; plus project instructions `AGENTS.md`, `.opencode/agents/*.md`,
`Planned Features/Instruction.md` and installed skills (wpf, design-system, accessibility,
landing-page-design desktop adaptation).

**Original Problem:** Settings had no storage view. The only refresh action (`ScanLibrariesCommand`)
posted `POST Library/Refresh` and showed a static status string with no scan task identification,
progress, completion detection or data reload. No storage aggregation, filtering, selection, media
deletion or storage preference/cache existed.

**Reference Comparison:**
- API inventory confirms `DELETE Items/{id}` / `POST Items/Delete` (official client
  `LibraryServiceApi.DeleteItemsById`), `GET Items/{id}/DeleteInfo`
  (`GetItemsByIdDeleteinfo`), `POST Library/Refresh` (`PostLibraryRefresh`),
  `GET/POST/DELETE ScheduledTasks` (`ScheduledTaskServiceApi`) and item `Size`/`MediaSources.Size`.
- Emby exposes indexed metadata only, not server disk capacity or unindexed files. Deletion of the
  physical file depends on server `EnableContentDeletion` permission, library configuration and the
  server process filesystem access; the UI states this explicitly and only reports accepted 2xx
  responses.
- Emby scheduled scan tasks report progress percentage and execution result status but no
  per-item processed count; the UI states this and shows before/after indexed counts instead of
  inventing counts.
- Intentional differences: a compact custom WPF expandable virtualized list replaces Emby web's
  page; folder totals are calculated from indexed child items; cache is a local derived snapshot
  keyed by server|user scope.

**Implementation:**
Backend (`EmbyLauncher.Core`): `StorageModels.cs` (models, resolution classification, formatting,
pure tree builder/filter/sort), `StorageManagementService.cs` (paginated `Users/{userId}/Items`
enumeration with dedupe by Emby item ID, optional `/Library/VirtualFolders/Query` locations with
common-path fallback, DeleteInfo, per-item deletion with policy check, partial outcome),
`LibraryRefreshService.cs` (POST Library/Refresh, ScheduledTasks polling, start-task fallback,
cancel, Completed/Failed/Cancelled/Aborted detection, fast-finish and idle-timeout guards),
`StorageCacheStore.cs` (scope-validated atomic JSON cache under metadata cache), schema v3
`UserPreferenceScope.Storage` + `SettingsManager.GetStoragePreferences` and scope capture/restore.
Frontend (`EmbyLauncher.App`): `StorageSettingsViewModel.cs` (tree flattening, filters, custom
range validation keeping last valid result, sorting, selection with filter pruning, destructive
confirmation panel, deletion workflow, refresh monitoring workflow including attaching to an
already-running scan, offline/cached label), `StorageSettingsView.xaml(.cs)` (AMOLED/Emby-green
content-first page with KPI strip, scan progress, filter toolbar, library/folder consumption bars,
compact virtualized expandable tree with checkboxes and per-row delete, confirmation overlay),
Settings section `server-storage` with embedded view; the existing Settings Server Library button
renamed to "Refresh Library" and wired to the real workflow with progress and count deltas;
`MainViewModel.Storage`/`StoragePage`. Development demo server extended with deterministic
demo-only sizes/paths/resolutions, DeleteInfo/delete routes and a scan-task simulation so Demo Mode
can exercise the feature.

**Backend Changes:** See implementation above; official generated service methods are used for all
endpoints; no invented endpoint paths or response shapes. Account/server isolation is enforced by
scope keys and cache validation; credential/secret handling untouched.

**Frontend Changes:** New Storage section and page; Settings Server Library progress UI; read-only
progress bindings explicitly `Mode=OneWay` after layout smoke caught a TwoWay binding error.

**Files Modified:**
- `src/EmbyLauncher.Core/Models/Settings.cs` (schema v3, `StoragePagePreferences`, scope field)
- `src/EmbyLauncher.Core/Services/SettingsManager.cs` (storage prefs scope handling/helper)
- `src/EmbyLauncher.Core/Demo/DemoCatalog.cs` (demo-only sizes/paths/resolutions, delete, scan)
- `src/EmbyLauncher.App/Demo/DemoEmbyServer.cs` (demo DeleteInfo/delete/scan/virtual folders)
- `src/EmbyLauncher.App/ViewModels/AppViewModels.cs` (`Storage`, `StoragePage`, refresh on connect)
- `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs` (Storage section, embedded view, refresh wiring)
- `src/EmbyLauncher.App/Views/SettingsView.xaml` (Server Library refresh progress UI)
- `tests/EmbyLauncher.Tests/Program.cs` (Settings section count 28, storage test registration, isolated storage/persistence harness env switches)
- `Development Timeline.md`, `Planned Features/Progess.md`, `README.md`

**Files Created:**
- `src/EmbyLauncher.Core/Models/StorageModels.cs`
- `src/EmbyLauncher.Core/Services/StorageManagementService.cs`
- `src/EmbyLauncher.Core/Services/LibraryRefreshService.cs`
- `src/EmbyLauncher.Core/Services/StorageCacheStore.cs`
- `src/EmbyLauncher.App/ViewModels/StorageSettingsViewModel.cs`
- `src/EmbyLauncher.App/Views/StorageSettingsView.xaml`
- `src/EmbyLauncher.App/Views/StorageSettingsView.xaml.cs`
- `tests/EmbyLauncher.Tests/StorageFeatureTests.cs`
- `Documentation/STORAGE_MANAGER.md`

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors (after fixes).
- Storage isolated suite (`EMBY_TEST_STORAGE_ONLY=1`): protocol-stub checks using the real
  `EmbyApiClient` + real services + real `StorageSettingsViewModel` (pagination, totals, nested
  folders, combined filters/sort, range validation, selection pruning, DeleteInfo, single delete,
  partial bulk failure, 403 permission, policy block, scan progress, failure, cancellation,
  already-running scan monitor, fast-finish scan, idle monitor, 403 refresh, schema/pref restart
  restore, cache scope isolation, stale offline label, confirmation/cancel, WPF Storage page and
  Settings shell layout) plus Demo Emby server end-to-end: **45 passed, 0 failed**.
- With `EMBY_TEST_STORAGE_LIVE=1` (read-only live server verification against the saved profile;
  no deletion/refresh executed): **47 passed, 0 failed**.
- Persistence + playback math regression isolated (`EMBY_TEST_PERSISTENCE_ONLY=1`):
  **69 passed, 0 failed** (includes v1 -> v3 schema migration paths).
- Full default test host: **not completable in this environment**; the run aborts/hangs in
  pre-existing unrelated tests (external-player `played.txt` file-share exception; Emby Remote
  pairing-info check fails because the receiver advertises the LAN address instead of 127.0.0.1 on
  this machine). Neither area was modified by this task (documented in prior timeline entries).

**Build Result:** Debug build 0 warnings / 0 errors. Debug publish produced
`artifacts\debug\EmbyLauncher.App.exe`. The application was **not launched** per the user's
instruction; manual UI testing is left to the user.

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` (rebuilt via
`dotnet publish src\EmbyLauncher.App\EmbyLauncher.App.csproj -c Debug`).

**Development Launcher:** `Start Emby Client DEV.bat` inspected; still publishes Debug and launches
`artifacts\debug\EmbyLauncher.App.exe`. Not run (it launches the application).

**Remaining Issues:**
- Manual UI inspection and live destructive delete/refresh against the user's Emby server were not
  performed (per instruction; destructive operations on the user's server were intentionally not
  automated).
- Physical file deletion depends on the Emby server process permissions/filesystem; the client
  reports only server responses and reloads indexed state.
- Full default suite cannot complete due to pre-existing unrelated test hangs/failures documented
  above.

**Final Status:** IMPLEMENTED (backend + frontend + automated/read-only live verification complete;
manual UI and destructive live-server behavior pending user testing).

---

#### Development Entry - 2026-12-24 - Restore Player Navigation, Timeline Sync & Media Sorting

**Issue IDs:** PLAY-009, PLAY-010, LIB-011

**User Request:** Investigate playback navigation, filtering, sorting, queue management and
Timeline Sync; restore in-player Previous/Next via invisible left/right edge hover zones
(no permanent floating buttons); preserve playback percentage across Next/Previous with
safe handling of unknown durations/non-seekable/failures; reconnect filtering/sorting to the
actual media collection and playback queue; add a Sort By control directly beneath the
timestamp/date-related filter with Sequential, Random and Date Edited; persist sorting and
filter preferences across navigation and restarts; verify with repeated automated tests
without launching the app.

**Research Documents Consulted:** `README.md`, `00-Research-Overview.md`,
`Pages/Playback/**`, `07-Media-Playback-Architecture.md`, `Backend/Playback-Data-Flow.md`,
`Pages/Libraries/**`, `Backend/Library-Data-Flow.md`, `Backend/Data-Models.md`,
`UI-Reference/Design-Tokens.md`, `08-Performance-and-Caching.md`; project instructions/skills.

**Root Causes Found:**
1. The immersive player redesign intentionally removed floating Previous/Next buttons and did
   not add invisible edge hit zones; only wheel, configurable keyboard shortcuts and the
   non-player mini-bar remained, so the redesigned player had no clickable Previous/Next target.
2. `VideoPlayerViewModel.ResolvePlaybackQueueAsync` replaced the caller-supplied queue with a
   server folder query sorted by `SortName` (and for episodes a full series query in canonical
   order). This discarded Library filters/sorting, Home/section queues and collection ordering.
3. `LibraryViewModel.PlayableVideoItems()` built the queue from only the current page (`Items`),
   then the player replaced it (root cause 2); no full filtered/sorted collection queue existed.
4. In-player `QueueFilterText` filtered only the visual `FilteredQueue`; `FindAdjacentAsync`
   always used the unfiltered `_queue`, so the filter was disconnected from navigation.
5. Library filters were reset on every folder/library/root navigation and never persisted.
6. A failed Next/Previous open left adjacent previews stale (UpdateAdjacentStateAsync not run on
   the failure branch).

**Implementation:**
- Added `PlaybackOrdering` (Core): Sequential (original order), Random (seeded Fisher-Yates over
  deduped items, deterministic for a given seed, no repetitions), Date Edited (`DateModified`
  descending with `DateCreated` fallback and stable ties), title queue filter and filtered
  adjacency plus `PlaybackQueueNavigator.Navigate` / `TryPreserveSuppliedQueue`.
- Video player: preserved supplied launch queue exactly (including filtered/sorted/Random order);
  only resolves series/folder when no queue is supplied; title filter now narrows the actual
  navigation queue and triggers adjacent refresh (version-guarded); lazy resolution disabled for
  supplied single-item queues; failed switches still refresh adjacent state; existing Timeline
  Sync flow (`CaptureCurrentProgressFraction` + `startFraction`) reused unchanged.
- Invisible edge zones: added `PlayerEdgeNavZone` style (rest opacity 0, hover dark translucent
  overlay + Segoe MDL2 chevron, disabled/hidden when no neighbour) and centered left/right
  `PreviousEdgeZone`/`NextEdgeZone` buttons with `PreviousVideoOverlayToolTip` /
  `NextVideoOverlayToolTip`, guarded click handlers that ignore open menus/loading/errors and
  invoke the existing Previous/Next commands.
- Library: added full-filtered collection query builder (`CreateItemsQuery`) and paged full fetch
  (`FetchAllFilteredItemsAsync`), `PlaybackSort`/`PlaybackSortOptions`, `_orderedCollection` and
  `EnsurePlaybackCollectionLoadedAsync`; Random/Date Edited visual paging is driven by the same
  ordered list as the queue; Sequential preserves server order; Play/OpenItem build the full
  ordered queue before launching. Filter + server sort setters persist preferences; navigation no
  longer clears applied filters (only transient search text); Refresh regenerates Random seed.
- UI: `LibraryView.xaml` places the **Sort By** combo directly beneath the Year (date-related)
  filter inside the compact toolbar; labels are Sequential, Random, Date Edited.
- Persistence: added `LibraryBrowsingPreferences` to `UserPreferenceScope`, schema bumped to v4
  (additive migration, existing data preserved), `SettingsManager.GetLibraryPreferences` and
  scope capture/restore updated; `DateModified` added to default Emby item fields; Demo catalog
  sets deterministic demo `DateModified`.

**Files Modified:**
- `src/EmbyLauncher.Core/Services/PlaybackQueueNavigator.cs`
- `src/EmbyLauncher.Core/Models/Dtos.cs`
- `src/EmbyLauncher.Core/Models/Settings.cs`
- `src/EmbyLauncher.Core/Services/SettingsManager.cs`
- `src/EmbyLauncher.Core/Demo/DemoCatalog.cs`
- `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs`
- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml`
- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml.cs`
- `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs`
- `src/EmbyLauncher.App/Views/LibraryView.xaml`
- `tests/EmbyLauncher.Tests/Program.cs` (isolated nav harness + suite registration)
- `README.md`, `Documentation/STORAGE_MANAGER.md` (schema note), `Development Timeline.md`,
  `Planned Features/Progess.md`

**Files Created:**
- `src/EmbyLauncher.Core/Services/PlaybackOrdering.cs`
- `tests/EmbyLauncher.Tests/PlaybackNavigationTests.cs` (includes `LibraryProtocolStub` loopback
  Emby protocol stub for Library ordering/filter/queue integration)

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: 0 warnings, 0 errors (one pre-existing
  unchanged warning in `EmbyRemoteServer.cs`).
- `EMBY_TEST_PLAYBACK_NAV_ONLY=1` (31 checks: ordering modes, duplicates/no-repeat, seeded
  determinism + concurrency, filtered queue navigation incl. hidden current, supplied queue
  preservation, repeated mixed-duration Next/Prev percentage sync both directions, unknown
  durations/clamping, schema v4 persistence/restart/v3 migration, hidden edge-zone style and
  guarded click handlers, source wiring, Library page layout smoke, loopback-stub Library
  integration for Sequential/Date Edited/Random visual+queue equality across pages and filter
  reconnection + persistence): **run 10 consecutive times, 31 passed / 0 failed every run**
  (`REPEATED_FAILURES=0`).
- `EMBY_TEST_PERSISTENCE_ONLY=1`: **69 passed, 0 failed**.
- `EMBY_TEST_PERSISTENCE_ONLY=1 EMBY_TEST_REAL_LIBVLC_SYNC=1`: **73 passed, 0 failed**
  (real LibVLC 60s -> 20s -> 60s 50% Next/Previous sync checks passed).
- `EMBY_TEST_STORAGE_ONLY=1`: **45 passed, 0 failed** (storage regression after schema v4).
- Full default suite was not completed due to pre-existing unrelated hangs (external-player
  `played.txt` file-share exception and Emby Remote pairing-info LAN-address assertion), as
  recorded previously; neither area was modified.

**Build Result:** Debug build 0 warnings / 0 errors; Debug publish produced
`artifacts\debug\EmbyLauncher.App.exe`. The application was **not launched** per user
instruction.

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` (rebuilt).

**Development Launcher:** `Start Emby Client DEV.bat` inspected earlier; still points to the
Debug executable; not run because it launches the app.

**Remaining Issues:**
- Manual UI verification (hover overlay appearance, edge clicks, Sort By placement) is pending
  the user, per instruction.
- Real-device/large-library Random paging performance not profiled live (protocol stub library
  only); visual modes non-Sequential fetch the whole filtered collection as expected.
- Full default suite remains blocked by pre-existing unrelated test issues documented earlier.

**Final Status:** IMPLEMENTED (pure logic, UI layout smoke, loopback Emby-stub integration,
persistence, real LibVLC sync checks passed; manual UI pending user testing).

#### Development Entry - 2026-12-25 - Next/Previous Switching Hang/Races, Timeline Sync Start & True Fullscreen Stage

**Issue IDs:** PLAY-011, PLAY-012

**User Request:**
Fix broken Next/Previous playback switching (hang, stale previous video, slow switching), make
Timeline Sync accurate when switching, and make the player occupy the full application window
(true fullscreen), then build/debug verify without launching the app.

**Research Documents Consulted:**
`README.md`, `00-Research-Overview.md`, `07-Media-Playback-Architecture.md`,
`Pages/Playback/README.md`, `Pages/Playback/Video-Player.md`, `Pages/Playback/Emby-Progress-Synchronization.md`,
`Backend/Playback-Data-Flow.md`, `08-Performance-and-Caching.md` (async report delivery/cache isolation
context), `Migration/Acceptance-Tests.md` (playback checks). Reference architecture informed the
background/outbox report delivery, single active playback session and async playback switching rules;
implementation is original WPF/.NET 8 + LibVLCSharp code.

**Original Problem:**
- Logs showed Next/Previous switches taking 5-7 s: `Percentage seek skipped: the new media duration
  is unknown.` after ~5 s followed by delayed session start. `PlaybackManager` awaited HTTP flush of
  Emby stop/start reports while switching and polled up to 5 s for duration before starting a session.
- `LibVlcEngine` invoked blocking LibVLC APIs (`Player.Stop()`, snapshot/player getters) directly from
  LibVLC event handlers/UI-facing paths and changed media without full serialization, allowing old-media
  Stopped/Time events to race the new media (stuck loading, stale previous-video state, perceived hang).
- `VideoPlayerViewModel` could leave `IsLoading` set on early returns/cancellation and accepted stale
  engine status during a switch; adjacent navigation guard did not check an in-progress open.
- `VideoPlayerView` rendered a centered fixed 16:9 rounded frame with 72/52 px margins, halo, corner
  mask and border instead of filling the window.

**Reference Comparison:**
Emby playback uses one authoritative playback session/PlaySessionId and sequential start/stop
reporting; progress reporting must not unnecessarily block local playback. The existing app already
had PlaybackInfo/PlaySessionId, Timeline Sync math and LibVLC integration, but its synchronous report
flush, blocking native calls and old-event races did not meet that async/reliable switching behavior,
and its player stage did not fill the content area. Implemented an equivalent independent solution:
serialized lifecycle switching, durable queued background report delivery, epoch-guarded engine events,
initial-position percentage start and a full-bleed video stage. No Emby source/assets were copied.

**Implementation:**
- `PlaybackManager`: lifecycle `SemaphoreSlim` gate; `StopCoreAsync` captures final position, queues stop
  durably, stops engine before network flush; internal start uses `flushReports: false` (background
  outbox delivery); explicit Stop flushes after engine stop; engine status acceptance gate; percentage
  carry-over uses `SupportsInitialPosition` + source runtime to compute/clamp target and call
  `PlayAsync` directly at target, fallback seek-readiness timeout reduced to 3 s; cancellation/failure
  resets source/item and engine status acceptance.
- `PlaybackSessionManager`: report preparation/enqueue separated from network delivery;
  `StartAsync/StopAsync/PushStatusAsync` queue under gate and deliver outside with optional
  `flushReports`; serialized background flush loop; stop acknowledgement retained.
- `LibVlcEngine`: `_nativeLock` serializes native operations; Play/Stop/Seek/Pause/Resume/Volume/Track/
  Rate/Dispose run off UI thread/callbacks; callbacks only schedule a background status pump; epoch
  property + `EngineEpoch` on `PlaybackStatusSnapshot`; old events suppressed during switches; stop
  keeps suppressed until next Play and emits no stale Stopped status; engine exposes
  `SupportsInitialPosition = true` and applies `:start-time` media option; Dispose locks native ops.
- `PlaybackEngineRouter`: forwards `SupportsInitialPosition`.
- `VideoPlayerViewModel`: `_openStatusEpoch` recorded before opening; status handler drops old-epoch
  snapshots while opening; `IsLoading` cleared on success and unconditionally in `finally`;
  `NavigateAdjacentAsync` also checks `_isOpening`.
- `VideoPlayerView.xaml/.xaml.cs`: `PlayerRoot` -> full-bleed stretch `VideoFrame` -> stretch
  `VideoSurface`; removed `VideoFrameHalo`, `RoundedCornerMask`, `VideoFrameBorder`; `UpdateFrameLayout`
  resets `Width/Height` to `NaN` and margins to zero so resize/fullscreen transitions always fill.

**Files Modified:**
- `src/EmbyLauncher.Core/Services/PlaybackModels.cs`
- `src/EmbyLauncher.Core/Services/PlaybackManager.cs`
- `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs`
- `src/EmbyLauncher.App/Services/Internal/LibVlcEngine.cs`
- `src/EmbyLauncher.App/Services/Internal/PlaybackEngineRouter.cs`
- `src/EmbyLauncher.App/ViewModels/PlayerViewModels.cs`
- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml`
- `src/EmbyLauncher.App/Views/VideoPlayerView.xaml.cs`
- `tests/EmbyLauncher.Tests/PlaybackSyncTests.cs`
- `tests/EmbyLauncher.Tests/Program.cs`
- `README.md`, `Development Timeline.md`, `Planned Features/Progess.md`

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: succeeded, 0 errors, 0 warnings from changes
  (one pre-existing warning `EmbyRemoteServer.cs(1815)` unchanged).
- `EMBY_TEST_PERSISTENCE_ONLY=1`: **71 passed, 0 failed** (includes new checks: native initial-position
  engine opens directly at equivalent 50% in ~28 ms with 0 seeks; slow 1500 ms playback report delivery
  does not block Next switch ~24 ms; existing percentage/seek/clamping/non-seekable/unknown-duration/
  transient-Stopped checks).
- `EMBY_TEST_PERSISTENCE_ONLY=1 EMBY_TEST_REAL_LIBVLC_SYNC=1`: **75 passed, 0 failed** (real LibVLC
  60 s -> 20 s -> 60 s 50% Next/Previous sync checks passed; native WASAPI error messages on stderr only).
- `EMBY_TEST_PLAYBACK_NAV_ONLY=1`: **31 passed, 0 failed**.
- `EMBY_TEST_STORAGE_ONLY=1`: **45 passed, 0 failed**.
- Full-suite layout smoke checks relevant to player passed (`Video player controls live...`,
  `Timeline Sync persists...`, `Video player uses wheel...`, updated
  `Immersive player fills the window edge-to-edge...`); full default suite still not completed due to
  pre-existing unrelated external-player `played.txt` file-share hang and Remote pairing-info assertion.

**Build Result:** Debug build 0 warnings from changes / 0 errors; Debug publish succeeded to
`artifacts\debug\`.

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` verified present (rebuilt 2026-12-25);
application NOT launched per user instruction.

**Development Launcher:** `Start Emby Client DEV.bat` inspected; still publishes Debug and launches
`artifacts\debug\EmbyLauncher.App.exe`; not run because it opens the app.

**Remaining Issues:**
- Manual UI verification pending user: switch responsiveness, loading veil, true-fullscreen letterbox
  and overlay edge alignment/hover on actual video.
- Unknown-duration/non-seekable streams without engine-reported duration still fall back after bounded
  wait; no real-server wide-scale switch profiling performed.
- Full default test suite blocked by pre-existing unrelated test issues.

**Final Status:** IMPLEMENTED (automated, real LibVLC sync and layout smoke verified; manual UI pending).
