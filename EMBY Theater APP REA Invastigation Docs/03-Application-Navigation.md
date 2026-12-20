# 03 — Application Navigation

Navigation in Emby Theater is **hash-routed in the hosted web frontend** (`Emby.App` / `appRouter`).
The Electron shell does not know about pages; it only loads `https://tv.emby.media/index.html?autostart=false`
and forwards hardware/media keys (plus CEC commands) to `inputmanager.trigger('<command>')`
(see `01-Application-Architecture.md` §3.7). `[SRC-ELEC]` `[SRC-WEB]`

## 1. Router mechanics

Source: `live-evidence/local-emby-web-4.10.3.0/app.js`, `modules/approuter.js`,
`modules/common/inputmanager.js`. `[SRC-WEB]`

- Routes are registered with `appRouter.addRoute({...})` during `onAppReady` in `app.js`.
- A route object can carry: `path`, `contentPath` (HTML template), `templateType`
  (`settings`, `sections`, `home`), `type` (`home`, `settings`, `video-osd`), `controller`
  (JS module), `controllerType:"module"`, `title`, `icon`, `section`, `anonymous`, `startup`,
  `defaultTitle`, `settingsType` (`user` for per-user preferences), `category`, `order`,
  `features/roles/minServerVersion` gating, `searchButton`, `drawer`, `clearBackdrop`,
  `settingsTheme`, `adjustHeaderForEmbeddedScroll`, `enableMediaControlTV`, `backButton`.
- Startup routes live under `section:"startup"` and are marked `anonymous:true, startup:true,
  drawer:false, searchButton:false, userButton:false`. They are used when no server/user is
  chosen. The welcome screen route is `/startup/welcome.html`.
- Route identity helpers: `appRouter.getRouteUrl(nameOrItem, params)` and `appRouter.back()`,
  `goHome()`, `showSearch()`, `showSettings()`, `showFavorites()`, `showGuide()`, `showLiveTV()`,
  `showRecordedTV()`, `showNowPlaying()`. `inputmanager` calls these for commands (`back`,
  `home`, `settings`, `search`, `favorites`, `guide`, `livetv`, etc.).
- The home screen and list pages are dynamic: the actual media path encodes `serverId`,
  `parentId`, `itemId`, `collectionType`, `topParentId`, `section`, `userId` query parameters.
  In the app's runtime observable URL (after a route loaded during the optional runtime test)
  the path after the shell looked like `#!/startup/welcome.html` (hash bang routing).
- Full captured route-object lists are in:
  - `live-evidence/local-emby-web-4.10.3.0/routes.txt` (81 objects) and `routes-extract.txt`
  - `live-evidence/tv-emby-media/routes.txt` (82 objects)

## 2. Top-level user flow

```
[First run / no saved login]
  splash  (apploader; hosted web app)
    └─ /startup/welcome.html          "Welcome to Emby" + Next         (captured [RUNTIME])
         ├─ /startup/welcome_settings.html  startup behaviour settings
         ├─ /startup/selectserver.html      server list (LAN discovery / saved servers)
         │    └─ /startup/manuallogin.html?serverId=..&user=..
         └─ /startup/manualserver.html      enter a server address manually
              └─ /startup/login.html        (login for selected server)
                   └─ /home                  main shell (needs authenticated session)

[Signed in]
  /home  (tabs: Home | Favorites; dynamic sections from server)
    ├─ media library folder/list route (libraryview style: serverId + parentId + collectionType)
    │    └─ /item?id=<itemId>&serverId=<id>   details for movie/series/season/episode/album/track
    │         └─ playback (videoosd player overlay / audio now-playing)
    ├─ /search                               search page
    ├─ /settings                             settings center (app, user, server)
    ├─ /livetv, /tv                          Live TV guide/channels (when server advertises it)
    ├─ /music, /books, /games, /videos       special library roots
    ├─ /favorites (as Home tab)              favorites list
    └─ header drawer: Home, Search, My Media (user views), user/profile, sign out
```

## 3. Route table (local `/web` 4.10.3.0) — functional grouping

`tv.emby.media` 26.0.58 has the same table plus `/pluginview`. `[SRC-WEB]`

### 3.1 Startup / authentication (anonymous)

