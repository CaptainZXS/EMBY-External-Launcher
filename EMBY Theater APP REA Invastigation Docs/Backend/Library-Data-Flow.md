# Backend — Library Data Flow

Evidence: `[SRC-WEB]` `modules/emby-apiclient/apiclient.js` (`getUserViews`, `getItems`,
`getLatestItems`, `getResumableItems`, `getNextUpEpisodes`, `getSeasons`, `getEpisodes`,
`getHomeScreenSections`, `getHomeScreenSectionItems`, `getSearchResults`), `modules/list/list.js`,
`modules/home/hometab.js`, `modules/common/itemmanager/*` names in import map; `[SRC-API]`
`ItemsServiceApi`, `UserViewsServiceApi`, `UserLibraryServiceApi`, `TvShowsServiceApi`,
`ArtistsServiceApi`, `MusicGenresServiceApi`; current launcher `LibraryViewModel`,
`DashboardViewModel`, `EmbyApiClient`.

## 1. Server-side data model for libraries

```
User (Users/{id})
  └─ Views (Users/{userId}/Views) ──▶ CollectionFolder/UserView items:
       Id, Name, CollectionType (movies|tvshows|music|boxsets|playlists|livetv|...),
       ImageTags/PrimaryImageTag, ItemId?, Guid?
         │
         └─ Items (Users/{userId}/Items?ParentId=view.Id or view-specific queries)
              ├─ Folder / Season / MusicAlbum / Series ... (hierarchy via ParentId)
              │     └─ Items(...ParentId=folder.Id)
              └─ leaves: Movie, Episode, Audio, Video, Book, etc. (playable/detail)
                   └─ Item details (Users/{userId}/Items/{itemId}) incl. MediaSources/MediaStreams
```

- All item queries are *relative to the user* (`userId` in path) because user data/filters
  (played, favorite, access) depend on the user; server-level `Items` exists too but the web
  client uses user-scoped queries.
- `CollectionType` drives specialized UI: `movies`, `tvshows`, `music`, `homevideos`, `books`,
  `games`, `boxsets`, `playlists`, `folders`, `livetv`, `channels`, `mixed`. In `home_horiz`,
  `music`/`audiobooks` share the music suggestion controller.
- `BaseItemDto.Type` decides card/detail template; `IsFolder` tells whether selecting navigates
  deeper or opens details/plays.

## 2. Fetching patterns by page

| Page | Primary calls | Notes |
| --- | --- | --- |
| Home | `getCurrentUser` + `getHomeScreenSections` + per-section `getHomeScreenSectionItems`; fallback: `getUserViews`, `getUser`/resumable/latest/next-up/favorites | see `../Pages/Home/Data-and-API.md` and `08-Performance-and-Caching.md` |
| Library list (generic `/list`) | `getItems(userId, query)` with `ParentId`/`Recursive`/`IncludeItemTypes`/`StartIndex`/`Limit`/`SortBy`/`SortOrder`/`Filters`/`Fields`/`ImageTypeLimit`/`EnableImageTypes`/`EnableUserData`; `getUserViews` for roots | `list.js` uses generic query options; the exact default query built in `list.js`/`itemstab` not line-verified → `[INFERRED]` |
| TV series | `getItem(userId, seriesId)` + `getSeasons(seriesId)` + `getEpisodes(seriesId, {SeasonId})` (+ next-up) | verified endpoints |
| Music | `getArtists`/`getAlbumArtists`/`getItems(IncludeItemTypes=Audio/MusicAlbum)`/`getInstantMixFromItem` | verified methods |
| Search | `getSearchResults` (`getItems` with SearchTerm + `getItemTypes`) then per-type `getItems(IncludeItemTypes=type, SearchTerm)` | `search/search.js` |
| Details | `getItem(userId, itemId)`; related endpoints (`Similar`, `LocalTrailers`, `SpecialFeatures`, `Intros`, `ThemeMedia`, `CriticReviews`, `AdditionalParts`) | verified method names |

## 3. Paging, sorting, filtering

- **Paging:** request `StartIndex` (0-based) and `Limit`; response `TotalRecordCount` when
  `EnableTotalRecordCount` true (search sets it false and uses `Limit:16` without total).
