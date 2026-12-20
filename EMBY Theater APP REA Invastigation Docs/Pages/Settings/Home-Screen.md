# Settings — Home Screen (User Preference)

Route: `/settings/homescreen.html` → `settings/homescreen.js` (16,776 bytes) +
`settings/homescreen.html` (11,709 bytes); route flags `settingsType:"user"`, title
`HeaderHomeScreen`, category General, order 1, icon `&#xe88a;`.
Evidence: `[SRC-WEB]` `settings/homescreen.html` labels/controls extracted, `settings/homescreen.js`
(methods `getUserConfigurationUserId`, `loadData`, `loadSettingsInternal`, `onPause`, `onResume`;
dependency list includes `sectioneditor.js`, `genericitemcontroller.js`, `listview.js`,
`layoutmanager.js`, `itemmanager.js`; `getLandingScreenOptionsHtml(type)` read), and
`home/hometab.js` (`fetchSections` reads sections from `getHomeScreenSections`); current launcher
`HomeScreenSettings`.

## 1. Purpose

Edits the **user's home screen configuration on the server** (the same configuration that
`getHomeScreenSections` returns to Home): TV home orientation/toggle, home-screen focus previews,
the list of home sections (order, include/exclude, library order) and — for multi-user servers —
copying the configuration to other users.

## 2. Controls verified in `homescreen.html`

| Control / label | Classes | Notes |
| --- | --- | --- |
| `LabelTVHomeScreen` | `selectTVHomeScreen` | options `Horizontal`, `Vertical` (TV home tab orientation; `usersettings.tvHome()` used by `home.js` `tabScrollDirection`) |
| `EnableHomeScreenFocusPreview` + `EnableHomeScreenFocusPreviewHelp` | `chkHomeFocusPreviews`, `autoSetting` | on/off; `usersettings.enableHomescreenFocusPreviews()` checked by `hometab.js` `enablePushDownFocusPreview` |
| `HomeSections` + `Add` | `btnAddHomeSection` | manage section list; buttons/selects `selectHomeSection0`...`selectHomeSection6` for ordering/selection of home sections (section editor) |
| `HeaderCopyDataToUsers` | `btnCopyDataToUsers` | copy this user's home configuration to other users (admin/multi-user; uses `HeaderCopyDataToUsers` text and `fldCopyDataToUsers`) |
| `HeaderMyMedia`, `HeaderMyMediaSmall` | section names | My Media library section |
| `HeaderActiveRecordings` | section name | active recordings (Live TV/server) |
| `HeaderContinueWatching` | section name | resume video |
| `HeaderContinueListening` | section name | resume audio |
| `HeaderLatestMedia` | section name | latest media per library |
| `HeaderNextUp` | section name | next up episodes |
| `LiveTV`, `Collections`, `Playlists`, `RecentlyReleasedMovies` | section names | additional available sections |
| `None` | section option | no section |
| `HeaderLibraryOrder` | section label | order libraries within My Media |

`settings/homescreen.js` also contains `getLandingScreenOptionsHtml(type)` — landing-screen
options per library type for generic views:
- **movies:** Movies (default), Suggestions, Favorites, Genres, Collections, Tags, Folders
- **musicvideos:** Videos (default), Artists, Genres, Tags, Folders
- **tvshows:** Shows (default), Suggestions, Favorites, Collections, Genres, Tags, Networks
  (`studios`), Folders
- **music:** Suggestions (default), Albums, Album Artists, Artists, Composers, Playlists, Genres,
  Tags, Songs, Folders
- **audiobooks:** Suggestions (default), Audio Books (`albums`), Authors, Playlists, Genres, Tags,
  Folders
- **livetv:** Suggestions (default), Guide, Channels, ... (remainder of function not shown)
These landing-view options drive the first screen when opening a library of that collection
type (`genericitemcontroller.js`/`sectioneditor.js`).

## 3. Data / API / persistence

- Reads and writes **server-side user home configuration** using user settings APIs
  (`getHomeScreenSections`/`updateHomeScreenSections`-like helpers in `userSettings`/apiClient;
  exact JS method names for saving not extracted → `[INFERRED]` from `loadSettingsInternal`/
  `onPause` pattern and `homescreen.js` dependencies). The resulting configuration is returned
  by `GET Users/{userId}/HomeSections` and consumed by `hometab.js`; legacy servers derive
  sections from the same user settings via `getHomeScreenSections` fallback in `apiclient.js`.
