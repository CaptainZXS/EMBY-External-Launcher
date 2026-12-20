# Settings — Overview

Route: `/settings` → `settings/settings.js` + `settings/settings.html` (contentPath
`/settings/settings.html`), title `Settings`, `autoFocus:!1`, `clearBackdrop:!0`,
`settingsTheme:!0`, `adjustHeaderForEmbeddedScroll:!0`, `searchButton:"!tv"`.
The settings center renders a list of settings destinations (`modules/settingslist/settingslist.js`)
with a menu built by `modules/navdrawer/navdrawercontent.js` (`getSettingsDrawerHtml`). `[SRC-WEB]`
Route flags and menu sources: `app.js` settings route objects; `navdrawercontent.js`
(`getAppSettingsMenuItems`, `getAdminMenuItems`, `getSettingsDrawerHtml`); `settings.js`;
`settingslist.js`.

## Three groups of settings in the reference

1. **App settings for this device/client** — routes with `type:"settings"` and no
   `settingsType:"user"`: `/settings/appgeneral.html` (General), `/settings/appplayback.html`
   (Playback), `/settings/keyboard.html` (Keyboard & Remote, gated by
   `appHost.supports('keyboardsettings')`), plus gated routes (`cameraupload`, `download`,
   plugin settings pages registered by plugins). Stored client-side via `appSettings`
   (and related local storage helpers). Group title in the menu:
   app name (`Emby Theater`, or "Settings" when `shortSettingsHeaders` skin option) with the
   app version as `SecondaryText`.
2. **User preferences** — routes with `settingsType:"user"`, shown for the selected user
   (`userId` + `serverId` query params appended by `mapRouteToMenuItem`), filtered by the user's
   `Policy.RestrictedFeatures`, `roles` (e.g., Profile requires `EnableUserPreferenceAccess`),
   `minServerVersion`, and `featureId`: Display, Home Screen, Playback, Subtitles, Profile,
   Notifications (plus Camera Upload when supported). Stored on the server for the user
   (`usersettings/{userId}` / `UserConfiguration` endpoints). Group title: user name
   (HTML-encoded) or "Preferences" when `shortSettingsHeaders`.
3. **Emby Server settings (admin only)** — `getAdminMenuItems(apiClient, user, signal)` runs only
   when `user.Policy.IsAdministrator && showServerSettings()` and `getConfigurationPages` for
   enabled plugin pages; entries: Emby Server header (server version), Manage Server
   (`/dashboard` with maybe link?), `/dashboard/settings` (General), `/users`, `/embypremiere`,
   `/librarysetup`, `/livetvsetup`, `/network`, `/transcoding`, `/database`,
   `/conversions?mode=convert`, `/scheduledtasks`, `/logs`, plugin pages grouped by
   `MenuSection`, Devices (`/devices`), `/serverdownloads`, `/devices/cameraupload.html`,
   Advanced (plugin pages, `/plugins`, `/apikeys`, `/metadatamanager` non-TV).
   These are **Emby Server administration pages**, not client preferences; the launcher already
   maps many of them in its server settings group.

## Documents

- [Settings Navigation](Settings-Navigation.md)
- App settings: [General](General.md), [Playback](Playback.md), [Keyboard and Remote](Keyboard-and-Remote.md)
- User preferences: [Display](Display.md), [Home Screen](Home-Screen.md), [Subtitles](Subtitles.md),
  [Profile](Profile.md), [Notifications](Notifications.md)
- Device/mpv audio settings: [Audio](Audio.md)
- Server/admin settings: [Advanced](Advanced.md)

## Source references

| Topic | Source |
| --- | --- |
| Settings list view logic | `live-evidence/local-emby-web-4.10.3.0/modules/modules/settingslist/settingslist.js` |
| Settings route definitions | `.../live-evidence/local-emby-web-4.10.3.0/app.js` (route objects; text captured in `routes.txt`/`routes-extract.txt`) |
| Menu building | `.../modules/navdrawer/navdrawercontent.js` (`getAppSettingsMenuItems`, `getAdminMenuItems`, `getSettingsDrawerHtml`, `getUserSettingsRoutes`, `mapRouteToMenuItem`) |
| Settings pages/controllers | `.../modules/settings/{appgeneral,appplayback,keyboard,display,homescreen,playback,subtitles,profile,notifications}.{html,js}` (saved under `live-evidence/.../modules/settings/`) |
| Local app settings helper | `modules/common/appsettings.js` (downloaded), `modules/common/usersettings/usersettings.js` |
| User/server settings endpoints | JS `getDisplayPreferences`/`updateDisplayPreferences` (`usersettings/{userId}` on server ≥ 4.9.0.23); C# `DisplayPreferencesServiceApi` |

## Implementation Blueprint for Emby External Launcher

- **Existing:** `SettingsViewModel` (`src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs`) with
  `SettingsSections` (21 keys), `BuildNavigation()` three groups ("EMBY WEB SETTINGS",
  "USER PREFERENCES", "EMBY SERVER SETTINGS"), `Views/SettingsView.xaml`, per-section save/reset,
  `SettingsManager` persistence (`settings.json`), server admin via `ServerAdministrationService`.
  `App.xaml.cs` applies culture, theme, date/time, landing page, appearance resources, home
  layout, notification toasts, shortcuts, playback prefs at startup/runtime as noted in
  `Progess.md` A.9.
- **Alignment with reference:** rename/order groups to make clear which are client-app settings
  vs server-side user preferences vs server administration; keep local values in
  `settings.json` and per-user/server values through Emby API where supported (currently
  `SettingsViewModel` local preferences are all local except server admin calls; the reference
  stores user prefs server-side — decide consciously and document; see `Settings-Navigation.md`).
- **Known gaps from `Progess.md` B:** many persisted fields unused at runtime (`ShowItemCounts`,
  `PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`, `SubtitleLanguage`, subtitle styling,
  `DesktopNotifications`, `MinimizeToTray`); appearance changes only applied on next start;
  settings XAML is monolithic; server sections read-only due to generated snapshot.
- **Acceptance:** every section in `SettingsViewModels.SettingsSections` loads/saves/resets or
  is explicitly marked server-read-only; each control described in the child documents maps to a
  bound property; live-apply behavior tested for theme/poster/metadata/shortcuts/playback prefs.
