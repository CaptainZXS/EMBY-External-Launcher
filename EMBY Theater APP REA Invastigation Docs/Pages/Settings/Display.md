# Settings — Display (User Preference)

Route: `/settings/display.html` → `settings/display.js` (4,270 bytes) + `settings/display.html`
(9,295 bytes). Route flags: `settingsType:"user"`, `title:"Display"`, `category:"General"`,
`order:0`, `icon:"&#xe333;"`. User-level preferences on this page are intended to be **server-side per-user** (route
`settingsType:"user"`; JS uses `skinManager`, `userSettings`, `userSettings`/`apiClient` update
helpers); theme/skin selection may also touch local app storage — the exact split is `[INFERRED]`
(JS/API code was only partially read).
Evidence: `[SRC-WEB]` `settings/display.html` labels/controls extracted, `settings/display.js`
partial read (`fillThemes`, `showHideThemeSettingsButton`, `showThemeSettings`, event wiring),
`modules/skinmanager.js` (module exists; not fetched line-by-line).

## 1. Controls verified in `display.html`

| Group | Label / control class | Options / notes |
| --- | --- | --- |
| Theme | `LabelTheme`, `selectTheme` | Themes populated from `skinManager.getThemes()`: `theme.isDefault` (main theme default) / `theme.isSettingsDefault` (settings default) become value `""`; otherwise `theme.id`/value. Includes a "Same as Main Theme" option for settings theme when `isSettings`, with value `"maintheme"`. `btnThemeSettings` shows settings button only if current theme controller `hasSettings()`. |
| Settings theme | `LabelSettingsTheme`, `fldSettingsTheme`, `selectSettingsTheme` | separate theme for settings pages (auto when `layoutmanager`/skin supports); `LabelThemeAccentColor`, `selectAccentColor` with `Blue`, `Green`, `Pink`, `Purple`, `Red`; `ThemeAccentColorDescription` |
| Now playing background | `LabelNowPlayingAudioBackgroundStyle`, `selectNowPlayingAudioBackground` | `Backdrop`, `PrimaryImageBlur` |
| Show display | `PreferredShowDisplay`, `selectSeriesDisplay` | `ShowAllEpisodesAllSeasons`, `ShowAllEpisodesSingleSeason`, `ShowSeasonFolders` |
| Folder behavior | `AutoOpenSingleItemsFolders` + `AutoOpenSingleItemsFoldersHelp` | on/off (control class not captured in filter → likely checkbox; `[UNVERIFIED]` exact class) |
| Episode spoilers | `HideEpisodeSpoilerInfo` + help | on/off |
| Folder visuals | `ShowFolderOutlines` | on/off |
| Hide played media | `HidePlayedMediaFrom`, `chkHidePlayedFromLatest` (`HeaderLatestMedia`), `chkHidePlayedMoreLikeThis` (`HeaderMoreLikeThis`), `chkHidePlayedSuggestions` (`Suggestions`) | checkboxes to hide played items from Latest Media, More Like This, Suggestions |
| Detail screen options | `DetailScreenOptions`: `EnableLogoImagesAsTitle` + help (`chkLogoImages`), `ShowPosterOnDetails` + help, `LabelGenreDisplayLimit` + help, `LabelGenreDisplayLimitForLists` + help, `ShowMediaInfoOnDetailScreens` | checkboxes/toggles/selects for detail layout (classes not all captured) |

## 2. Persistence and runtime behavior

- User-level preferences are stored server-side for the user via user settings endpoints
  (web `getDisplayPreferences` → `usersettings/{userId}` on server ≥ 4.9.0.23, otherwise
  `DisplayPreferences/usersettings?userId=..&client=emby`; update via
  `updateDisplayPreferences`/`updatePartialDisplayPreferences` → `usersettings/{userId}` or
  `/Partial` — verified in `apiclient.js`). The Display page reads/writes those settings through
  `userSettings`/`apiClient` helpers. Some UI-only skin/theme selection may be stored in local
  app storage as well (`skinManager`/`appSettings`; `[INFERRED]` for exact split).
