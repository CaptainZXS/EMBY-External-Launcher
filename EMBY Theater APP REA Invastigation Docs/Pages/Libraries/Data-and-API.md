# Libraries — Data and API

This file collects the concrete API calls used across library pages. Evidence: `[SRC-WEB]`
`modules/emby-apiclient/apiclient.js`; `[SRC-API]` `src/Emby.ApiClient/Api/*.cs`. Full
endpoint inventory: `../../Backend/API-Endpoint-Inventory.md`.

## 1. Listing and navigation calls

| UI need | JS method (web) | Endpoint | C# generated method(s) |
| --- | --- | --- | --- |
| Library roots | `getUserViews(options, userId)` | `GET Users/{userId}/Views` | `UserViewsServiceApi.GetUsersByUseridViews(userId, includeExternalContent?)` |
| Folder/library items | `getItems(userId, options)` | `GET Users/{userId}/Items?...` (or `GET Items` if no user) | `ItemsServiceApi.GetUsersByUseridItems(...)` / `GetItems(...)` |
| Item details | `getItem(userId, itemId, options)` | `GET Users/{userId}/Items/{itemId}` (or `GET Items/{itemId}`) | `UserLibraryServiceApi.GetUsersByUseridItemsById(userId, id)` (plus other item endpoints) |
| Root folder | `getRootFolder(userId)` | `GET Users/{userId}/Items/Root` | `UserLibraryServiceApi.GetUsersByUseridItemsRoot(userId)` |
| Ancestors / breadcrumbs | (C# only verified) | `GET Items/{id}/Ancestors?userId=...` | `LibraryServiceApi.GetItemsByIdAncestors(userId, id)` |
| Seasons | `getSeasons(seriesId, options)` | `GET Shows/{seriesId}/Seasons` | `TvShowsServiceApi` (season methods) |
| Episodes | `getEpisodes(seriesId, options)` | `GET Shows/{seriesId}/Episodes` | `TvShowsServiceApi` (episode methods) |
| Next up | `getNextUpEpisodes(options)` | `GET Shows/NextUp` | `TvShowsServiceApi` (next-up method) |
| Upcoming / missing | `getUpcomingEpisodes`, `getMissingEpisodes` | `GET Shows/Upcoming`, `GET Shows/Missing` | `TvShowsServiceApi` |
| Resume | `getResumableItems(userId, options)` | `GET Users/{userId}/Items/Resume` | `ItemsServiceApi.GetUsersByUseridItemsResume(...)` |
| Latest | `getLatestItems(options)` | `GET Users/{userId}/Items/Latest` | `UserLibraryServiceApi.GetUsersByUseridItemsLatest(...)` |
| Search | `getSearchResults(query)` | `getItems` with `SearchTerm` (+ `getItemTypes` for types) | `ItemsServiceApi.GetUsersByUseridItems(... SearchTerm ...)` |
| Similar | `getSimilarItems(itemId, options)` | `GET Items/{itemId}/Similar` | `LibraryServiceApi.GetItemsByIdSimilar(...)` |
| Intros / trailers / specials / parts | `getIntros`, `getLocalTrailers`, `getSpecialFeatures`, `getAdditionalParts` | `Users/{uid}/Items/{id}/Intros`, `.../LocalTrailers`, `.../SpecialFeatures`, `Videos/{id}/AdditionalParts` | `UserLibraryServiceApi` / `LibraryServiceApi` |
| Critics reviews | `getCriticReviews(itemId)` | `GET Items/{id}/CriticReviews` | `LibraryServiceApi.GetItemsByIdCriticreviews(...)` |
| Instant mix | `getInstantMixFromItem(itemId, options)` | `GET Items/{itemId}/InstantMix` | `InstantMixServiceApi` |
| Recommendations | `getMovieRecommendations(options)` | `GET Movies/Recommendations` | `MoviesServiceApi` |
| Artists / album artists | `getArtists`, `getAlbumArtists` | `Artists` / `Artists/AlbumArtists` (C# service) | `ArtistsServiceApi` |
| Music genres | `getMusicGenres`, `getMusicGenre` | `MusicGenres` endpoints | `MusicGenresServiceApi` |
| Genres | `getGenres` (not in grep list; C#) | `Genres` | `GenresServiceApi` |
| Studios | — | `Studios` | `StudiosServiceApi` |
| Persons | — | `Persons` | `PersonsServiceApi` |
| Playlists | `getItems(IncludeItemTypes=Playlist)` | `Users/{uid}/Items?...` | `PlaylistServiceApi` (`GetPlaylistsByIdItems`, `PostPlaylists`, ...) |
| Collections/boxsets | `getItems(IncludeItemTypes=BoxSet)` | `Users/{uid}/Items?...` | `CollectionServiceApi`? (collection-related generated classes exist: `CollectionServiceApi.cs`) |

Query parameter names are verified from the generated `ItemsServiceApi` signatures: `ParentId`,
`Recursive`, `IncludeItemTypes`, `ExcludeItemTypes`, `SearchTerm`, `SortBy`, `SortOrder`,
`StartIndex`, `Limit`, `Fields`, `Filters`, `IsPlayed`, `IsFavorite`, `Genres`, `Years`,
`OfficialRatings`, `Tags`, `ExcludeTags`, `Studios`, `ArtistIds`, `AlbumIds`, `Person`,
`PersonIds`, `PersonTypes`, `EnableImages`, `ImageTypeLimit`, `EnableImageTypes`,
`EnableUserData`, `EnableTotalRecordCount`, `CollapseBoxSetItems`, `IsMissing`, `IsUnaired`,
`IsHD`, `Is4K`/`Is3D`, `HasSubtitles`, `HasTrailer`, `HasThemeSong`, `HasThemeVideo`, etc.

## 2. User-state mutation calls

| Action | JS method | Endpoint | C# method |
| --- | --- | --- | --- |
| Mark played | `markPlayed(userId, ids, date?)` | `POST Users/{userId}/PlayedItems/{itemId}` (+ `DatePlayed` if date) | `PlaystateServiceApi.PostUsersByUseridPlayeditemsById(userId, datePlayed, id)` |
| Mark unplayed | `markUnplayed(userId, ids)` | `POST Users/{userId}/PlayedItems/{itemId}/Delete` | `PlaystateServiceApi.PostUsersByUseridPlayeditemsByIdDelete` |
| Favorite | `updateFavoriteStatus(userId, ids, true)` | `POST Users/{userId}/FavoriteItems/{itemId}` | `UserLibraryServiceApi.PostUsersByUseridFavoriteitemsById` |
| Unfavorite | `updateFavoriteStatus(userId, ids, false)` | `POST Users/{userId}/FavoriteItems/{itemId}/Delete` | `UserLibraryServiceApi.PostUsersByUseridFavoriteitemsByIdDelete` |
| Like/dislike | `updateUserItemRating(userId, itemId, likes)` | `POST Users/{userId}/Items/{itemId}/Rating?likes=...` / `/Delete` | `UserLibraryServiceApi.PostUsersByUseridItemsByIdRating(Delete)` |
| Hide from resume | — | `POST Users/{userId}/Items/{itemId}/HideFromResume?hide=true` | `UserLibraryServiceApi.PostUsersByUseridItemsByIdHidefromresume` |

## 3. JSON model shape for library items

See `../../Backend/Data-Models.md` for field-by-field; generated C# `BaseItemDto` is the
authoritative typed model. Library-list requests should include `Fields` for what the UI shows
(e.g., `Overview`, `Genres`, `ProductionYear`, `PremiereDate`, `CommunityRating`,
`OfficialRating`, `RunTimeTicks`, `MediaSources`, `MediaStreams`, `SeriesStudio`,
`PrimaryImageAspectRatio`, `ProviderIds`, `Path`, `Status`, `EndDate`, `Taglines`, `Studios`).

## Implementation Blueprint for Emby External Launcher

- **Wrapper coverage in `EmbyApiClient`:** verify wrappers exist for every call in §1 that a
  page needs; add missing ones as typed methods with `CancellationToken`. Keep hand-written
  endpoints only where generated APIs lack them (e.g., `HomeSections`, `Sections/{id}/Items`,
  `Items/{id}/Ancestors` if no generated method, subtitle stream URLs, image URLs, `/Sessions`).
- **Parameter correctness:** build queries with exact Emby parameter names (`IncludeItemTypes`
  uses comma-separated item types; booleans lowercase `true`/`false`; `Fields` comma-separated).
  The existing `ItemsServiceApi` generated methods take typed parameters — prefer them.
- **Error normalization:** `ExecuteAsync` maps `ApiException`/HTTP status to `AuthIssue` and logs
  redacted context; all new methods must go through the same helper.
- **Performance:** request only needed `Fields` for list vs details; use `EnableUserData=true`
  only when the UI shows played/favorite state; `ImageTypeLimit=1` + explicit `EnableImageTypes`
  reduces payload; paging `StartIndex`/`Limit` must be passed through (no full-library fetch).
- **Acceptance tests:** for each new wrapper: stub protocol test asserting path/query/verb and
  response mapping; live read-only test where credentials are available; no mutation tests on
  real server.
