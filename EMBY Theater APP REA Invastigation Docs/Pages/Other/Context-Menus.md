# Other — Context Menus

Evidence: `[SRC-WEB]` import map (`itemContextMenu` → `modules/itemcontextmenu.js`),
`home/hometab.js` (`onItemCustomAction`), `search/search.js` (`cardOptions` with
`multiSelect`), `navdrawercontent.js` (`contextMenu:false` options for settings list),
`sectionscontroller`/`cardbuilder` (modules exist; not fully read); `[SRC-ELEC]` no menu code
(web app renders menus); current launcher `Services/ContextMenuBehavior.cs`,
`Services/ContextMenuKind.cs`, `Services/ClipboardService.cs`, `Services/CopyPayload.cs`,
`Progess.md` A.11.

## 1. Reference context menus (web)

- **Item context menu** (`modules/itemcontextmenu.js`, invoked from cards/items containers):

  | Area | Behavior | Evidence |
  | --- | --- | --- |
  | Trigger | Overflow/more button on cards/rows, long-press/right-click, TV remote `menu`/`info` commands open menus/action sheets | module name + standard card contract `[INFERRED]` for trigger details; command exists in `inputmanager` (`menu`/`info` events only) |
  | Presentation | Action sheet/dialog list (mobile-style bottom sheet on touch, anchored menu on desktop/TV) | `actionsheet`/`dialogHelper` modules; `[INFERRED]` exact presentation per viewport |
  | Actions | Typical Emby item actions: Play, Play from beginning, Enqueue/Play next, Mark played/unplayed, Favorite/Unfavorite, Go to series/album/artist, Download, Edit metadata, Identify, Delete (admin), Copy info/path — exact list generated in `itemcontextmenu.js` and varies by item type, user policy, and server capabilities | Module not read line-by-line → `[UNVERIFIED]` individual entries; new reasons: `[INFERRED]` from API methods available (markPlayed, updateFavoriteStatus, deleteItems, refreshItems) |
  | Search reporting | Card options include `reportSearched:true`; `reportSearched` triggers reporting of selected search results (`UserLibraryServiceApi.PostUsersByUseridSearcheditems` exists) | `search.js` card options; `[SRC-API]` method signature |
  | Settings list | `getItemsHtml` list options set `contextMenu:false` for settings menu items | `settingslist.js` `listOptions` |
  | Navigation drawer | `contextMenu:false` for settings drawer; library drawer list options include `moreButton` etc. | `navdrawercontent.js` `getListOptions` |

- **Text context menu:** browser/Electron default context menu is generally not customized in
  the fetches; the web app uses `-webkit-user-select`/long-press behaviors for TV; `[UNVERIFIED]`
  whether right-click text menu is suppressed.
- **More menus:** OSD `btnOsdMore`, `btnVideoOsdSettings` open menus/action sheets for extra
  playback options.

## 2. Current launcher context menus (baseline, `ContextMenuBehavior` + `CopyPayload`)

Per `Progess.md` A.11 and source files:

- Applies context menus to UI elements by `ContextMenuKind`: **text** (copy/select all with
  clipboard guard), **profiles** (connection/profile actions), **connection info** (copy
  server/user info without secrets), **media** (item actions/copy info), **info rows** (copy
  label/value), **logs** (copy redacted diagnostics text).
- Copy payloads built by `CopyPayload` exclude secrets and tokens; `AppLogger` redacts;
  `ClipboardService` handles clipboard writes; tests cover clipboard guards and secret exclusion.
- These menus were added as desktop usability; the reference web app has item context menus/
  action sheets but not identical clipboard menus.

## 3. Gaps

- Web item-context actions may not all exist in the launcher views (e.g., "Go to Series/Album",
  "Play from beginning", "Add to Playlist", "Copy stream URL" (must not include token)).
- No global right-click text menu policy documented for launcher views; `ContextMenuBehavior`
  covers registered kinds.
- Search "report searched" not implemented.

## Implementation Blueprint for Emby External Launcher

- **Item context menu (shared across Dashboard tiles, Library rows/cards, Details):** define a
  reusable `ItemContextMenuBuilder` (or extend `ContextMenuBehavior`) producing a
  `ContextMenu`/`MenuFlyout` with items enabled by item `Type`, `MediaType`, `IsFolder`, and
  connection permissions:
  - Play / Play from beginning (video: `PlaybackManager` start ticks 0; audio: queue from track),
  - Play Next / Add to Queue (audio/video queue),
  - Favorite/Unfavorite, Mark Played/Unplayed,
  - Go to Series (episodes), Go to Season, Go to Album, Go to Artist,
  - View Details (if invoked from row),
  - Copy Title / Copy Item ID / Copy Technical Info (via `CopyPayload`; never tokens/paths
    containing secrets),
  - Add to Playlist (if playlists implemented),
  - optional admin actions (Delete/Refresh metadata) only when `IsAdministrator` and only on
    disposable test server.
- **Wiring:** attach to tile `ContextMenu` or handle right-click + `ContextMenu` key +
  long-press; preserve existing clipboard menus for text/info/logs. `Shift+F10`/Menu key opens.
- **Commands:** `ItemTile`/`MainViewModel`/`LibraryViewModel` commands call
  `ToggleFavorite`/`TogglePlayed`/`Play`/`OpenDetails`/`GoToSeries`; do not put REST calls in
  the menu builder.
- **Performance/state:** build menu lazily on open (not per tile); update tile state after action
  via API response; close menu before navigation.
- **Acceptance tests:** menu entries for Movie/Episode/Album/Audio/Series cases (unit test
  builder with stub items); favorite/watched toggle triggers API + updates tile; copy items
  contain no tokens/secrets; right-click and keyboard open; context menu disabled where
  `contextMenu:false` (settings rows).
