# Other — Navigation Controls

Evidence: `[SRC-WEB]` `index.html` header markup, `app.js` route flags, `modules/navdrawer/navdrawercontent.js`, `modules/common/inputmanager.js`, `modules/input/keyboard.js` (partial), `modules/appheader/appheader.js` module; `[SRC-ELEC]` `main.js`, `apphost.js`,
`fullscreenmanager.js`, `scripts/appclose.js`; `[RUNTIME]` header window buttons and welcome page
observed in screenshots/DOM. Current launcher `MainWindow.xaml`, `MainViewModel`.

## 1. Header and global controls (reference)

| Control | Placement | Behavior / conditions | Evidence |
| --- | --- | --- | --- |
| Back | `headerLeft` | `approuter.back()`; hidden on some routes (route flags `backButton` false etc.); key Backspace/Esc via apphost `keyMaps.back` | `[SRC-WEB]` `inputmanager` `back`; `[SRC-ELEC]` `apphost.js` |
| Home | header/drawer | `approuter.goHome()`; `home` command; desktop drawer home entry | `inputmanager.js`; `navdrawercontent.js` |
| Menu / drawer toggle | `headerLeft` | opens library drawer; drawer groups: user, server, Home, Search, My Media views, Downloads (conditional), Playlists/Collections sections (non-TV) | `navdrawercontent.js` `getLibraryDrawerHtml` |
| Search | `headerRight` | `approuter.showSearch()`; hidden on TV for many routes (`searchButton:"!tv"`) | `inputmanager.js`; route flags |
| User/profile menu | `headerRight` | opens user menu (`appRouter.showUserMenu()` → `modules/backmenu/backmenu.js`): observed strings include Exit, Change Server, Change User, Sign Out, Sleep, Shutdown (runtime DOM) | `approuter.js`; `[RUNTIME]` |
| Settings | `headerRight`/drawer | `approuter.showSettings()`; desktop drawer has Settings row with app name/version secondary text | `inputmanager.js`; `navdrawercontent.js` |
| Cast | `headerRight` (hidden unless available) | Chromecast helpers exist in import map (`chromecastHelper`), disabled in Electron (`//features.push('chromecast')` commented in `apphost.js`) | `apphost.js`; `index.html` button class |
| Help | `headerRight` (route `helpUrl` may show help button) | opens support article URL; many routes define `helpUrl` | `app.js` route objects (`helpUrl`) |
| Window controls | top-right of Electron window | minimize (`remove`), maximize/restore (`crop_square`), close (`close`) buttons; `controlBoxButton` classes; close triggers Electron `onWindowClose` / app exit menu flow | welcome screenshot `[RUNTIME]`; `[SRC-WEB]` DOM observed via CDP |

- Header is `skinHeader` with `headerLeft`, `headerMiddle` (`.sectionTabs`), `headerRight`;
  uses `headroom` (hide on scroll down, show on scroll up) and backdrop blur where supported.
- Route flags control header buttons: `drawer`, `searchButton`, `userButton`, `settingsButton`,
  `backButton`, `homeButton`, `headerTabs`, `defaultTitle`, `clearBackdrop`, `headerBackground`,
  `secondaryHeaderFeatures`, `enableMediaControlTV`.
- Drawer content groups are collapsible (`emby-collapse`), with `data-listid` to persist
  expanded state in user settings (`nav-list-<listid>` in `navdrawercontent.js` `getItemsSection`).
- TV layout uses larger focus and a user/server/settings header inside the drawer instead of
  top-right buttons (`_layoutmanager.default.tv` branches).
- App host window states: `setWindowState('Normal'|'Maximized'|'Minimized'|'Fullscreen')` sends
  `electronapphost://windowstate-*` (`apphost.js`); main maps `Maximized→Fullscreen` in
  `setWindowState`, stores `restoreWindowState` when minimized and restores previous state on
  un-minimize; emits `document.windowState` + `windowstatechanged` event to the page.
  `fullscreenmanager.js` `requestFullscreen` → `setWindowState('Maximized')`,
  `exitFullscreen` → `'Normal'`, `isFullScreen()` true for Maximized/Fullscreen.
- Electron `apphost.js` IDs: `getWindowState`, `setWindowState`, `appName`, `appVersion`,
  `deviceName`, `deviceId`, `supports(command)`, `exit`, `sleep`, `restart`, `shutdown`,
  `getKeyOptions` (`handleAltLeftBack`, `handleAltRightForward`, `keyMaps.back=[8,27]`),
  `setTheme` (updates `<meta name="theme-color">`), `setUserScalable`, `deviceIconUrl` (GitHub
  raw Emby logo), `init` (resolved Promise).
- `shell.js` child-process API: `shell.exec(options)` returns `{id, promise}`; sets window
  state Minimized while external process runs (if apphost supports windowstate); restores on
  child close; `shell.close(id)`, `shell.openUrl(url)`; `shell.canExec=true`.
- `scripts/appclose.js` exposes `window.AppCloseHelper.onClosing` used when app exits.

## 2. Current launcher (baseline)

- `MainWindow.xaml`: left sidebar with Browse/Settings groups (Home, Libraries, Search, Server
  info, Settings, Players, Connection, Diagnostics), active-page highlight, status area and
  Disconnect button; `MainViewModel.Navigate(AppPage)` swaps cached views, sets titles/flags,
  triggers page loads, optional 180 ms transition.
- `MainViewModel` commands/events for navigation; `ShortcutService` global shortcuts; dashboard/
  library back/breadcrumb commands exist inside pages.
- Missing vs reference: user/profile menu in header; drawer-style collapsible library list;
  global back/forward UI; window placement persistence; TV mode; exit/sleep/shutdown menu.

## Implementation Blueprint for Emby External Launcher

- **Keep sidebar navigation** (it is a sensible desktop pattern); optionally add an app-level
  top bar with Back/Home buttons for sub-pages (Details/Library stack) if not already present
  in views. Avoid adding a slide-out web drawer.
- **Back/Forward stack:** `MainViewModel` maintain a navigation history stack
  (`List<PageState>`, index) set by `Navigate` (suppress during Back/Forward); commands
  `BackCommand`/`ForwardCommand`; Alt+Left/Alt+Right and back button call them; details
  child navigation pushes state. Tests for stack behavior.
- **Profile/user menu:** add a compact account area (user avatar/name, server name) in the
  sidebar/status region with menu actions: Change User (choose from available users / disconnect
  to Setup), Switch Server/Profile (existing profiles), Sign Out, Settings, Exit. Do not add
  Sleep/Shutdown.
- **Window state:** persist window bounds/maximized state in settings; add fullscreen toggle
  for player (already) using standard WPF `WindowState`/`WindowStyle=None`; test on multi-monitor.
- **Exit:** wire `ConfirmBeforeExit` to `MainWindow.Closing`; `App.OnExit` stops playback and
  disposes services (verify existing disposal).
- **Acceptance:** back/forward behave across Library → Details → child; sidebar active page
  updates; shortcuts for search/play pause work; window placement restored; confirm-exit works;
  playback stop reported on close (stub test).
