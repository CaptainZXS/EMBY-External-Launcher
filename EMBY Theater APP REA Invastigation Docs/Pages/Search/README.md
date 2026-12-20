# Search — Overview

Route: `/search` → `search/search.js`, template `sections`, `contentPath:"none"` (controller renders
content), header search button enabled (`searchButton:"!tv"` on item/settings routes; the
search view itself is opened via `appRouter.showSearch()` from the header, the `search` input
command, and Electron hardware key `browser-search`/`find` → `inputmanager.trigger('search')`).
Evidence: `[SRC-WEB]` `search/search.js` (7,101 bytes, fully read), `app.js` route object,
`modules/common/inputmanager.js`, `modules/emby-apiclient/apiclient.js` (`getSearchResults`,
`getItemTypes`), `[SRC-API]` `ItemsServiceApi`, `UserLibraryServiceApi`, `ItemLookupServiceApi`;
`[RUNTIME]` not captured.

## Documents

- [Search Interface](Search-Interface.md) — layout, search field, result sections, card shapes
- [Search API and Behavior](Search-API-and-Behavior.md) — exact requests, debounce/abort, recently
  searched, no-results/threshold rules, response handling

## Summary of verified behavior (`search/search.js`)

- The view extends `BaseView` + `sectionscontroller`; on construction it inserts the search field
  container (`<div class="padded-left padded-right searchFields padded-bottom" style="margin-top:-.75em;">`)
  before `.sections`.
- On resume it creates `searchfields` (`modules/search/searchfields.js`) bound to the view's
  search-fields element, requested item fields and server; listens to the `search` event, aborts
  the previous search via an `AbortController`, and runs the new search.
- When the `search` input command arrives, the view focuses the search field
  (`autoFocus()`) and consumes the command.
- Searching with no term shows **Recently Searched** (server ≥ 4.10.0.5) as a virtual section
  with query `WasSearched:true`, sorted by `DateLastSearched` descending.
- With a term, it calls `getSearchResults({SearchTerm, Recursive:true, EnableTotalRecordCount:false,
  ImageTypeLimit:1, Limit:16, ParentId, Fields, GroupProgramsBySeries:true})`, then renders a
  "Top Results" section plus one section per returned item type (cards shaped per type) — see
  `Search-API-and-Behavior.md`.
- If nothing matches: term shorter than 2 characters → text `TwoSearchCharsRequired`;
  otherwise text `NoItemsMatchingFound`; shown as a vertical text section (`ViewType:"text"`,
  `SectionType:"text"`, `TextInfo.Text`).
- Leaving the view (`onPause`) aborts the in-flight search and pauses the search fields.

## Implementation Blueprint for Emby External Launcher

- **Existing:** `SearchViewModel` (`CatalogViewModels.cs:1091-1176`), `SearchView.xaml`,
  `EmbyApiClient.SearchAsync(term, limit)`; header/sidebar "Search" page; `MainViewModel`
  navigation; server-side search verified live read-only per `Progess.md` A.6/E.3.
- **Changes:**
  - Match the **sectioned result model**: `SearchResults` with `TopResults` plus a section per
    item type returned in `ItemTypes`; or at minimum expose type filters backed by
    `IncludeItemTypes` and the `ItemTypes` list (the current view has a single results list with
    type filters per `Progess.md` A.6 — decide whether to add sections or keep filters; both are
    acceptable as long as all returned types are reachable).
  - Two-character minimum message ("Type at least two characters") for a 1-char query; explicit
    "No items matching your search" message; empty-term behavior (show recent searches once
    endpoint support is added).
  - `Recently Searched` requires a server search-history query (`Users/{userId}/Items` with
    `WasSearched=true`, sort `DateLastSearched Descending`, or `UserLibraryServiceApi`
    `PostUsersByUseridSearcheditems` to report) — verify live read-only before enabling;
    otherwise keep empty-term screen minimal.
  - Cancel previous search on each keystroke (`CancellationTokenSource`), debounce input
    (e.g., 300–400 ms; exact reference debounce is in `searchfields.js`, not read), abort on
    navigation away.
  - Focus search field on `Ctrl+F`/`search` command (currently only navigates — `Progess.md` B).
- **Services/API:** `EmbyApiClient.SearchAsync` → item query with `SearchTerm`, `Recursive`,
  `Limit=16`, `ParentId` (optional), `EnableTotalRecordCount=false`, `ImageTypeLimit=1`,
  `Fields` (+ `PrimaryImageAspectRatio,ProductionYear`; + `Status,EndDate` for top results/Series),
  `GroupProgramsBySeries=true`, plus `IncludeSearchTypes`/types retrieval. See
  `Search-API-and-Behavior.md` §Blueprint.
- **Acceptance:** see `Search-API-and-Behavior.md` and `../../Migration/Acceptance-Tests.md`.