| Path | Controller | Notes |
| --- | --- | --- |
| `/startup/welcome.html` | `startup/welcome.js` | title `Welcome` screen; observed `[RUNTIME]` |
| `/startup/welcome_settings.html` | `startup/welcome_settings.js` | configuration choices during onboarding |
| `/startup/selectserver.html` | `startup/selectserver.js` | title `HeaderSelectServer`; list/list.html shell |
| `/startup/manualserver.html` | `startup/manualserver.js` | manual host entry |
| `/startup/login.html` | `startup/login.js` | login for chosen server, list template |
| `/startup/manuallogin.html` | `startup/manuallogin.js` | username/password form (observed `[RUNTIME]`) |
| `/startup/connectlogin.html` | `startup/connectlogin.js` | Emby Connect sign-in |
| `/startup/connectsignup.html` | `startup/connectsignup.js` | Emby Connect account creation |
| `/startup/forgotpassword.html` | `startup/forgotpassword.js` | password recovery |
| `/startup/forgotpasswordpin.html` | `startup/forgotpasswordpin.js` | PIN recovery |

### 3.2 Main browsing

| Path | Controller | Title / type | Notes |
| --- | --- | --- | --- |
| `/home` (aliases `/home.html`, `/home/home.html`) | `home/home.js` | Home (`type:"home"`) | `contentPath /home/home.html`; tabs Home/Favorites; `tabbedview` container |
| `/home_horiz/home.html` | `home_horiz/home.js` | Home (`headerTabs`) | TV-style horizontal library tabs (live TV, music, audiobooks, movies, tvshows, other) |
| `/favorites` | `favorites/favorites.js` | Favorites | template `sections`, contentPath none (controller renders) |
| `/search` | `search/search.js` | — | template `sections`, contentPath none |
| `/list/list.html` | `list/list.js` | — | generic list/folder page used by library views and many admin routes (`canRefresh`, `supportsThemeMedia`) |
| `/item`, `/item/item.html` | `item/item.js` | — | item details page (`supportsThemeMedia`, `searchButton:"!tv"`, `userButton:"!tv"`) |
| `/videoosd/videoosd.html` | `videoosd/videoosd.js` | type `video-osd` | playback overlay page (see `Pages/Playback`) |
| Library roots `/music`, `/tv`, `/books`, `/games`, `/videos` | `music/music.js`, `tv/tv.js`, `books/books.js`, `games/games.js`, `videos/videos.js` | — | specialized library templates (`music.html`, etc.) |
| `/livetv` | `livetv/livetv.js` | LiveTV | guide/channels |
| `/metadatamanager` | `metadatamanager/metadatamanager.js` | Metadata Manager | admin only |

### 3.3 Settings — application, user, server

| Path | Controller | Title | `settingsType` / category | Observed role |
| --- | --- | --- | --- | --- |
| `/settings` | `settings/settings.js` | Settings | root settings page | uses `settingslist.js` (`getMenuItemsHtml` = `getSettingsDrawerHtml`) |
| `/settings/appgeneral.html` | `settings/appgeneral.js` | General | app (`category:"General"`) | client-side app preferences for this app/client |
| `/settings/appplayback.html` | `settings/appplayback.js` | Playback | app (`category:"Playback"`) | app playback quality/streaming preferences |
| `/settings/keyboard.html` | `settings/keyboard.js` | `HeaderKeyboardAndRemote` | — (gated by `appHost.supports('keyboardsettings')`) | keyboard/remote info/controls |
| `/settings/display.html` | `settings/display.js` | Display | `user`, `General`, order 0 | theme, UI display, per-user |
| `/settings/homescreen.html` | `settings/homescreen.js` | `HeaderHomeScreen` | `user`, `General`, order 1 | home screen sections editor |
| `/settings/playback.html` | `settings/playback.js` | Playback | `user`, `Playback`, order 2 | per-user playback prefs |
| `/settings/subtitles.html` | `settings/subtitles.js` | Subtitles | `user`, `Playback`, order 3 | subtitle mode/profile/appearance |
| `/settings/profile.html` | `settings/profile.js` | Profile | `user`, icon `person`, role `EnableUserPreferenceAccess` | user name/avatar/password |
| `/settings/notifications.html` | `settings/notifications.js` | Notifications | `user`, `Playback`, order 1001, `featureId:"notifications"`, `minServerVersion:"4.8.0.20"` | notification prefs |
| `/settings/cameraupload.html` | `settings/cameraupload.js` | `HeaderCameraUpload` | gated by `supports('cameraupload')` | camera upload settings |
| `/settings/download` | `settings/download/download.js` | Downloads | gated by `supports('sync')` | offline downloads |
| `/applogs`, `/applog` | `logs/logs.js`, `logs/log.js` | Logs | gated by `supports('applogger')` | client logs |

Server administration settings routes (shown in the settings center only when the user is an
administrator and `showServerSettings()` is true):

