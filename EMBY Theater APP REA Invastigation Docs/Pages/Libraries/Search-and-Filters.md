# Libraries — Search and Filters

Evidence: `[SRC-WEB]` `search/search.js` (7,101 bytes downloaded), route `/search`
(`controller:"search/search.js"`, template `sections`, `contentPath:"none"`), `apiclient.js`
`getSearchResults`, `getItems`, `getItemTypes`; `modules/emby-elements`/`viewsettings`/
`filtermenu` names in import map; `[SRC-API]` `ItemsServiceApi` full parameter list. Search
and filter layout details not read line-by-line are marked `[INFERRED]`. Dedicated search page
document: `../Search/Search-Interface.md`, `../Search/Search-API-and-Behavior.md`.

## 1. Search

- `/search` route (search button in header, `search` command, `appRouter.showSearch()`).
- Search controller (`search/search.js`) renders a search input and result sections; server-side
  search is performed through the items endpoint (`getSearchResults` → `getItems` with
  `SearchTerm`).
- `getSearchResults(query)` (`apiclient.js`):
  - If `query.SearchTerm` missing/empty → resolves `{Items:[], TotalRecordCount:0, ItemTypes:[]}`;
  - pushes `getItems(currentUserId, query)`;
  - unless `StartIndex`/`IncludeItemTypes` is set or `IncludeSearchTypes === false`, also fetches
    `getItemTypes(currentUserId, query)` and sets `Items[0].ItemTypes = result.Items`;
  - returns the first response.
- Server supports `IncludeItemTypes` lists (Movie, Series, Episode, MusicAlbum, MusicArtist,
  Audio, Person, Playlist, Book, etc. — item types returned depend on server/library).
- Search-as-you-type behavior likely present (`search.js` small; `[INFERRED]` debounce).
- There are also `getLiveTvChannelTags`, `getItemTypes`, `getPrefixes` helpers (alphabet picker
  exists: `modules/alphapicker/alphapicker.js` in import map).

## 2. Filters and sorting on library lists

| Option category | Parameters (verified from API signatures / JS client) |
| --- | --- |
| Sorting | `SortBy` (e.g., `SortName`, `ProductionYear`, `DateCreated`, `CommunityRating`, `Runtime`, `DatePlayed`, `IndexNumber`, `Album`, `Artist`), `SortOrder` (`Ascending`/`Descending`) |
| Paging | `StartIndex`, `Limit`, `EnableTotalRecordCount` |
| Item type | `IncludeItemTypes`, `ExcludeItemTypes` |
| User-state filters | `Filters` (Emby server filters), `IsPlayed`, `IsFavorite`, `IsFolder` |
| Taxonomy | `Genres`, `GenreIds`, `Years`, `OfficialRatings`, `Tags`, `ExcludeTags`, `Studios`, `StudioIds`, `ArtistIds`, `AlbumIds`, `Person`, `PersonIds`, `PersonTypes` |
| Media properties | `IsHD`, `Is4K`/`Is3D`, `HasSubtitles`, `HasTrailer`, `HasThemeSong`, `HasThemeVideo`, `IsMissing`, `IsUnaired`, `MinCommunityRating`, `MinCriticRating`, `MinOfficialRating`, `MaxOfficialRating`, `MinPremiereDate`, `MaxPremiereDate`, `VideoTypes`, `AudioCodecs`, `VideoCodecs`, `Containers`, `ExtendedVideoTypes` |
| Field expansion | `Fields`, `EnableImages`, `ImageTypeLimit`, `EnableImageTypes`, `EnableUserData`, `EnableTotalRecordCount` |

- The client-side settings modules are `viewsettings/viewsettings.js` (view/sort/layout) and
  `filtermenu/filtermenu.js` (filters), plus `modules/viewmanager` state. The exact visual
  controls (chips vs menus vs dialogs) in these modules were not read line-by-line; the launcher
  already provides dropdowns/chips for type/played/favorite/genre/year and sort fields
  (`Progess.md` A.6).
- Filter selections combine as server query parameters; `Filters` syntax uses comma-separated
  filter keys (e.g., `IsPlayed`, `IsUnplayed`, `IsFavorite`, `IsResumable`) — exact keys are
  server-defined; the C# `ItemsServiceApi` accepts `Filters`, `IsPlayed`, `IsFavorite` directly.

## 3. States

- Empty query → no results prompt (client returns empty without network call when term empty).
- No results → "No results" state / message.
- Loading → spinner in search results; progressive results as typing (`[INFERRED]`).
- Errors → message; retry on new search.
- Filters: active filter state indicated; clearing filters reloads first page.

## Implementation Blueprint for Emby External Launcher

- **Existing:** `SearchViewModel` (`CatalogViewModels.cs:1091+`) with server-side search
  (`EmbyApiClient.SearchAsync(term, limit)` → `SearchAsync` wrapping item query with
  `SearchTerm`, `Recursive`, `IncludeItemTypes`?), `SearchView.xaml`, 6 sort fields × 2 orders,
  filters (played, favorite, genre, year, type), 60-item pagination.
- **Add:** search type filters (Movies, Shows, Episodes, Music, People) mapped to
  `IncludeItemTypes`; `ItemTypes` response usage for type chips; debounce/cancellation for
  typing (use `CancellationTokenSource` per query); recent searches optional; explicit empty
  and error states; keyboard shortcut `Ctrl+F` should focus the search box (currently only
  navigates per `Progess.md` B).
- **API:** extend `EmbyApiClient.SearchAsync` signature to accept `SearchQuery` (term,
  `IncludeItemTypes`, `StartIndex`, `Limit`, `Fields`, `SearchTypes`/`EnableTotalRecordCount`)
  and to read `ItemTypes` from the response for the chips. Verify live read-only with the
  server's documented search behavior.
- **ViewModels:** `SearchViewModel` (query, types, results `ItemTile`s, paging, loading/error),
  reuse `LibraryViewModel` for in-library filters.
- **Acceptance tests:** empty term makes no request; typing calls once per debounce; type chip
  filters add `IncludeItemTypes`; results open details/play; filters clear; error shows retry;
  no secret/URL logging.
