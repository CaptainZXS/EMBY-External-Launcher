# Home — Components

The Home page is composed of modules from the hosted web client (`[SRC-WEB]`).

| Component | Purpose | Visual / data | Interactions | Source (web 4.10.3.0) |
| --- | --- | --- | --- | --- |
| `HomeView` (tabbed view) | Hosts Home and Favorites tabs, auto-backdrop types, horizontal tab scroll rules | Tab strip (`Home`, `Favorites`) + tab content panes | Tab click, `home` command selects tab 0; `loadTabController` imports tab module on demand | `home/home.js`, `home/home.html` |
| `HomeTab` | Home sections container; orchestrates fetching and rendering sections | Vertical stack of sections / horizontal rows on TV | Scroll/focus navigation; "More" / header buttons; custom item actions | `home/hometab.js` (extends `basetab` + `sectionscontroller`) |
| `sectionscontroller` mixin | Shared section fetch/render/focus logic for home and similar pages | Section header, items container, cards | Loads sections and section items; handles paging/focus preview hooks | `modules/tabbedview/sectionscontroller.js` (32.6 KB) |
| `emby-itemscontainer` | Items container/card list host | Row/grid of items with scroll support | Scroll, focus, click/Enter selection, item menu (per options) | `modules/emby-elements/emby-itemscontainer/emby-itemscontainer.js` |
| `cardbuilder` | Builds media card markup (poster/backdrop/landscape etc.) | Image, title, secondary text, played/progress overlay, favorite/watched indicators | Hover/focus preview, click → play/details, overflow menu | `modules/cardbuilder/cardbuilder.js` |
| `emby-scroller` / `scroller` | Smooth scroll container with scroll buttons and focus scrolling | Scrollbars, scroll buttons on horizontal rows | Mouse wheel, touch, drag scroll, keyboard focus scroll | `modules/emby-elements/emby-scroller/emby-scroller.js`, `modules/scroller/smoothscroller.js` |
| `emby-button` / `paper-icon-button-light` | Standard buttons/icon buttons in header and hero | Raised/transparent buttons, Material icon glyphs | Click/Enter; focus-visible inversion | web components (`emby-button`, `paper-icon-button-light`) |
| Hero/spotlight rendering | Featured section row with large artwork/meta | Backdrop image, title, metadata, Play/Details actions | Focus/select; Play starts playback | `hometab.js` (`ViewType:"spotlight"`, `renderAsTopSpotlight`) + `sectionscontroller` (rendering not line-verified) |
| `appinfo` promo section | "Discover Emby Premiere" promotional row with fixed images | Three promo images from `raw.githubusercontent.com/MediaBrowser/Emby.Resources/.../apps/theater{1,2,3}.png`, aspect 16:9 | Click opens premiere info (`showPremiereInfo`) | `hometab.js` `getAppInfo` |
| `latestdownloads` section | Shows local downloads when sync feature enabled | Card row titled "Downloads" | Opens `/downloads` route | `hometab.js`; route `/settings/download` |
| `Header` (`appheader`) | Dynamic header with title/logo and route buttons | Left/center/right sections; menu, search, user, settings buttons as enabled by route | Click, back, home, profile menu, search | `modules/appheader/appheader.js`, `index.html` structure |
| Drawer (`navdrawer`) | Hidden side panel with Home/Search/My Media/libraries | Slide-out nav; user avatar/name, server name, library entries | Open via menu, select destination, change user/server, sign out | `modules/navdrawer/navdrawercontent.js` |
| Context menu (`itemContextMenu`) | Per-item action sheet/menu | List of actions (Play, Favorite, Watched, Go to Series, etc.) | Right-click/long-press/overflow button | `modules/itemcontextmenu.js` (available in import map; not fetched line-by-line) |
| Favorites tab controller | Shows favorited items | Items grid/list | Same item interactions | `home/favorites.js` (`Emby.importModule("./home/favorites.js")` from `home.js`) |

## Card content (verified from API/fields the client requests)

- Each card carries `Id`, `Name`, `Type`, `MediaType`, image tags, `UserData` (`Played`,
  `PlayedPercentage`, `UnplayedItemCount`, `IsFavorite`, `PlaybackPositionTicks`), production year,
  community/critic ratings for spotlight, `CollectionType`, `Status`/`EndDate` for series.
- Progress bars (`itemProgressBarForeground` primary colour) show resume progress; played
  indicators use primary colour; favorite state shown by user-data buttons (`emby-ratingbutton`,
  `emby-playstatebutton`) — web components in import map.
- Section item requests add `ImageTypeLimit=1`, `EnableImageTypes` = requested types + `Logo`,
  and requested `Fields` (`hometab.js` `fetchSectionItems`).

## Implementation Blueprint for Emby External Launcher

- **Existing components to reuse:**
  - `ItemTile` (`CatalogViewModels.cs:11-138`) — wraps `BaseItemDto`, `Title`, `Subtitle`,
    `PosterUrl`/`ImageUrl`, `StatusText`, `ShowMetadata`, `LoadImageAsync`, `ApplyUserData`.
  - `HomeSection` (`CatalogViewModels.cs:166-205`) — key, title, is-library, observable items,
    `NotifyContents`.
  - `DashboardView.xaml` — hero (`HeroTitle`, `HeroImageUrl`, `HeroOverView`, Play/Details
    commands per `Progess.md` G.5), section rows with virtualizing `ListBox`, poster placeholders.
  - `ContextMenuBehavior` (`Services/ContextMenuBehavior.cs`) and `CopyPayload` for media menus.
- **Changes / additions:**
  - Add `Spotlight` flag + `Href`/route action on `HomeSection`; add a `NextUp`/server section
    type mapping in `DashboardViewModel.AddSectionAsync`.
  - Extend `ItemTile`/card template for progress bar and played/favorite badges (or a new
    `DashboardCard` UserControl) to mirror the web card.
  - Add a header action row ("See All") when `HomeSection.Href`/more target exists.
  - Add context menu items: Play, Play from beginning, Go to Details, Toggle Favorite, Toggle
    Watched, Copy Title/ID.
  - Add Favorites tab or keep section; if adding tab, reuse the same tile template.
- **ViewModels:** `DashboardViewModel` (sections, hero, loading/error, commands),
  `ItemTile`, `HomeSection`.
- **Services/API:** `ConnectionManager`, `EmbyApiClient` (`GetHomeSectionsAsync`,
  `GetHomeSectionItemsAsync` – new; existing `GetUserViewsAsync`, `GetResumeItemsAsync`,
  `GetLatestItemsAsync`, `GetFavoritesAsync`, `GetUpcomingEpisodesAsync`/`GetNextUp` – new),
  `ImageCache`, `SettingsManager`.
- **Acceptance tests:** component presence via view smoke test (`DashboardView` renders with
  empty section list); tile command tests (`OpenLibrary`, `OpenItem`, `Play`, `ToggleFavorite`,
  `TogglePlayed`); poster image loads through `ImageCache`; hero binds spotlight data; section
  visibility/order changes re-render without app restart; Home performs no whole-library query.
