# UI Reference — Component Inventory

Two inventories: (A) reference web/Electron components, (B) current launcher components that
should be reused or extended. Evidence tags as in `00-Research-Overview.md`.

## A. Reference components

| Component | Layer / source | Purpose | Data | Key interactions | Notes / state |
| --- | --- | --- | --- | --- | --- |
| `App` bootstrap + `apploader.js` | Hosted web (`index.html`, `apploader.js`, `app.js`) | Splash, module loader setup, route registration, app start handshake | `appStartInfo`, version, routes | Loads modules; calls `Emby.App.start` | Splash + SW registration; runtime stalled on SW under Electron 8.5.2 `[RUNTIME]` |
| `AppRouter` | `modules/approuter.js` | Hash routing, route registration/lookup, history back/forward, `getRouteUrl`, show* helpers | Route objects | Navigation commands, header buttons, redirects | 81/82 routes captured |
| `ConnectionManager` / `Credentials` / `ApiClient` | `modules/emby-apiclient/*` | Server connections, auth, saved credentials, REST, WebSocket, queries | server records, tokens, DTO JSON | Login, address switching, API calls | Plaintext tokens in web storage (do not copy) |
| `AppHeader` / header sections | `index.html`, `modules/appheader/appheader.js`, `app.js` | Fixed header with dynamic buttons/tabs | route flags, title, tabs | Back/home/menu/search/user/settings/cast/help | `headroom` hide on scroll |
| `NavDrawer` / `navdrawercontent` | `modules/navdrawer/*` | Slide-out navigation | current user, server, user views, app info | Open/close, select library/search/home/user/server/settings | Library drawer and settings drawer builders |
| `SettingsList` | `modules/settingslist/settingslist.js` | Renders settings menu (app/user/admin) | user, current user, apiClient | Select section; focuses `start` | Uses `getSettingsDrawerHtml` |
| `TabbedView` (+`baseTab`, `itemstab`, `maintabsmanager`) | `modules/tabbedview/*` | Tab headers & lazy tab content | tab definitions | Switch tabs, focus, `home` command | Used by Home, libraries, TV |
| `SectionsController` | `modules/tabbedview/sectionscontroller.js` | Renders home/list sections; fetches section items from `QueryOptions`/`Items`; focus preview | section descriptors, query options, items | Scroll/focus/load | 32.6 KB; not read line-by-line |
| `EmbyItemsContainer` + `CardBuilder` + `Listview` | `modules/emby-elements/emby-itemscontainer`, `modules/cardbuilder/cardbuilder.js`, `modules/listview/listview.js` | Item grids/rows/cards/lists | `BaseItemDto` items, card options (shape, fields, action, sideFooter, progress, preferArtistTitle, reportSearched, etc.) | Select/play/open, context menu, scroll, multiselect | Card option keys verified from `search.js` |
| `EmbyScroller` / `Scroller` / `ScrollButtons` | `modules/emby-elements/emby-scroller`, `modules/scroller/smoothscroller.js` | Scroll containers with focus/kinetic behavior | scroll config via data attributes | Wheel/touch/drag/focus/scroll buttons | `data-horizontal`, `data-focusscroll`, `data-centerfocus`, `data-forcescrollbar` |
| Web components (`emby-button`, `paper-icon-button-light`, `emby-select`, `emby-input`, `emby-toggle`, `emby-checkbox`, `emby-slider`, `emby-tabs`, `emby-progressring`, etc.) | `modules/emby-elements/*`, import map | Form controls, buttons, tabs, progress | bound values/options | Click/change/focus/gesture | Material icons via `md-icon` |
| `HomeView` / `HomeTab` / `Favorites` | `home/*` | Home tabs and sections | user, home sections, items | Tab switch, card actions, refresh | Inserted `appinfo`/`latestdownloads` |
| `SearchView` / `searchfields` | `search/search.js`, `search/searchfields.js` | Search input, abortable search, results sections | query term, top items, item types | Type/Enter, autofocus on `search` command | `search.js` fully read |
| `List` controller | `list/list.js` | Generic library/folder list | items, query state | Sort/filter/page/select | 19 KB downloaded, not fully read |
| `Item` controller | `item/item.js`, `item/item.html` | Item details for all types | full item, children, related | Play/favorite/watched/children navigation | 125 KB / 31.5 KB, partially read |
| `VideoOSD` | `videoosd/videoosd.js|html` | Playback overlay and controls | player state, tracks, queue, chapters, up-next | All transport/track/settings controls | Classes verified in HTML |
| `PlaybackManager` / `PlayQueueManager` / `CurrentPlayer` | `modules/common/playback/*`, `modules/playback/*` | Playback lifecycle, source/track selection, reporting, queue, remote commands | items, media sources, player state, sessions | Play/pause/seek/tracks/queue/report | Method list extracted; excerpts read |
| `libmpv` plugin + `mpvplayer` pages | `emby-theater-electron/plugins/*` | Native mpv playback + settings | options, mpv properties/events | Load/transport/tracks/settings | Verified native player contract |
| `Dialog` / `Alert` / `Confirm` / `Prompt` / `ActionSheet` / `Loading` | web modules (`modules/dialog*`, `actionsheet`, `loading`) | Modal dialogs, confirmations, action lists, loading overlay | titles/messages/options | Confirm/cancel/select | Promise-based helpers; CSS verified |
| `Toast` | `modules/toast/toast.js` | Transient messages | text | auto-dismiss | Not read line-by-line |
| `SkipIntro` / `UpNext` overlays | OSD `upNextContainer`; playback manager | Next episode / intro skip | next item/time | Play next / hide / skip | UpNext container verified; intro skip logic not inspected deeply |
| `SkinManager` / themes | `modules/skinmanager.js`, `themes/dark|light/theme.css` | Theme tokens/selection | theme id/options | Settings Display theme selector | CSS variables verified |
| `InputManager` / `FocusManager` / `LayoutManager` | `modules/common/inputmanager.js`, `focusmanager.js`, `layoutmanager.js` | Command routing, focus movement, TV/desktop layout | commands, focus scope, layout mode | Keys/remote/CEC/gamepad | `handleCommand` fully read |
| `Globalize` / `userSettings` / `appSettings` | `modules/common/*` | Localization lookup, per-user/server settings, local app settings | translation keys, settings | t() lookups, get/set | `appsettings.js` downloaded |
| `MediaInfo` / `PersonEditor` / `MetadataEditor` etc. | import map modules | Details info, admin editing | item streams/people | View/edit | Not fetched (deferred surfaces) |
| Electron bridges (`apphost`, `shell`, `filesystem`, `fullscreenmanager`, `serverdiscovery`, `wakeonlan`, `cec`) | `emby-theater-electron/*` | Native capabilities for web UI | commands, paths, servers | XHR custom-protocol calls | See `01-Application-Architecture.md` §4 |
| Electron window chrome | `main.js`, CSS control box buttons | Frameless transparent window + custom minimize/maximize/close | window bounds/state | Drag/move not explicitly implemented in main.js (native?) `[UNVERIFIED]`; control buttons click via web app | `windowstate.json` persisted on close |

