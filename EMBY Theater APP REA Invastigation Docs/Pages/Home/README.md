# Home Page — Overview

Routes: `/home` (also `#/home.html`, `#/home/home.html`); `/home_horiz/home.html` (TV/horizontal variant).
Owner: hosted web frontend (`home/home.js`, `home/home.html`, `home/hometab.js`, `home_horiz/home.js`).
Evidence: `[SRC-WEB]`; runtime home page not captured because it requires an authenticated user session.

## Purpose

The Home page is the landing surface after sign-in. It delivers a personalized, server-driven
set of media rows (Continue Watching / Resume, Next Up, Latest Media, My Media libraries, etc.)
plus a Favorites tab, with one-click playback and details navigation.

## Structure at a glance

- `home.js` is a `tabbedview` with two tabs: **Home** (`home/hometab.js`) and **Favorites**
  (`home/favorites.js`). Tab list comes from `HomeView.prototype.getTabs` (`home.js`).
- The Home tab is a `sectionscontroller` (`modules/tabbedview/sectionscontroller.js`): a vertical
  (or horizontal TV) stack of server-provided sections, each a row/spotlight of cards.
- The Favorites tab is a separate controller loaded on demand.
- Automatic backdrop uses item types `Movie`, `Series`, `Game`, `Book`
  (`getAutoBackdropItemTypes`).
- Document map: [Layout](Layout.md) · [Components](Components.md) · [Data-and-API](Data-and-API.md) ·
  [Interactions](Interactions.md) · [States-and-Errors](States-and-Errors.md).

## Source references

| Repo | File | Symbols / lines (approx) |
| --- | --- | --- |
| emby-theater-electron | `main.js` | `getAppUrl` (loads hosted app), `loadStartInfo`/`setStartInfo` handshake |
| web 4.10.3.0 | `home/home.js` | `HomeView` constructor, `getTabs`, `getAutoBackdropItemTypes`, `tabScrollDirection`, `loadTabController`, `onWindowInputCommand` |
| web 4.10.3.0 | `home/home.html` | two `.tabContent` panes |
| web 4.10.3.0 | `home/hometab.js` | `HomeTab`, `fetchSections`, `fetchSectionItems`, `getAppInfo`, `onItemCustomAction` |
| web 4.10.3.0 | `home_horiz/home.js` | horizontal TV home, per-library tabs |
| web 4.10.3.0 | `app.js` | route registrations for `/home`, `/home.html`, `/home_horiz/home.html` |
| web 4.10.3.0 | `modules/emby-apiclient/apiclient.js` | `getHomeScreenSections`, `getHomeScreenSectionItems`, `getUserViews`, `getResumableItems`, `getLatestItems`, `getNextUpEpisodes` |

## Implementation Blueprint for Emby External Launcher

- **Current equivalent:** `DashboardViewModel` (`src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs`)
  + `Views/DashboardView.xaml`; hero + configurable sections (My Libraries, Continue Watching,
  Recently Added, Favorites, Recently Watched) with TTL cache, parallel queries and virtualized rows.
- **Migration work:** adopt the server-driven Home Sections pipeline as an optional fast path,
  add Next Up/spotlight rows, loading/error states, and Favorites tab parity. Details in
  [Data-and-API](Data-and-API.md) §Implementation Blueprint and `../../10-Current-App-Migration-Strategy.md` Phase 3.
- **Acceptance:** see [States-and-Errors](States-and-Errors.md) and `../../Migration/Acceptance-Tests.md`
  home section (one user request + one request per section, cached per TTL, toggles/order applied).
