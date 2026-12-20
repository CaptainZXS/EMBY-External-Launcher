# Settings — General (App / Device)

Route: `/settings/appgeneral.html` → `settings/appgeneral.js` + `settings/appgeneral.html`
(16,355 bytes HTML). This is the **app-settings** page for the client/device (no `settingsType`),
stored locally via `appSettings` (see `Backend/Caching-and-Storage.md`). Evidence: `[SRC-WEB]`
`settings/appgeneral.html` labels/controls extracted; `settings/appgeneral.js` (6,140 bytes;
not audited line-by-line — storage details are `[INFERRED]` from the page's local app-settings
role and web app conventions).

## 1. Controls verified in `appgeneral.html`

| Group | Label key / rendered text | Control (class) | Options / values observed in template |
| --- | --- | --- | --- |
| Notice | `TheseSettingsApplyAppDevice` | text | Settings apply to this app/device |
| Display language | `LabelDisplayLanguage` | `selectLanguage` (`emby-select`) | Auto / languages from available cultures; help `LabelDisplayLanguageHelp` |
| Date/time locale | `LabelDateTimeLocale` | `selectDateTimeLocale` | `AutoBasedOnLanguageSetting` or locale list |
| Startup | `StartupBehavior` | `selectStartupBehavior` | startup behavior options (values in `appgeneral.js`, not transcribed) |
| Startup | `RunAtStartup` | `chkRunAtStartup` (toggle/checkbox) | on/off (supports `runatstartup` feature) |
| TV mode | `LabelTVDisplayMode` + `TVDisplayModeHelp` | `chkTVDisplayMode` | on/off; `enableTVDisplayMode` on `layoutmanager` (`welcome_settings.html` `data-settingmethod`/`data-settingowner` confirm) |
| Display | `LabelTextSize` | `selectFontSize` | `ExtraSmall`, `Smaller`, `Small`, `Default`, `Large`, `Larger`, `ExtraLarge` |
| Display | `LabelImageSize` + `ImageSizeHelp` | `selectCardSize` | card/image size options (values in JS) |
| Screensaver | `LabelScreensaver` | `selectScreensaver` (container `selectScreensaverContainer`) | screensaver options |
| Sound | `LabelSoundEffects` | `selectSoundEffects` | navigation sound effects options |
| Slideshow | `LabelSlideshowInterval` | `selectSlidehowInterval` | interval options |
| Theme songs | `EnableThemeSongs` + `EnableThemeSongsHelp` | `chkThemeSong` | on/off |
| Theme songs | `ThemeSongVolume` | slider (`sliderContainer`, `emby-slider-label-text`) | volume |
| Theme videos | `EnableThemeVideos` + `EnableThemeVideosHelp` | `chkThemeVideo` | on/off |
| Theme media | `RepeatThemeMedia` | `fldRepeatThemes` | repeat theme media (control type not explicit in extracted classes) |
| Backdrops | `EnableBackdrops` + `EnableBackdropsHelp` | `chkBackdrops` | on/off |
| Exit menu | `AppExitMenu` | options `SideMenu`, `None` (and maybe others in JS) | where exit action appears |
| Exit | `AppExitConfirmation` | select/toggle | confirm before exiting |
| TV remote | `LabelEnableRemoteControlTVMode` + `EnableRemoteControlTVModeHelp` | `fldRemoteControlTVMode` | enable remote control in TV mode |
| Server settings visibility | `ShowServerSettings` + `ShowServerSettingsHelp` | select/toggle (not in extracted class list → `[UNVERIFIED]` control) | show server settings to admins |

Also present in the template but not transcribed: links such as `LearnHowYouCanContribute` (project
contribution link) and other static help text.

## 2. Persistence and runtime effect

- Local app settings (`appSettings.set/get`); `chkTVDisplayMode` calls
  `layoutmanager.enableTVDisplayMode(...)` per `welcome_settings.html`'s `data-settingmethod`/
  `data-settingowner` attributes. Other controls are saved by `appgeneral.js` when the page is
  paused/modified (`[INFERRED]` typical pattern; JS not fully read).
- `displayLanguage` / `dateTimeLocale` affect UI language and date formatting; `textSize` and
  `cardSize` affect visual density; `theme` songs/videos/backdrops affect browsing ambience;
  `screensaver` activates after idle; `runtimeAtStartup`/startup behavior managed by apphost;
  `appExitMenu`/confirmation affect exit UX; `enableRemoteControlTVMode` enables remote control
  server/TV remote features.

## 3. Current launcher (baseline: `GeneralSettings` in `Models/Settings.cs`)

| Launcher property | Default | Runtime status per `Progess.md` / source | Reference counterpart |
| --- | --- | --- | --- |
| `Language` | `"en-US"` | Applied via `App.ApplyCulture` (culture set; UI strings not localized — `Progess.md` B/C) | `LabelDisplayLanguage` |
| `Theme` (`ThemeMode`: Dark/Light/System) | `Dark` | Applied at startup; appearance changes only applied next start (B) | Theme is on Display page in reference |
| `DefaultLandingPage` | `"Home"` | Applied on connect/navigation (per A.9) | Startup behavior (`selectStartupBehavior`) |
| `DateFormat` | `"yyyy-MM-dd"` | Applied in `PresentationFormat` | `LabelDateTimeLocale` |
| `TimeFormat` | `"HH:mm"` | Applied in `PresentationFormat` | `LabelDateTimeLocale` |
| `ShowItemCounts` | `true` | Persisted but not consumed (B) | possibly card/image size + library counts; partial |
| `ConfirmBeforeExit` | `false` | Persisted; wiring to window close not confirmed (unused list) | `AppExitConfirmation` |
| — | — | Not present | Text size/font scale, image/card size, screensaver, sound effects, slideshow interval, theme songs/videos, backdrops, exit menu position, remote-control TV mode, show-server-settings |

## Implementation Blueprint for Emby External Launcher

- **Model (`GeneralSettings`):** keep existing properties; add optional new ones only when
  implemented: `TextScale` (or map to `DisplaySettings.GridDensity`/font size),
  `StartupBehavior` (if autostart/remember-login options exist), `EnableBackdrops` (hero/backdrop
  display in app), `ShowServerSettingsForAdmins` (if admin sections gated), `ConfirmBeforeExit`
  wiring. Do not add screensaver/sound-effects/theme-song fields unless implemented — avoid dead
  preferences (the launcher already has unused fields; don't add more).
- **ViewModel:** expose bound properties on `SettingsViewModel` that write to `Settings.Current.General`
  and save via `SettingsManager.Save()`; use `PropertyChanged` to apply live where safe:
  - Language/date/time: `App.ApplyCulture` resources (re-render formats live);
  - Theme/display: apply resources immediately (fix B gap for theme/posters/metadata);
  - Landing page: used next navigation/connect (existing).
- **View:** add controls for wired properties only; include help text (`ToolTip`/description)
  mirroring the informative tone. For `ConfirmBeforeExit`, intercept `MainWindow.Closing` and
  prompt Yes/No; test.
- **API/services:** none for app settings (local `settings.json`). Language list uses existing
  `SettingsViewModel.Languages`; consider loading Emby `/Localization/Cultures` for full list
  later (generated `LocalizationServiceApi` exists).
- **Acceptance tests:** change language/theme/date format → immediately reflected and persisted
  across restart; landing page respected; confirm-exit dialog shown/suppressed per setting;
  no unsupported control is shown as functional.
