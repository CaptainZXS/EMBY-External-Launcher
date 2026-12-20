# Home — Layout

Evidence: `[SRC-WEB]` `home/home.html`, `home/home.js`, `home/hometab.js`,
`modules/tabbedview/tabbedview.js`, `modules/tabbedview/sectionscontroller.js`,
`modules/navdrawer/navdrawercontent.js`; `04-Design-System.md`.

## 1. Page frame

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ skinHeader (fixed, headroom hide-on-scroll)                                  │
│  headerLeft            headerMiddle (sectionTabs: Home | Favorites) right    │
│  [back/home/menu/...]  [ Home ][ Favorites ]        [search][user][settings] │
├──────────────────────────────────────────────────────────────────────────────┤
│ main content (emby-scroller vertical, focuscontainer)                         │
│  Home tab (sectionscontroller)                                                │
│    ┌ Spotlight / Hero section (optional, ViewType "spotlight" or first row) ┐│
│    │ backdrop / large card + title / meta + Play / Details / More           ││
│    └────────────────────────────────────────────────────────────────────────┘│
│    ┌ Section header (Name, optional Href / header buttons) ─────────────────┐│
│    │ [card] [card] [card] [card] [card] [card] ...  (horizontal row)        ││
│    └────────────────────────────────────────────────────────────────────────┘│
│    ┌ Next section header ... ───────────────────────────────────────────────┐│
│    │ [card] [card] ...                                                      ││
│    └────────────────────────────────────────────────────────────────────────┘│
│    ... more sections (vertical scrolling; TV may use horizontal home)        │
├──────────────────────────────────────────────────────────────────────────────┤
│ Favorites tab (hidden until selected): favorites list/grid of favorited items │
└──────────────────────────────────────────────────────────────────────────────┘
```

- `home.html`: `<div class="view flex flex-direction-column withTabs">` with two
  `.tabContent.tabContent-positioned.flex.flex-grow` panes (`data-index="0"` home,
  `data-index="1"` favorites, `data-swapnode="sectionstab"`).
- `tabbedview.js` owns tab headers and swapping tab content; `home.js getTabs()` returns
  `[{name: translate("Home"), id:"home"}, {name: translate("Favorites"), id:"favorites"}]`.
- `tabScrollDirection()` returns `"x"` only when `layoutmanager.tv && usersettings.tvHome()==="horizontal"`,
  otherwise `"y"`; `supportsHorizontalTabScroll()` returns true (home.js).
- Home tab (`hometab.js`) extends `BaseTab` + `SectionsController`, adds class
  `homeSectionsContainer`. Sections are rendered by `sectionscontroller.js` using
  `emby-itemscontainer`/`cardbuilder`; section objects come from `fetchSections`.
- The header/body shows the Emby logo area in the drawer/header; the drawer is available via the
  menu button (library drawer logic in `navdrawercontent.js`, see `03-Application-Navigation.md` §4).
- The desktop Electron shell renders its own transparent title-bar controls (`remove`,
  `crop_square`, `close`) in the top-right of the header (observed in welcome screenshot; driven by
  the web app's `.controlBoxButton` buttons).

## 2. Sections layout rules (from `hometab.js`)

- Section order and composition come from the server; the client inserts:
  - `appinfo` ("Discover Emby Premiere", subtitle "Enjoy Emby DVR, get free access to Emby apps,
    and more.") after the first section, unless recently shown and the feature check succeeds;
  - `latestdownloads` ("Downloads") after the first section when `user.Policy.EnableContentDownloading`
    and `appHost.supports("sync")`.
- Display mode passed to server: `"tv"` when `layoutmanager.tv`, else `"mobile,desktop"`.
- For each section the client normalizes:
  - `ViewType` defaults to `"cards"`; `"spotlight"` gets larger limits and extra fields.
  - Scroll direction: section is horizontal unless `ScrollDirection === "Vertical"` (vertical layout).
  - Header buttons: `onnow` sections get an `Href` route to Live TV on-now; `latestdownloads` gets
    the Downloads route.
  - For `userviews` horizontal sections without explicit scroll direction, `FinePointerWrap = true`
    (mouse users can wrap rows).
- TV mode `enablePushDownFocusPreview()` is true when TV, user setting
  `enableHomescreenFocusPreviews`, and the scroll direction is `"y"` — preview info appears below
  focused cards.
- Home-horizontal variant (`home_horiz/home.js`) creates one tab per user view, with controller
  mapping by `CollectionType`: `movies → videos/moviesuggestions.js`,
  `music|audiobooks → music/suggestions.js`, `tvshows → tv/suggestions.js`,
  `livetv → livetv/suggestions.js`, default `modules/tabbedview/folderstab.js`. It also has a
  `.selectedItemInfoInner` strip showing details for the focused item.

## 3. Responsive / density rules

- Card sizes and counts adapt to layout (`layoutmanager.tv`, "spotlight" vs cards): limit is 8
  for spotlight in vertical layout, 16 for non-userview sections when vertical/horizontal
  spotlight not set, 12 for all non-userview sections when home scrolls horizontally
  (`fetchSectionItems`, `hometab.js`).
- Rows use horizontal scrolling (`emby-scroller`/`itemsContainer`) and wrap only where
  `FinePointerWrap`/container options apply; the current launcher equivalent is a horizontally
  scrolling virtualized list row with poster cards (164 px default width).
- No data grid or fixed columns; spacing comes from em-based CSS tokens (see `04-Design-System.md`).

## Implementation Blueprint for Emby External Launcher

- **Layout target:** `DashboardView.xaml` keeps its `ScrollViewer` + hero + section rows. For each
  `HomeSection` render a header row (title + optional "See all" button for `Href`) and one of:
  1. `Spotlight` template for spotlight/resume hero items (backdrop + title/meta/overview + Play,
     Details, favorite/watched actions);
  2. `Cards` horizontal `ListBox` with `VirtualizingStackPanel`, recycling, `ScrollViewer.HorizontalScrollBarVisibility=Auto`,
     item width bound to `DisplaySettings.PosterWidth`.
- **Density:** respect `DisplaySettings.GridDensity` (1 comfortable / 2 dense) and
  `ShowMetadata`; hide text block and keep poster ratio when metadata hidden.
- **Tabs:** if Home/Favorites tabs are wanted, add a lightweight tab strip above the scroll region
  bound to `DashboardViewModel.SelectedTab` (`Home`, `Favorites`); simplest is to keep Favorites
  as a section but a tab is closer to reference. Do not add TV horizontal layout.
- **Focus:** horizontal row uses WPF directional navigation; show clear focus visual (see
  `04-Design-System.md`); pressing Enter/Play launches the item; `Play` key handled by
  `ShortcutService` when implemented.
- **Acceptance:** layout renders with 0/1/N sections; hero is keyboard focusable; long titles
  trim with ellipsis; animation toggle disables transitions; horizontal row scrolls with wheel
  and keyboard; resize to 1280×720 and 1920×1080 without clipping.
