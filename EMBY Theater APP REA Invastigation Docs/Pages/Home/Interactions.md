# Home — Interactions

Evidence: `[SRC-WEB]` `home/home.js`, `home/hometab.js`, `home_horiz/home.js`,
`modules/common/inputmanager.js`, `modules/common/playback/playbackmanager.js`;
`[RUNTIME]` only startup screens. Home interactions below are derived from code and general
card/controller contracts; anything not directly verified is marked `[INFERRED]`.

## Navigation & selection

| User action | Behavior | Evidence |
| --- | --- | --- |
| Open Home | Tab 0 (`home`) selected; `HomeTab` fetches current user, home sections and each section's items | `home.js` `getTabs` (`id:"home"` first), `hometab.js` `fetchSections` |
| Switch tab to Favorites | `loadTabController("favorites")` imports `home/favorites.js` and renders in second tab pane | `home.js` `loadTabController`; `home.html` second `.tabContent` |
| Press `home` command | Home view selects tab index 0 (`maintabsmanager.selectedTabIndex(0)`) | `home.js` `onWindowInputCommand` |
| Arrow keys | `inputmanager` dispatches `up/down/left/right` to `focusmanager.move*` for card focus | `modules/common/inputmanager.js` |
| Enter / Gamepad A / click | `select` command clicks focused element (card opens details or plays based on card action) | `inputmanager.js` `handleCommand("select")`; `input/keyboard.js` `onGamePadAOrEnterKeyDown` |
| On a card | Primary click plays or opens details (cardbuilder/itemscontainer contract); overflow/secondary action opens context menu. Exact per-card click mapping is in `cardbuilder.js` logic, not individually line-verified → `[INFERRED]` | `modules/cardbuilder/cardbuilder.js`, `modules/itemcontextmenu.js` |
| Horizontal row scroll | `emby-scroller`/`itemsContainer` handles wheel, drag, arrow navigation; `FinePointerWrap` lets mouse users wrap on `userviews` rows | `hometab.js` `fetchSections` (`FinePointerWrap`), `emby-scroller.js` |
| Scroll page | Vertical `emby-scroller` (`data-horizontal="false"`, focus scroll); header headroom hides/shows | `home/hometab.js`, `index.html` header classes, `04-Design-System.md` |
| `back` command | App router back; from Home typically exits context/menu or asks exit at root | `inputmanager.js` `back → approuter.back()`; Electron `apphost.getKeyOptions().keyMaps.back=[8,27]` |
| Header buttons | Menu opens library drawer; search opens `/search`; user opens user menu; settings opens `/settings` | `03-Application-Navigation.md` §4; `01-Application-Architecture.md` §3.7 |
| `appinfo` promo item | Custom action `onItemCustomAction` intercepts items whose `Id` starts with `"PremiereInfo"` and calls `registrationservices.showPremiereInfo()`; otherwise normal item action | `hometab.js` `onItemCustomAction` |
| `onnow` section header | Sets `section.Href = approuter.getRouteUrl("livetv", { serverId, section:"onnow" })`; `ShowLiveTVButtons` for non-horizontal | `hometab.js` `fetchSections` |
| `latestdownloads` header | Sets `section.Href = approuter.getRouteUrl("downloads")` | `hometab.js` `fetchSections` |
| TV focus preview | Push-down focus preview when TV layout + user setting + vertical scroll; hero/row preview of focused item | `hometab.js` `enablePushDownFocusPreview`, `enableFocusPreview` |
| `home_horiz` tab select | Each library tab loads a suggestion controller; `.selectedItemInfoInner` shows info for focused item | `home_horiz/home.js` |

## Playback-related

- Selecting Play on a card hands the item to `playbackManager.play({items:[item], ...})`; the
  manager negotiates playback info and hands off to a `mediaplayer` plugin (libmpv on Electron).
  `VideoOSD` appears for video fullscreen; audio continues in the same app shell. See
  `../Playback/README.md`.
- Resume position for "Continue Watching" cards comes from `UserData.PlaybackPositionTicks`;
  playback starts at the saved position when the web playback manager passes
  `startPositionTicks` (resume behavior configured in `settings/playback.html`).
- User data changes (favorite/watched) update the card state; `markPlayed`/`updateFavoriteStatus`
  API calls are global handlers, not section-specific. `[SRC-WEB]` `apiclient.js`.

## Keyboard/remote commands applicable to Home

From `inputmanager.js` `handleCommand`: `home` (tab 0), `search`, `favorites`, `settings`,
`select`, `back`, `forward`, `up/down/left/right`, `next/previous` (playback track), transport
commands when media is playing. Hardware mapping in Electron `main.js onAppCommand` and CEC
`command-map.js` (see `../Other/Keyboard-Shortcuts.md`).

## Mouse-specific behaviors

- `@media (pointer:fine)` hover backgrounds on buttons/list items; hover play button on cards is
  hidden in TV mode (`home_horiz`/`cardbuilder`), available on desktop web.
- Right-click context menu / overflow button opens item actions (`itemContextMenu`).
- `contextmenu` on text/inputs may be disabled by web app CSS settings; not verified.

## Implementation Blueprint for Emby External Launcher

- **Commands on `DashboardViewModel` to keep/verify:** `OpenLibrary`, `OpenItem`, `Play`,
  `ToggleFavorite`, `TogglePlayed`, `SelectUser`, `Refresh` (already exist per `Progess.md` A.5).
- **Add:** `OpenSection(section)` (navigates to libraries/search/favorites/livetv per section
  type), `PlayFromBeginning(item)` (context menu), `OpenDetails(item)`, `CopyInfo(item)`.
- **Input wiring:** `MainWindow`/`DashboardView` key bindings: arrows move focus through tiles;
  Enter plays or opens per tile command; `Ctrl+F` should focus the search box/page (fix
  `Progess.md` B "Focus search"); context menu key/right-click opens `ContextMenuBehavior` menu.
  Do not implement web-only commands (guide, channel up/down) unless Live TV is added.
- **Playback hand-off:** `MainViewModel.PlayVideoAsync(item)` / `PlayItemAsync(item)` →
  `PlaybackManager.StartWithOptionsAsync`; ensure card Play button and double-click route through
  these and never compose URLs in the view.
- **State feedback:** favorite/watched toggles call `EmbyApiClient.SetFavoriteAsync` /
  `SetPlayedAsync` and then `ItemTile.ApplyUserData(...)`; failures surface via toast/error text
  without silently pretending success.
- **Performance:** do not reload images or sections on mere focus changes; only on refresh/return
  after TTL expiry or user-data mutation that changes membership (e.g. unfavorite removes from
  Favorites on next load).
- **Acceptance tests:** unit/smoke tests for each command; a UI smoke test simulates
  tile click with a stub `BaseItemDto` and verifies `MainViewModel`/playback call; test that
  toggling favorite updates tile state and calls API exactly once; test that Home does not
  reload twice on connect (already covered by earlier fix, keep regression test).
