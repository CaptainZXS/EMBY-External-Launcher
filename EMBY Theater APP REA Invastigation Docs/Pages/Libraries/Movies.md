# Libraries — Movies

Evidence: `[SRC-WEB]` `CollectionType` values (`home_horiz/home.js` switch includes `movies`),
`list/list.js`, `item/item.js`, `cardbuilder.js`, `apiclient.js`; `[SRC-API]`
`ItemsServiceApi`, `MoviesServiceApi` (4.4 KB), `LibraryServiceApi`; `[SRC-WEB]` route table has
no dedicated `/movies` static route — movie views are reached via the generic `/list` and
`/item` controllers with the view's `CollectionType=movies` (dynamic route params). `[INFERRED
for exact URL format; verified collection type and controllers]`

## 1. Visual structure

- **Library root (Movies view):** header with title ("Movies"), library tabs where configured
  (`headerTabs`), toolbar (sort/filter/view settings), a grid of poster cards (default) or list
  rows. Cards show poster, title, year/metadata (if enabled), played badge/progress bar,
  favorite indicators on user-data controls.
- **Movie details (`/item?id=...`):** backdrop header with poster, title, metadata line
  (year • rating • runtime • genres), action buttons (Play / Resume, favorite, watched, more),
  overview, cast/crew rows, media info, similar/recommended rows. See `../Media-Details/Movie-Details.md`.
- TV headers use `headerTabs`; on the library page route `searchButton:"!tv"` is used on item
  pages, and the header carries search/user/menu buttons per route flags.

## 2. Components

| Component | Purpose | Evidence |
| --- | --- | --- |
| Library list (`list/list.js` + `emby-itemscontainer` + `cardbuilder`) | Browse movie view, folders, collections, box sets | `[SRC-WEB]` |
| Filters (`filterMenu`) | Filter by played/unplayed/favorite, genre, year, rating, etc. | `[SRC-WEB]` import map; API params |
| Sort (`viewSettings` or sort menu) | Name, production year, date created, community rating, runtime, date played (typical Emby sorts; exact client sort list not verified → `[UNVERIFIED]` exact options) | `[SRC-API] ItemsServiceApi` `SortBy`/`SortOrder` |
| Card user-data buttons (`emby-playstatebutton`, `emby-ratingbutton`) | Toggle played/favorite inline | import map; API `markPlayed`, `updateFavoriteStatus` |
| Item details (`item/item.js` + `item/item.html`) | Movie metadata, play/resume, cast, media info | `[SRC-WEB]` |
| Playback (`playbackManager`) | Start movie (resume position from `UserData.PlaybackPositionTicks`) | `[SRC-WEB]` `playbackmanager.js`, `apiclient.js` |
| Item context menu (`itemContextMenu`) | Play, Play from beginning (implied), favorite, watched, copy info etc. | import map `itemContextMenu` |

## 3. Data and API

| Action | Web client method | Endpoint | Notes |
| --- | --- | --- | --- |
| List movies | `getItems(currentUserId, { ParentId: viewId, IncludeItemTypes: "Movie", Recursive: true, Fields, SortBy, SortOrder, Filters, Genres, Years, StartIndex, Limit, ImageTypeLimit: 1, EnableImageTypes, EnableUserData: true })` | `GET Users/{userId}/Items?...` | Query keys verified from C# service parameters + JS `getItems`; exact client call options in `list.js` not line-verified (`[INFERRED]` for the exact option set) |
| Item details | `getItem(userId, itemId, options)` | `GET Users/{userId}/Items/{itemId}` | `[SRC-WEB]` `apiclient.js` |
| Play | `playbackManager.play({ items:[item], startPositionTicks })` → `getPlaybackInfo` | `POST Items/{itemId}/PlaybackInfo` then `POST Sessions/Playing` etc. | `[SRC-WEB]`; see `../Playback/` |
| Mark played/unplayed | `markPlayed(userId, [id])` / `markUnplayed` | `POST Users/{userId}/PlayedItems/{itemId}` / `.../Delete` | `[SRC-WEB]` `apiclient.js` |
| Favorite | `updateFavoriteStatus(userId, [id], true/false)` | `POST Users/{userId}/FavoriteItems/{itemId}` or `/Delete` | `[SRC-WEB]` |
| Recommendations (optional row) | `getMovieRecommendations(query)` | `Movies/Recommendations` | `[SRC-WEB]` `apiclient.js`; `[SRC-API]` `MoviesServiceApi` |
| Similar movies | `getSimilarItems(itemId)` / C# `GetItemsByIdSimilar` | `Items/{id}/Similar` | `[SRC-WEB]`, `[SRC-API]` |
| Images | `getImageUrl(item.Id, { type:"Primary", tag, maxWidth })` etc. | `Items/{id}/Images/Primary?...` (image endpoints) | `[SRC-WEB]` / launcher `ImageCache` |

Data relationship: view (`CollectionFolder`, `CollectionType:"movies"`) → movies (`Type:"Movie"`,
`ParentId` maybe folder/boxset) → movie details → playback. Box sets/collections are folders with
`Type:"BoxSet"`/`CollectionType:"boxsets"` nested under the library; `CollapseBoxSetItems` query
option controls grouping. `[SRC-API]` parameter name verified; behavior `[INFERRED]`.

## 4. States

- Loading skeleton/spinner while first page loads; empty library message if no movies.
- Filter results empty message; paging indicators.
- Error handling and retry via refresh; details page loading/error as in `../Media-Details`.
- Resume state: Play button shows resume/progress when `UserData.PlaybackPositionTicks > 0`
  (web item page shows resume affordance — `[INFERRED]` exact label; launcher details has this
  behavior pending).

## Implementation Blueprint for Emby External Launcher

- **Reuse:** `LibraryViewModel` with `OpenLibrary(view)` for the Movies view; `ItemTile` cards;
  `DetailsViewModel` for movie details; `PlaybackManager`/`LibVlcEngine` for playback;
  `ImageCache` for posters/backdrops.
- **Add:** explicit `Movie` template emphasis (poster 2:3, year + runtime subtitle), inline
  favorite/watched buttons on cards via context menu and/or overlay; "Movie Recommendations"
  row from `Movies/Recommendations` (server supports? verify via live read-only probe before
  enabling; otherwise skip row).
- **API:** existing `GetItemsAsync(ItemQuery)` — ensure it passes `IncludeItemTypes="Movie"`,
  `Recursive=true`, `ParentId=view.Id`, `EnableUserData=true`, `ImageTypeLimit=1`,
  `EnableImageTypes="Primary,Backdrop,Logo"`, `Fields` requested; add `GetMovieRecommendationsAsync`
  only if a live probe confirms the endpoint. Existing `GetSimilarAsync` may be needed for details.
- **Commands:** `Play`, `PlayFromBeginning`, `OpenDetails`, `ToggleFavorite`, `TogglePlayed`,
  `Refresh`, `ChangeSort`, `ApplyFilter`, `NextPage`/`PreviousPage`.
- **Acceptance tests:** movies list maps `Type:"Movie"` only; play from card calls
  `PlaybackManager.StartAsync`; resume position honored; favorite/watched update both server and
  card; box set folder navigation works; paging works; empty/error states.