| Path | Controller | Title |
| --- | --- | --- |
| `/dashboard`, `/dashboard.html` | `dashboard/dashboard.js` | Dashboard |
| `/dashboard/settings` | `dashboard/settings.js` | General (server settings) |
| `/dashboard/releasenotes.html` | `dashboard/releasenotes.js` | `HeaderEmbyServerReleaseNotes` |
| `/serveractivity` | `dashboard/serveractivity.js` | (activity log) |
| `/users`, `/users/user`, `/users/new` | `users/users.js`, `users/user.js`, `users/usernew.js` | Users / `HeaderNewUser` |
| `/librarysetup` | `librarysetup/librarysetup.js` | Library |
| `/livetvsetup`, `/livetvsetup/guideprovider.html`, `/livetvsetup/livetvtuner.html` | `livetvsetup/*` | Live TV setup |
| `/network` | `network/network.js` | Network |
| `/transcoding` | `transcoding/transcoding.js` | Transcoding |
| `/database` | `server/database/database.js` | Database |
| `/conversions`, `/serverdownloads` | `server/sync/sync.js` | Conversions / Downloads |
| `/scheduledtasks`, `/scheduledtask` | `scheduledtasks/*` | `HeaderScheduledTasks` |
| `/logs`, `/log` | `logs/logs.js`, `logs/log.js` | Logs |
| `/devices`, `/devices/device.html`, `/devices/cameraupload.html` | `devices/*` | Devices |
| `/plugins`, `/plugins/install` | `plugins/plugins.js`, `plugins/addpluginpage.js` | Plugins |
| `/apikeys` | `apikeys/apikeys.js` | `HeaderApiKeys` |
| `/embypremiere` | `embypremiere/embypremiere.js` | Emby Premiere |
| `/fileselection` (not in captured list) / `/configurationpage` / `/genericui` | plugin pages | plugin-provided UI |

### 3.4 Server setup wizard (target server only)

`/wizard/wizardstart.html`, `/wizard/wizardagreement.html`, `/wizard/wizarduser.html`,
`/wizard/wizardlibrary.html`, `/wizard/wizardremoteaccess.html`, `/wizard/wizardfinish.html`
with controllers in `wizard/*`. These belong to **Emby Server's web interface**, not to the
desktop client's own onboarding; document as server-admin surface.

### 3.5 Other registered paths

`/index.html`, `/`, `/strings/`, `/modules/common/strings/` (static string resources),
`/pluginview` (only in tv.emby.media 26.0.58). `[SRC-WEB]`

## 4. Header, drawer and navigation controls

From `modules/navdrawer/navdrawercontent.js` and `index.html` (`[SRC-WEB]`):

- The header has sections `headerLeft`, `headerMiddle` (`sectionTabs`), `headerRight`; buttons are
  inserted per route flags: back, home, menu/drawer, help, cast, search, user, settings, and for
  the desktop shell the transparent window control buttons (`minimize`, `maximize`, `close` via
  Material icons `remove`, `crop_square`, `close`) — the latter are visible in the genuine
  welcome screenshot. `[RUNTIME]` `[SRC-WEB]`
- **Library drawer** (`getLibraryDrawerHtml` → `getDrawerHtml(type=1)`):
  user name/avatar (with "Change User"), current server name (if multiserver) with "Change Server",
  Home, Search, "My Media" header, conditional Downloads, each user view (library) as a nav item,
  Metadata Manager (admin, non-TV) and Playlists/Collections section entries (non-TV).
- **Settings drawer** (`getSettingsDrawerHtml` → `getDrawerHtml(type=2)`): app settings group
  (title = app name or "Settings"; version number), user preferences group (title = user name),
  then admin items only when `user.Policy.IsAdministrator && showServerSettings()`:
  Emby Server header (version), Manage Server, Settings, Users, Emby Premiere, Library, Live TV,
  Network, Transcoding, Database, Conversions, Scheduled Tasks, Logs, then Devices, Downloads,
  Camera Upload, Advanced (Plugins, API Keys, Metadata Manager), and plugin pages grouped by
  `MenuSection` (`server`, `transcoding`, `devices`, `advanced`).
- Settings center page (`settings/settings.js`) uses `modules/settingslist/settingslist.js` with
  a secondary sidebar (`dynamicRoutes` rendered from `getSettingsDrawerHtml` with
  `selectServer`/`signOut` enabled). This is the reference behavior for the current launcher's
  grouped Settings center (which already has three groups, see `SettingsViewModels.cs`).
- TV layout differences (`layoutmanager.tv`) include a user row, server row, and settings row in
  the drawer with secondary text; TV home tabs can be horizontal per library type
  (`home_horiz/home.js`).

