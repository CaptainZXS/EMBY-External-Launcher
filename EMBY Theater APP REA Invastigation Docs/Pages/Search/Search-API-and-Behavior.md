# Search — API and Behavior

Evidence: `[SRC-WEB]` `search/search.js` (fully read); `modules/emby-apiclient/apiclient.js`
`getSearchResults`, `getItems`, `getItemTypes` (method snippet); `[SRC-API]`
`ItemsServiceApi` signature (all query parameters), `UserLibraryServiceApi.PostUsersByUseridSearcheditems`
and related `/SearchedItems`/`/RecentlySearched/Delete` strings in `apiclient.js`.

## 1. Search request (web client)

`SearchView.prototype.fetchSections(options)` (`search/search.js`):

**Case A — no search term** (`!options.searchValue`):

- If `apiClient.isMinServerVersion("4.10.0.5")`: returns one virtual section:
  `{ Id:"recentlysearched", Name:"RecentlySearched", Monitor:[],
     ListOptions: { sideFooter:true, centerText:false, preferThumb:"auto", playedIndicator:false, ...TopResultsListOptions, lines:3 },
     QueryOptions: { Recursive:true, ParentId: instance.params.parentId, ImageTypeLimit:1,
                     Fields:getSearchFields(instance), WasSearched:true,
                     SortBy:"DateLastSearched", SortOrder:"Descending" } }`.
  The `sectionscontroller` resolves `QueryOptions` into an items query (i.e.
  `GET Users/{userId}/Items?...WasSearched=true&SortBy=DateLastSearched&SortOrder=Descending...`).
  `[SRC-WEB]` for the section/query object; the controller's exact resolution of `QueryOptions`
  into `getItems` is `[INFERRED]` (not read line-by-line).
- Older servers or no results: falls through to the search request below with empty term, which
  returns `{Items:[], TotalRecordCount:0, ItemTypes:[]}` from `getSearchResults` (because
  `getSearchResults` short-circuits when no `SearchTerm`); `fetchSections` then returns `[]`
  when `!value`.

**Case B — with a search term:**

```
getSearchResults({
  SearchTerm: value,
  Recursive: true,
  EnableTotalRecordCount: false,
  ImageTypeLimit: 1,
  Limit: 16,
  ParentId: instance.params.parentId,       // scoped search when provided (e.g., inside a library)
  Fields: getSearchFields(instance),        // requested fields + PrimaryImageAspectRatio, ProductionYear (+Status,EndDate when no type/Series)
  GroupProgramsBySeries: true
}, signal)
```

`getSearchResults(query, signal)` in `apiclient.js`:
- if `!query.SearchTerm || query.SearchTerm.length < 1` → resolves empty
  `{Items:[], TotalRecordCount:0, ItemTypes:[]}` without network;
- pushes `getItems(currentUserId, query, signal)` (`GET Users/{userId}/Items?...`);
- unless `query.StartIndex` or `query.IncludeItemTypes` is set, or
  `query.IncludeSearchTypes === false`, also calls `getItemTypes(currentUserId, query, signal)`
  and attaches `responses[0].ItemTypes = responses[1].Items`;
- returns the first response (with `Items` = top results and `ItemTypes` = type list returned by
  server, each with `Name` etc.).
- (Note: in the `search.js` call `EnableTotalRecordCount` is `false`, so the response's
  `TotalRecordCount` is not meaningful; top results are limited by `Limit:16`.)

## 2. Rendering the response (`search.js` callback)

`topItems = result.Items; types = result.ItemTypes`:

- If `topItems.length > 0`:
  - push section `{ Id:"TopResults", Name: HeaderTopResults, Monitor:[], ListOptions: TopResultsListOptions, Items: topItems }`;
  - for each `type` of `types` (where `type = type.Name || type`):
    push section `{ Id: type, Name: getPluralItemTypeName(type), Monitor:[],
      ListOptions: getCardOptionsForType(type),
      QueryOptions: { IncludeItemTypes: type, Recursive:true, Limit:16,
        ParentId: instance.params.parentId, EnableTotalRecordCount:false, ImageTypeLimit:1,
        Fields: getSearchFields(instance, type),
        GroupProgramsBySeries: type==="Program" ? true : null,
        HasAired: type==="Program" ? null : true,
        SearchTerm: value } }`.
    The `sectionscontroller` then fetches each type section's items via `getItems` (inferred
    from QueryOptions shape; the controller code was not read line-by-line).
- Else (no top items):
  - `value && value.length < 2` → text section "TwoSearchCharsRequired";
  - else if `!value` → no sections;
  - else → text section "NoItemsMatchingFound";
  - text section shape: `{ Id:"error", ScrollDirection:"Vertical", ViewType:"text", SectionType:"text", TextInfo:{ Text: noResultsText } }`.

## 3. Debounce, abort and lifecycle

- `searchfields` emits `"search"` events; each event handler:
  - aborts the previous `currentSearchAbortController` if any;
  - creates a new `AbortController`;
  - calls `this.search(value, controller.signal)`.
- `search(value, signal)` calls `loading.show()`; if the view is paused it records
  `needsSectionsRefresh = true`; otherwise calls
  `this.onResume({ refresh:false, refreshSections:true, searchValue:value, signal })`.
- `onPause` aborts the current search and clears the controller; `searchfields.onPause()`.
- `onInputCommand`: event command `"search"` → `autoFocus()` search field + `preventDefault()`.
- Debounce interval is implemented in `searchfields.js` (not downloaded) — `[UNVERIFIED]`
  exact milliseconds. Abort-on-new-search is verified.

