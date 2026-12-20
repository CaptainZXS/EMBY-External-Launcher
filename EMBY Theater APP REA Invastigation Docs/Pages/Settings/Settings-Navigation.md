# Settings — Settings Navigation

Evidence: `[SRC-WEB]` `settings/settings.js` (`SettingsView` constructs `SettingsList(view,
{userId: params.userId, apiClient: params.serverId ? connectionManager.getApiClient(params.serverId)
: currentApiClient(), start: params.start})`), `settingslist.js`, `navdrawercontent.js`
(`getAppSettingsMenuItems`, `getAdminMenuItems`, `getSettingsDrawerHtml`, `sortRoutes`,
`mapRouteToMenuItem`, `getUserSettingsRoutes`), `app.js` settings route objects.

## 1. How the settings page is built

- `settings/settings.js`:
  - requires `navdrawercontent`, `settingslist`, `connectionmanager`, `baseview`.
  - `getMenuItemsHtml(listOptions)` returns `navdrawercontent.getSettingsDrawerHtml(listOptions)`.
  - creates `new SettingsList(view, { userId: params.userId, apiClient:
    params.serverId ? connectionManager.getApiClient(params.serverId) : connectionManager.currentApiClient(),
    start: params.start })` — `start` preselects a section by `data-section`/nav id.
  - delegates `onBeginResume`, `onResume`, `onPause`, `destroy` to `settingsList`; settings page
    uses the shared scroller/backdrop and clears backdrop.
- `settingslist.js` `renderSettings`:
  - `apiClient.getUser(userId || apiClient.getCurrentUserId())` → `apiClient.getCurrentUser()` →
    builds `listOptions` { apiClient, user, loggedInUser, userImage:true, selectServer:true,
    signOut:true, itemClass:"navMenuOption-settings ...", itemsContainerClass: ...,
    home:false, search:false, collapsible:false, header:false, border:false, highlight:!tv,
    asideIcon:true, contextMenu:false, itemBackground:tv, headerClass:"navMenuHeader-settings" };
  - renders `getMenuItemsHtml(listOptions)` into `.dynamicRoutes`;
  - on resume with `options.autoFocus` or `options.start`, focuses the matching
    `[data-section="<start>"]` nav item, otherwise first item.
- Menu order: `app settings routes` then `user settings routes` then admin items (if admin).
  Route sorting by `order` (default 1000) then localized `title` (A→Z).
- User settings routes are filtered by `getUserSettingsRoutes(user, apiClient, loggedInUser)`:
  keep route.type==="settings" && route.settingsType==="user" && `appRouter.validateUserAccessToRoute`;
  drop routes whose `featureId` is in `user.Policy.RestrictedFeatures`, and routes whose
  `minServerVersion` is newer than the connected server. `mapRouteToMenuItem` appends
  `?userId=<user.Id>&serverId=<user.ServerId>` and uses the translated route title + icon.
- App settings group is only listed when `user.Id === loggedInUser.Id` (viewing your own
  settings); route categories/order/title/icon come from route definitions.

## 2. Menu item inventory (verified from route flags / nav code)

### App/client settings (this device)

| Order | Title | Route | Controller | Icon | Notes |
| --- | --- | --- | --- | --- | --- |
| 1 | General | `/settings/appgeneral.html` | `settings/appgeneral.js` | `&#xe8b8;` | category General, `settingsTheme` |
| 1 | Playback | `/settings/appplayback.html` | `settings/appplayback.js` | `&#xe038;` | category Playback |
| 2 | `HeaderKeyboardAndRemote` | `/settings/keyboard.html` | `settings/keyboard.js` | `&#xe312;` | gated `appHost.supports('keyboardsettings')`; templateType `sections` |
| — | Camera Upload | `/settings/cameraupload.html` | `settings/cameraupload.js` | photo_camera | gated `supports('cameraupload')` |
| — | Downloads | `/settings/download` | `settings/download/download.js` | `&#xe5db;` | gated `supports('sync')` |
| — | Logs | `/applogs`, `/applog` | `logs/*` | — | gated `supports('applogger')`? (route existence in routes list); client log viewer |

### User preferences (server-side per user)

| Order | Title | Route | Controller | `featureId` / gates | Category |
| --- | --- | --- | --- | --- | --- |
| 0 | Display | `/settings/display.html` | `settings/display.js` | — | General |
| 1 | `HeaderHomeScreen` | `/settings/homescreen.html` | `settings/homescreen.js` | — | General |
| 2 | Playback | `/settings/playback.html` | `settings/playback.js` | — | Playback |
| 3 | Subtitles | `/settings/subtitles.html` | `settings/subtitles.js` | — | Playback |
| — | Profile | `/settings/profile.html` | `settings/profile.js` | role `EnableUserPreferenceAccess`, icon `person` | — |
| 1001 | Notifications | `/settings/notifications.html` | `settings/notifications.js` | `featureId:"notifications"`, `minServerVersion:"4.8.0.20"` | Playback |
| — | Camera Upload | `/settings/cameraupload.html` | `settings/cameraupload.js` | gated | — |