## 5. Input command map (navigation commands)

`modules/common/inputmanager.js` `handleCommand(name, options)` (`[SRC-WEB]`) — relevant cases:

| Command | Action |
| --- | --- |
| `up/down/left/right` | `focusmanager.move*`; edges emit `moveupedge/movedownedge/moveleftedge/moverightedge`; left/right may be consumed by editable inputs |
| `home` | `appRouter.goHome()` |
| `settings` | `appRouter.showSettings()` |
| `back` / `forward` | `appRouter.back()` / `forward()`; Electron `apphost.getKeyOptions().keyMaps.back = [8 (Backspace), 27 (Esc)]` |
| `select` | click focused element; Enter/Gamepad A mapping in `input/keyboard.js` |
| `menu`, `info` | currently only dispatches event (no global router action) |
| `search` | `appRouter.showSearch()` |
| `favorites` | `appRouter.showFavorites()` |
| `guide`, `recordedtv`, `livetv` | Live TV router |
| `next`, `nexttrack`, `previous`, `previoustrack` | playbackManager next/previous track |
| `nextchapter`, `previouschapter` | playbackManager chapter navigation |
| `play`, `pause`, `playpause`, `stop` (`stop` de-bounced 1s) | playbackManager transport |
| `mute`, `unmute`, `togglemute`, `volumeup`, `volumedown` | playbackManager volume |
| `channelup`, `channeldown` | Live TV channel change (if current item Type `TvChannel`) else playbackManager channel |
| `changezoom` | toggle aspect ratio |
| `changeaudiotrack`, `changesubtitletrack` | cycle streams |
| `fastforward`, `rewind` | seek relative |
| `togglefullscreen` | toggle fullscreen |
| `disabledisplaymirror`, `enabledisplaymirror`, `toggledisplaymirror` | display mirroring |
| `repeatnone`, `repeatall`, `repeatone` | repeat mode |
| `nowplaying` | now playing view |
| `save`, `screensaver`, `refresh`, `changebrightness`, colour keys | accepted but no action in this handler |

Hardware keys in Electron are translated by `onAppCommand` before reaching `inputmanager`
(list in `01-Application-Architecture.md` §3.7). The CEC path (`cec/command-map.js`) maps TV
remote key codes to the same command vocabulary.

## 6. Navigation behavior in the running shell (observed) `[RUNTIME]`

- Initial load → hosted `index.html?autostart=false`; route after app start was
  `#!/startup/welcome.html` after the service-worker workaround.
- The app automatically proceeded to a sign-in route styled on the startup template:
  `#!/startup/manuallogin.html?serverId=<local-id>&user=<local-user>` with heading
  "Sign in to <server name>", fields Username (prefilled), Password, buttons Sign In / Cancel /
  Forgot Password? / Change Server. This is recorded from DOM text; the sign-in screen screenshot
  was intentionally not retained (contains local machine/user names).
- No authenticated navigation was performed for this research. All logged-in page flows below
  are documented from the hosted frontend code, not from observed runtime.

## 7. Implementation Blueprint for Emby External Launcher

- **Current navigation** is `MainViewModel.Navigate(AppPage)` with an enum (`Setup, Dashboard,
  Libraries, Details, Search, Server, Players, Diagnostics, Settings`; see
  `ViewModels/AppViewModels.cs:43-48`) and cached views. Keep this WPF navigation for the native
  rebuild; do not embed the web client.
- Add the missing user-facing surfaces identified from the reference routes:
  Startup/Setup is already covered by `SetupView` (profiles, auth, verification); add a
  "Change User" / user-selection command (partially exists via `SetupViewModel`/dashboard user
  selection) and a real Settings secondary navigation grouped as App / User preferences / Server
  admin (already present in `SettingsViewModel.BuildNavigation`; align labels and order with
  `Pages/Settings/Settings-Navigation.md`).
- Commands that must exist for parity: Home, Back, Search, Settings, Favorites, Guide/Live TV
  (optional), Next/Previous, Play/Pause/Stop, Volume/Mute, Fullscreen, Tracks, Repeat.
  `MiniPlayerView` audio continuation already exists (`PlaybackPreferences.ContinueAudioWhileNavigating`).
- Use `MainViewModel` page titles, active flags and sidebar commands for all new pages. Do not
  add hash-routing/remote HTML.
- **Acceptance:** every route listed in §3.1–3.3 has either a corresponding WPF page/state or a
  documented out-of-scope decision; navigation commands in §5 have keyboard bindings and tests.
