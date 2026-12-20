# Search — Search Interface

Evidence: `[SRC-WEB]` `search/search.js` (fully read), `modules/tabbedview/sectionscontroller.js`
(names referenced), `app.js` route `/search`, `index.html` import map (`searchfields` not listed
in the import map excerpt; `searchfields.js` is imported by relative path `./searchfields.js`).

## 1. Layout

```
┌ Header: back (history), title (default "Search" / route), [search icon hidden on /search?] ─┐
├────────────────────────────────────────────────────────────────────────────────────────────┤
│  .searchFields (padded-left/right, padded-bottom, margin-top:-.75em)                       │
│    [ search input (auto-focused when command "search" arrives) ]                           │
├────────────────────────────────────────────────────────────────────────────────────────────┤
│  .sections (sectionscontroller)                                                            │
│    No term, server ≥ 4.10.0.5:                                                             │
│      Section "Recently Searched" (3-line cards from Users Items with WasSearched=true)     │
│    With term and results:                                                                  │
│      Section "Top Results" (mixed item types, auto-shape cards)                           │
│      Section "<Plural Item Type>" for each type in result.ItemTypes (e.g., Movies, Shows,  │
│        Episodes, Albums, Artists, Songs, People, Playlists, ...)                           │
│          cards shaped per type (see below)                                                 │
│    No results:                                                                             │
│      vertical text section: "Type at least two characters" (1 char) or                     │
│      "No items matching your search" (term ≥ 2 chars, zero results)                        │
└────────────────────────────────────────────────────────────────────────────────────────────┘
```

- The page uses the shared full-height scroller (`emby-scroller`; root view from `baseview` +
  `sectionscontroller`, analogous to Home).
- The search field is rendered by `modules/search/searchfields.js` (not downloaded; it emits a
  `search` event with the current value; it exposes `onResume({refresh:false})`, `onPause()`,
  `autoFocus()` and accepts `{serverId, element, requestedItemFields}` options as called from
  `search.js`). Visual details of the field (icon, clear button, debounce) are `[UNVERIFIED]`.
- The `search` input command focuses the field (`SearchView.prototype.onInputCommand`:
  `"search"===e.detail.command → this.autoFocus(); e.preventDefault()`).
- Loading overlay: `loading.show()` is called at the start of every search; sections are
  fetched with an `AbortSignal`; `loading.hide()` is handled by the sections controller on
  completion (`[INFERRED]` from standard pattern).
- Background: standard page backdrop; cards from `cardbuilder` with `shape:"auto"` (per-type
  aspect/placeholder logic).

## 2. Card shapes by item type (verified `getCardOptionsForType`)

| Item type | Card options |
| --- | --- |
| `BoxSet`, `Playlist`, `Game`, `Book`, `PhotoAlbum`, `MusicArtist`, `Person` | `shape:"auto"`, `fields:["Name"]` |
| `Movie`, `Trailer`, `Series` | `shape:"auto"`, `fields:["Name","ProductionYear"]` |
| `Photo` | `shape:"auto"`, `fields:["Name"]` |
| `Audio` | `shape:"auto"`, `preferArtistTitle:true`, `fields:["ParentName","Name"]`, `action:"play"`, `sideFooter:true` |
| `TvChannel` | `shape:"auto"`, `fields:["Name","CurrentProgramParentName","CurrentProgramTime"]`, `defaultBackground:true` |
| `Program` | `shape:"auto"`, `fields:["ParentName","Name","AirTime"]`, `showAirDateTime:true`; special case: if the program's item has `AsSeries`, hides progress/air date/time and uses `ParentNameOrName` |
| `Tag` | `shape:"auto"`, `fields:["Name"]`, `defaultBackground:true`, `multiSelect:false` |
| default | `shape:"auto"`, `fields:["ParentName","Name"]` |

All card options include `focusTransformTitleAdjust:true`, `reportSearched:true`.

Top Results section uses `TopResultsListOptions = { shape:"auto", fields:["Name","Type","ProductionYear","ParentName"], showAirDateTime:false, focusTransformTitleAdjust:true, reportSearched:true }`.

## 3. Search fields requested

`getSearchFields(instance, type)`:
`requestedItemFields (from the current view's getRequestedItemFields()) + ",PrimaryImageAspectRatio,ProductionYear"`,
and when `type` is falsy or `"Series"`, also `",Status,EndDate"`. For top results (no type) this
adds `Status,EndDate`; for the Series type section it also adds them.

## 4. States

| State | UI |
| --- | --- |
| Idle, no term | Recently Searched list (server ≥ 4.10.0.5); otherwise empty sections (`fetchSections` returns the recently-searched section only when `!searchTerm && isMinServerVersion("4.10.0.5")`; otherwise it calls search with empty term → empty results → no sections). |
| Typing 1 character | After response, text section "TwoSearchCharsRequired" (if no top items) |
| No matches (≥ 2 chars) | Text section "NoItemsMatchingFound" |
| Loading | `loading.show()`; current search aborted when a new search starts or page pauses |
| Results | Top Results + per-type sections |
| Error | Not explicitly handled in `search.js`; sections controller / loading handles rejection (`[INFERRED]`); a new search recovers |
| Paused/hidden | `onPause` aborts in-flight search (`currentSearchAbortController.abort()`), clears controller, pauses search fields. While paused, `search()` sets `needsSectionsRefresh=true` instead of rendering; refresh happens on next resume. |

## Implementation Blueprint for Emby External Launcher

- **SearchView.xaml:** top `TextBox` (search box with clear button and placeholder "Search"),
  below it a `ScrollViewer` containing result groups. Bind `SearchQuery` (UpdateSourceTrigger=
  PropertyChanged with a debounce timer in the ViewModel or a small behavior), show progress
  ring while `IsSearching`, "Type at least 2 characters" hint for 1-char terms, no-results
  message, empty-query recent searches (if enabled).
- **Result cards:** reuse `ItemTile`; for Music/Audio items show artist as primary line with
  track title ("ParentName" + "Name"); show `ProductionYear` for Movie/Series; open details on
  click; for `Audio` primary action plays (reference `action:"play"`).
- **Type section headers:** `Top Results` then plural type names via a helper mapping item type
  → display name (e.g., Movie→Movies, Series→Shows or TV Shows, Episode→Episodes, Audio→Songs,
  MusicAlbum→Albums, MusicArtist→Artists, Person→People, Playlist→Playlists, BoxSet→Collections).
  `itemmanager.getPluralItemTypeName(type)` is the reference source; replicate labels as a
  static dictionary in the ViewModel (no need for whole itemmanager).
- **Focus:** page loads focus the search box; `Ctrl+F`/global search command navigates to Search
  and calls `SearchBox.Focus()` (currently missing — fix in `MainViewModel`/`SearchView`).
- **Behavior:** debounce ~350 ms, cancel prior request with `CancellationTokenSource` on each
  change and `OnNavigatedFrom`, keep previous results visible while typing to avoid flicker,
  clear when query emptied.
- **ViewModels:** `SearchViewModel` with `SearchQuery`, `TopResults`, `ResultSections`
  (`ObservableCollection<SearchSection>` each with Title + `ObservableCollection<ItemTile>`),
  `IsSearching`, `Message`, `HasResults`; existing `SearchCommand`/paging if kept.
- **Acceptance tests:** see next document.