Notes: routes have `hideDrawerWithOtherUserIdParam:!0` for user settings (hide the drawer when
viewing another user's settings via params); `searchButton:"!tv"`.

### Admin (Emby Server) group (only when administrator and `showServerSettings()`)

Menu entries built by `getAdminMenuItems` (not all are `type:"settings"`; they link to server admin
routes which render within the same shell):

1. Header `Emby Server` with version secondary text.
2. Manage Server (`/dashboard` or `/` + manage route via `getRouteUrl("manageserver")`),
   Settings (`/dashboard/settings`), Users (`/users`), Emby Premiere (`/embypremiere`),
   Library (`/librarysetup`), Live TV (`/livetvsetup`), Network (`/network`),
   Transcoding (`/transcoding` unless plugin menu has Transcoding group), Database (`/database`),
   Conversions (`/conversions?mode=convert`), Scheduled Tasks (`/scheduledtasks`), Logs (`/logs`),
   plugin pages with `MenuSection:"server"`/`"transcoding"`, Devices (`/devices`),
   Server Downloads (`/serverdownloads`), Camera Upload (`/devices/cameraupload.html`),
   plugin pages for `"devices"`, then divider `Advanced`: plugin pages, Plugins (`/plugins`),
   API Keys (`/apikeys`), Metadata Manager (`/metadatamanager`, non-TV).

## 3. Current launcher settings navigation (`src/`) — baseline

`SettingsViewModel.BuildNavigation()` (verified in `SettingsViewModels.cs:240+`) creates exactly
these sections/groups:

- **EMBY WEB SETTINGS:** General (`app-general`), Playback (`app-playback`), Keyboard & Remote
  (`app-keyboard`).
- **USER PREFERENCES:** Display (`user-display`), Home Screen (`user-home`), Playback
  (`user-playback`), Subtitles (`user-subtitles`), Profile (`user-profile`), Notifications
  (`user-notifications`).
- **EMBY SERVER SETTINGS:** Dashboard, General, Users, Emby Premiere, Library, Live TV, Network,
  Transcoding, Database, Conversions, Scheduled Tasks, Logs.

Group titles and counts match the reference's three-group structure; the UI is a secondary
sidebar in `SettingsView.xaml` (`SelectedNav` triggers `LoadSectionAsync`).

## Implementation Blueprint for Emby External Launcher

- **Keep** the three-group secondary sidebar and existing `SettingsSections` keys to avoid
  breaking saved navigation/views. Update group labels if desired to "App Settings", "User
  Preferences", "Server Settings" — but only with corresponding tests updated.
- **Access filtering:** hide/show server group if `Connection.IsAdministrator` is false (current
  code may show and report permission errors; reference hides admin group for non-admins while
  still allowing user preferences for `userId`). Decide: for launcher connected with a non-admin
  credential, user-preference sections that need server user access should remain usable if
  `EnableUserPreferenceAccess` permits; otherwise show read-only/local only. Implement a
  `CanAccessSection(SettingsNavItem)` helper and test with admin/non-admin stub users.
- **Preselect via `start`:** add optional `SettingsViewModel.SelectedNav` navigation param when
  opening settings from a context (e.g., "Playback settings" from player) — matches
  `options.start`.
- **Per-user settings:** when `SettingsViewModel` saves a preference that exists server-side
  (Display/Home Screen/Playback/Subtitles/Profile/Notifications), call new user-settings API
  wrappers (`GetUserSettingsAsync`/`SaveUserSettingsPartialAsync` via generated
  `DisplayPreferencesServiceApi` `GetUsersettingsByUserid`/`PostUsersettingsByUseridPartial` if
  compatible) and keep local mirror for offline display; local-only settings stay in
  `settings.json`. Save errors must surface (not swallowed).
- **Menu parity:** add missing entries as optional/future: Camera Upload, Downloads, Metadata
  Manager, Plugins, API Keys, Devices, Conversions — only after roadmap approval; do not add
  non-functional menu items (see `Advanced.md`).
- **Acceptance:** every nav item selects and loads its section; access gating tested for
  admin/non-admin; starting with `start` focuses section; back/navigation preserves settings
  section; no mojibake in labels (fix existing replacement characters).