## 4. Related endpoints

| Purpose | Method/endpoint | Evidence |
| --- | --- | --- |
| Report searched item (card option `reportSearched:true`) | `POST Users/{userId}/SearchedItems` (C# `UserLibraryServiceApi.PostUsersByUseridSearcheditems`, body `UserLibraryReportItemsSearched`) | `[SRC-API]` signature; `[SRC-WEB]` endpoint strings `/SearchedItems`, `/RecentlySearched/Delete` |
| Recently searched query | `GET Users/{userId}/Items?...WasSearched=true&SortBy=DateLastSearched&SortOrder=Descending` | `[SRC-WEB]` `search.js` QueryOptions; server support ≥ 4.10.0.5 gate |
| Clear recently searched | `POST/DELETE Users/{userId}/RecentlySearched/Delete` (endpoint strings `/RecentlySearched/Delete` in `apiclient.js`) | `[SRC-WEB]` endpoint string; exact method not individually verified |
| Item-type list for chips/sections | `getItemTypes` (endpoint inferred `Items/{id}/...`/`ItemTypes`? not verified literal) | `apiclient.js` method exists; exact relative URL not extracted → `[UNVERIFIED]` |
| Search present | `grep` on apiclient methods `getSearchResults`, `getItemTypes` | `[SRC-WEB]` |

## 5. Server admin search

`/metadatamanager` and server library search use the same `Items` query with `SearchTerm` and
`IncludeItemTypes=Movie,Series,MusicAlbum,...` (metadata manager is out of scope for the client).
`[INFERRED from shared Items query implementation]`

## Implementation Blueprint for Emby External Launcher

- **Model changes (`Models/Dtos.cs` or a new `SearchModels.cs`):**
  - `SearchSection { string Id; string Title; string Kind ("top"|"type"|"text"); string? ItemType; string? Text; ObservableCollection<ItemTile> Items; }`.
  - `SearchResponseItemTypes` = `List<NameIdPair>` or `List<string>` mapped from `ItemTypes`.
- **`EmbyApiClient` changes:**
  - `Task<QueryResultBaseItemDto?> SearchAsync(SearchQueryOptions options, CancellationToken ct)`.
    Build `GET Users/{UserId}/Items` with `SearchTerm`, `Recursive=true`, `Limit` (default 16),
    `EnableTotalRecordCount=false` (matching reference), `ImageTypeLimit=1`, `Fields`,
    `ParentId` (if provided), `IncludeItemTypes` (per-type section), `GroupProgramsBySeries`,
    `HasAired`, and `EnableSearchTypes`/`IncludeSearchTypes` option (set `false` for per-type
    sections so the server doesn't recompute item types).
  - `Task<IReadOnlyList<NameIdPair>?> GetSearchItemTypesAsync(string term, ..., CancellationToken ct)`
    if the official snapshot has a generated endpoint (check `ItemsServiceApi`/`ItemLookupServiceApi`
    for an item-types method); otherwise the search response's `ItemTypes` may be obtained in
    the same top-level request via `IncludeSearchTypes=true` (as `getSearchResults` does), so no
    second endpoint is needed for the launcher: make one request with `IncludeSearchTypes=true`,
    read `ItemTypes` from the response if the DTO type exposes it
    (`QueryResultBaseItemDto.ItemTypes` exists? verify in `Model/QueryResultBaseItemDto.cs`; if
    not, deserialize the raw JSON property `ItemTypes` via a small local DTO/extension).
  - `ReportSearchedAsync(itemIds)` → `PostUsersByUseridSearcheditems` if recently-searched is
    enabled; `ClearRecentlySearchedAsync` only if endpoint verified live.
- **`SearchViewModel`:**
  - Properties: `SearchQuery` (setter triggers debounce), `IsSearching`, `ResultSections`,
    `HasResults`, `StatusMessage`.
  - On query change (after ~350 ms debounce): cancel prior CTS; if empty → clear sections and
    optionally load recently searched; if length == 1 → set message "Type at least 2 characters"
    (and do not call server? Reference still calls the server with 1-char term and gets empty
    top items; we can short-circuit client-side to match the user-visible message);
    else call `SearchAsync` once with `Limit=16, IncludeSearchTypes=true`, then build:
    Top Results section (items), type sections from `ItemTypes` (per-type call each with
    `IncludeItemTypes=type, Limit=16, IncludeSearchTypes=false`, run in parallel with cap),
    or text "No items matching your search".
  - Cache per-query results for Back navigation within the session (optional).
- **View:** `SearchView.xaml` — search box at top, sections `ItemsControl` inside `ScrollViewer`
  with horizontal rows per section; each row binds `ItemTile` and uses existing card template;
  audio items use primary action Play.
- **Error handling:** cancellation is silent; other errors show error text with Retry; 401 →
  re-auth; keep prior query results while showing error.
- **Performance:** one top-level request + one parallel request per returned type (reference
  does at most `1 + number of returned types`), `Limit=16`; cancel stale requests; no image
  downloads until rows realize.
- **Acceptance tests:**
  1. empty term → no HTTP Items request (and recent-search call only when enabled/verified);
  2. 1-char term → message shown;
  3. known live term returns top results + type sections (live read-only test with fixture data
     such as a movie name present in test server libraries, without logging private fields);
  4. stub response with empty Items and ItemTypes → "No items" text section;
  5. rapid typing aborts older requests (stub counts only latest completes / CancellationToken
     observed);
  6. `Ctrl+F`/search command focuses the box;
  7. clicking an audio result plays it; movie result opens Details.