- **Sorting:** `SortBy` comma-separated field names (e.g., `SortName`, `ProductionYear`,
  `DateCreated`, `CommunityRating`, `Runtime`, `DatePlayed`, `IndexNumber`, `Album`,
  `ParentIndexNumber`); `SortOrder` `Ascending`/`Descending`.
- **Filters:** `Filters` (e.g., server filter keys for played/unplayed/resumable), `IsPlayed`,
  `IsFavorite`; taxonomy `Genres`/`GenreIds`, `Years`, `OfficialRatings`, `Tags`/`ExcludeTags`,
  `Studios`/`StudioIds`, `ArtistIds`, `AlbumIds`, `Person`/`PersonIds`/`PersonTypes`.
- **Fields:** list queries request only needed fields plus image aspect fields; details fetch
  full item (with `Fields` expanded). `normalizeFields(options)` in JS adds defaults; in C#
  pass explicit `fields` from the generated method parameter.

## 4. Library mutations (user data)

- `markPlayed`/`markUnplayed`, `updateFavoriteStatus`, `updateUserItemRating` return
  `UserItemDataDto`; web `onUserDataUpdated` updates cached items/events.
- Hidden-from-resume: `POST Users/{userId}/Items/{itemId}/HideFromResume?hide=true`.
- Admin library changes: virtual folders, refresh — see `API-Endpoint-Inventory.md` §6 and
  `../Pages/Server-Administration/README.md`.

## 5. Current launcher data flow (baseline)

- `DashboardViewModel.LoadCoreAsync`: parallel `QuerySafeAsync` calls for views, resume (limit),
  latest, favorites, recent/played items; caches with TTL (`HomeCacheSeconds`), in-flight
  dedupe; builds `HomeSection`s; hidden libraries filtered; hero built from resume/recent.
- `LibraryViewModel`: caches `_views` per server/user; `OpenLibrary`/`OpenItem` manage a
  navigation stack; `LoadItemsCoreAsync` builds `ItemQuery` (`ParentId`, `Recursive`,
  `IncludeItemTypes` per filter, `StartIndex`/`Limit` page size 60, `SortBy`/`SortOrder`,
  `SearchTerm`, genres/years, `Fields`), calls `EmbyApiClient.GetItemsAsync`; filters/sorts locally
  or through query; breadcrumbs; grid/list toggle.
- `DetailsViewModel`: `GetItemAsync`, seasons/episodes, child items; play commands.
- API logic isolated in `EmbyApiClient.GetItemsAsync(ItemQuery)` / `GetUserViewsAsync` /
  `GetResumeItemsAsync` / `GetLatestItemsAsync` / `GetFavoritesAsync` / `GetSeasonsAsync` /
  `GetEpisodesAsync` / `SearchAsync` / `GetItemAsync`.
- Known gaps: sort change doesn't reload immediately; grid/list not persisted; no ancestors
  breadcrumbs; no server home sections; details fire-and-forget; missing playlists/similar/etc.

## Implementation Blueprint for Emby External Launcher

- **Keep** `EmbyApiClient` as the query builder boundary: extend `ItemQuery`/wrapper to support
  all parameters needed (`Fields`, `SortBy`, `SortOrder`, `StartIndex`, `Limit`,
  `EnableUserData`, `EnableTotalCount`, `ImageTypeLimit`, `EnableImageTypes`, `Genres`, `Years`,
  `StudioIds`, `Tags`, `IsPlayed`, `IsFavorite`, `ArtistIds`, `AlbumIds`, `Recursive`,
  `IncludeItemTypes`, `SearchTerm`, `ParentId`).
- **Add**: `GetHomeSectionsAsync`/`GetHomeSectionItemsAsync`, `GetAncestorsAsync`,
  `GetSimilarAsync`, `GetNextUpAsync`, `GetArtistsAsync`/`GetAlbumArtistsAsync`,
  `GetMusicGenresAsync`, `GetInstantMixAsync`; all with stub + live read-only tests.
- **Data flow rules:** ViewModels call `MainViewModel`/`EmbyApiClient`; never build query
  strings in views; cache per server+user and invalidate on user/server/connection change;
  cancel in-flight loads on navigation; filter hidden libraries at Home only (library list
  still reachable).
- **Acceptance:** each page's blueprint tests; especially `GetItemsAsync` query mapping test
  (assert parameter dictionary from `ItemQuery`), server home sections fallback, and live
  read-only library walk (library → series → seasons → episodes; artists/albums/tracks).