## B. Current launcher components to reuse/extend (`src/`)

| Component | File | Role | Reuse / extension |
| --- | --- | --- | --- |
| `App` composition root | `App.xaml.cs` | Creates services/views/VM, restores session, applies culture/theme/appearance, exception handlers | Extend live theme application, single-instance, window placement, exit confirm |
| `MainWindow` | `MainWindow.xaml(.cs)` | Sidebar navigation, status, players host, mini player | Add back/forward, profile menu, dialogs, accessibility |
| `MainViewModel` | `ViewModels/AppViewModels.cs` | Navigation, shared commands, toasts, playback façade wiring, `AttachPlayers` | Add history stack, focus search/play-pause commands, notification gating |
| `SetupView`/`SetupViewModel` | `Views/SetupView.xaml(.cs)`, `AppViewModels.cs` | Profiles, auth, verification, connect | Add LAN discovery, server probe, state messaging; fix auth edge cases |
| `DashboardView`/`DashboardViewModel`/`HomeSection`/`ItemTile` | `Views/DashboardView.xaml`, `CatalogViewModels.cs` | Home hero/sections/tiles | Add server sections, Up Next, loading/error states, context menu |
| `LibraryView`/`LibraryViewModel` | `Views/LibraryView.xaml`, `CatalogViewModels.cs` | Browse hierarchy with filters/sort/paging/grid-list | Add type-specific templates, breadcrumbs, sort/persist fixes |
| `DetailsView`/`DetailsViewModel` | `Views/DetailsView.xaml`, `CatalogViewModels.cs` | Metadata, people, media info, children | Add loading state, related rows, actions expansion |
| `SearchView`/`SearchViewModel` | `Views/SearchView.xaml`, `CatalogViewModels.cs` | Server-side search | Add sectioned results/type chips, recent searches, debounce/cancel, focus |
| `SettingsView`/`SettingsViewModel` | `Views/SettingsView.xaml`, `SettingsViewModels.cs` | 21-section settings center | Wire unused prefs, live apply, dialogs, access gating, server sync (optional) |
| `ServerView`/`PlayersView`/`DiagnosticsView` | `Views/*.xaml`, `AppViewModels.cs` | Server info, player config, logs | Align with server admin/profile menus; add playback diagnostics |
| `VideoPlayerView`/`VideoPlayerViewModel` | `Views/VideoPlayerView.xaml(.cs)`, `PlayerViewModels.cs` | Internal video playback UI | Add Up Next, chapters, speed, aspect, subtitle style/delay |
| `AudioPlayerView`/`AudioPlayerViewModel`/`MiniPlayerView` | `Views/AudioPlayer*.xaml`, `PlayerViewModels.cs` | Internal audio playback + mini player | Add queue editing, sleep timer optional, wire quality prefs |
| `Internal/LibVlcEngine`, `PlaybackEngineRouter`, `AppPlaybackFacade` | `App/Services/Internal/*` | LibVLC engine + routing | Extend `IPlaybackEngine` capabilities; keep single active engine |
| `PlaybackManager`, `PlaybackSessionManager`, `MediaSourceResolver`, `PlaybackModels`, `MediaResolver` | `Services/*` | Playback orchestration/session/reporting/source resolution | Add PlaybackInfo negotiation, PlaySessionId, command coverage |
| `Players/*` | `Core/Players/*` | MPC-HC, VLC, mpv IPC, custom external adapters | Keep opt-in; fix fidelity gaps |
| `ConnectionManager`, `EmbyApiClient`, `WebSocketManager`, `AuthenticationResults` | `Services/*` | Connections/auth/API/WS | Add discovery, WS hardening, new endpoints |
| `SettingsManager`, `AppLogger`, `CopyPayload`, `ImageCache`, `PresentationFormat`, `ServerAdministrationService` | `Services/*` | Persistence/logging/redaction/cache/formatting/admin | Harden as per blueprints |
| `Converters`, `Themes`, `ContextMenuBehavior`, `ClipboardService`, `ShortcutService` | `App/*` | UI plumbing | Extend tokens/styles/menus/shortcuts |