- Effects: theme changes app background/accent immediately; show display changes how series
  episodes are grouped in details; hide-played affects rows; logo-as-title swaps text title for
  logo images; poster/backdrops/media info/genre limits affect detail layout.

## 3. Current launcher (baseline: `DisplaySettings` + `GeneralSettings.Theme`)

| Launcher setting | Default | Runtime status (`Progess.md`) | Reference counterpart |
| --- | --- | --- | --- |
| `Display.PosterWidth` | `164` | Used for poster sizing; appearance changes only applied at next start for some (B) | `ImageSize`/`CardSize` (appgeneral) partially |
| `Display.GridDensity` | `1` (1 comfortable, 2 dense) | Used in grids | Card size/text size partial |
| `Display.ShowMetadata` | `true` | Applied (metadata visibility under artwork) | `ShowMediaInfoOnDetailScreens`? not same; details setting |
| `Display.AnimationsEnabled` | `true` | Controls optional page transitions | No direct reference toggle (web CSS animations) |
| `Display.ListViewByDefault` | `false` | Persisted; not written back by grid/list toggle (B) | Web view settings (viewsettings) partial |
| `General.Theme` | `Dark` | Applied at startup; live switching gap (B) | `LabelTheme` / `selectTheme` |
| — | — | Not present | Settings theme, accent color, now-playing background, show series display, auto-open single folders, hide episode spoilers, show folder outlines, hide played from Latest/More Like This/Suggestions, logo images as title, show poster on details, genre display limits, show media info on detail screens |

## Implementation Blueprint for Emby External Launcher

- **Model:** extend `DisplaySettings` with implemented equivalents: `ShowPosterOnDetails`
  (default true), `UseLogoImagesAsTitle` (needs logo image support in details; default false),
  `ShowMediaInfoOnDetails` (default true; controls existing media info section),
  `HidePlayedFromLatest`/`HidePlayedFromMoreLikeThis`/`HidePlayedFromSuggestions` (bool),
  `PreferredShowDisplay` enum (`AllEpisodesAllSeasons`, `AllEpisodesSingleSeason`,
  `SeasonFolders`), `SeriesDisplay` not to confuse with server `DisplayOrder`.
  Theme live: add `ThemeMode` application method in `App` to swap resource dictionaries and raise
  an event so views refresh (fix B).
- **Server-synced user preferences (optional Phase 8):** add `GetUserSettingsAsync` /
  `SaveUserSettingsPartialAsync` wrappers in `EmbyApiClient` using
  `DisplayPreferencesServiceApi.GetUsersettingsByUserid` / `PostUsersettingsByUseridPartial`
  (server ≥ 4.9.0.23; test live read-only first) so user prefs follow the account across
  clients like the reference. Keep `settings.json` as local mirror/fallback. Prefer local-only
  for purely device/appearance settings (theme, width, density) unless product decides otherwise.
- **Details ViewModel:** honor `ShowPosterOnDetails`, `UseLogoImagesAsTitle` (needs Logo image
  resolution from `ImageTags["Logo"]`), `ShowMediaInfoOnDetails`, genre limit; apply immediately
  through binding.
- **Series display:** `DetailsViewModel`/`LibraryViewModel` use `PreferredShowDisplay` to choose
  seasons/episodes grouping; `HidePlayedFrom*` filters rows by `UserData.Played`.
- **View:** add controls in `SettingsView.xaml` Display section for the new properties; group
  under "Theme & appearance", "Series & episodes", "Details".
- **Acceptance tests:** switching theme updates app without restart; poster width/grid density
  re-layout live; toggling metadata/poster/media info changes details and tiles; hide-played
  filters Latest/similar/suggestions (verify after adding those rows); series display option
  changes episode grouping; all persisted; server sync (if implemented) round-trips on a
  disposable account.