- `getUserConfigurationUserId()` selects the target user (own user by default; other users via
  `userId` param when admin/access).
- `btnCopyDataToUsers` copies configuration (admin utility; C# `UserLibraryServiceApi` has
  `PostUsersByUseridCopydata` (`CopyData` model) and `UserServiceApi.PostUsersByUseridCopydata`).
- Some display choices for TV home/focus previews are local app settings
  (`usersettings.tvHome()`, `enableHomescreenFocusPreviews()`), while section list/order is
  server-synced.
- Also related: `HomeSections/Move` and `HomeSections/Delete` endpoint strings exist in
  `apiclient.js` (customizing home sections via server API); `UserLibraryServiceApi` in the C#
  snapshot has `UserLibraryMoveHomeSections`, `DeleteHomeSections` type models.

## 4. Current launcher (baseline: `HomeScreenSettings`)

| Launcher property | Default | Current behavior (`Progess.md` A.5/B) | Reference counterpart |
| --- | --- | --- | --- |
| `ShowLibraries` | true | Local section toggle | My Media section enable/disable |
| `ShowContinueWatching` | true | Local toggle | `HeaderContinueWatching` / `HeaderContinueListening` |
| `ShowRecentlyAdded` | true | Local toggle | `HeaderLatestMedia` |
| `ShowFavorites` | true | Local toggle | (Favorites tab/section; reference has Favorites as Home tab) |
| `ShowRecommended` | false | Local toggle; label is "Recently Watched" / recommended not real engine (B) | no exact reference equivalent (Suggestions/Next Up exist) |
| `ItemLimit` | 12 | Cap per section | section limits are client/layout-driven (`hometab.js` 8/12/16) |
| `DefaultSort` | `"DateCreated"` | Used for local "recent" logic | server decides per section |
| `SectionOrder` | Libraries, ContinueWatching, RecentlyAdded, Favorites, Recommended | Move up/down in settings; applied | server section list + `HomeSections/Move` |
| `HiddenLibraryIds` | empty | Toggle library visibility in settings | library list order/visibility (HeaderLibraryOrder) |

## Implementation Blueprint for Emby External Launcher

- **Local-first vs server-synced:** keep working local `HomeScreenSettings` as the launcher's
  immediate configuration. Optionally add "Sync home layout with Emby server" once the user
  settings/home sections endpoints are verified live; map local keys to server section types:
  `Libraries → userviews`, `ContinueWatching → resume` (and `ContinueListening` if audio resume
  exists), `RecentlyAdded → latestmedia`, `NextUp → nextup` (new), `Favorites` (tab in reference),
  `LiveTV/Collections/Playlists` optional later.
- **Model additions (only if implemented):** `ShowNextUp` (bool, default true if NextUp row
  added), `ShowContinueListening` (bool), `IncludeCollections`/`IncludePlaylists` optional;
  `SectionOrder` extended keys kept backward compatible (existing saved lists must not break).
  Add `TvHome`/`FocusPreview` equivalents only if TV mode is added — otherwise skip.
- **Copy to users:** admin-only optional feature via existing generated
  `UserServiceApi.PostUsersByUseridCopydata` — not needed for initial parity; add only with
  mutation tests on disposable server.
- **ViewModel/commands:** keep `MoveSectionUp/Down`, `LibraryVisibility.IsVisible`; add
  `ShowNextUp` toggle; validate `SectionOrder` (unknown keys ignored safely, missing keys appended
  in default order) before rendering Home.
- **Server section alignment:** when server `HomeSections` fast path is enabled in
  `DashboardViewModel`, local toggles filter/reorder the server sections (local `Show*` flags
  hide matching `SectionType`; `SectionOrder` reorders), and `HiddenLibraryIds` hides user views
  even if server returns them.
- **Acceptance tests:** toggle each section → Home reflects immediately (no restart); reorder →
  Home reflects next load; hide library → item disappears from My Libraries; unknown section
  order values don't crash; defaults preserved when settings missing; server-synced save/load
  (if added) round-trips on disposable account only.
