# Libraries — Overview

Owner: hosted web frontend (`list/list.js`, `item/item.js`, `music/music.js`, `tv/tv.js`,
`videos/videos.js`, `books/books.js`, `games/games.js`, `home_horiz/home.js`). `[SRC-WEB]`
Evidence limitation: the captured route table (`live-evidence/local-emby-web-4.10.3.0/routes.txt`)
lists the static routes; per-library browsing URLs are constructed dynamically by `appRouter`
(e.g., `/list/list.html` with `serverId`, `parentId`, `collectionType`, `topParentId` query/hash
parameters) and were not observed in an authenticated runtime session. Endpoint shapes and
data relationships below are verified from the API client and route/controller evidence.

## Document map

- [Library Overview](Library-Overview.md) — generic browse page, card/list layout, sort/filter/paging
- [Movies](Movies.md)
- [TV Shows](TV-Shows.md)
- [Seasons and Episodes](Seasons-and-Episodes.md)
- [Music](Music.md)
- [Playlists](Playlists.md)
- [Search and Filters](Search-and-Filters.md)
- [Data and API](Data-and-API.md)

## Library types and how the reference identifies items

Verified identifiers (`BaseItemDto` / JS item properties; `[SRC-API]` `Model/BaseItemDto.cs`,
`[SRC-WEB]` `apiclient.js`):

| Identifier | Role |
| --- | --- |
| `Id` | Item GUID; used in item details, playback info, images, user data (`Users/{userId}/PlayedItems/{id}` etc.) |
| `ParentId` | Parent folder/series/season/album; library listing uses `ParentId={id}` |
| `SeriesId` / `SeasonId` | Episode's series/season linkage; episodes may also be fetched via `/Shows/{seriesId}/Episodes?SeasonId=...` |
| `TopParentId` / view id | Root library/view identifier used for library queries and breadcrumbs (returned by `Users/{userId}/Views` and items) |
| `CollectionType` | On views: `movies`, `tvshows`, `music`, `boxsets`, `playlists`, `livetv`, `channels`, `books`, `games`, `homevideos`, `folders`, `mixed`…; drives drawer/home layout (`03-Application-Navigation.md`) |
| `Type` | `Movie`, `Series`, `Season`, `Episode`, `MusicArtist`, `MusicAlbum`, `Audio`, `Book`, `Game`, `Video`, `Folder`, `CollectionFolder`, `Playlist`, `BoxSet`, `TvChannel`, `Recording`, etc. |
| `MediaType` | `Video` vs `Audio` (mostly for playback) |
| `IsFolder` / `IsFolder`-like hints | Folder vs playable leaf |
| `UserId` | Path for user-scoped queries; `apiClient.getCurrentUserId()` is needed for `Users/{userId}/Items...` |
| `ServerId` | Multi-server API client selection (`connectionmanager.getApiClient(serverId)`) |
| `IndexNumber` / `ParentIndexNumber` | Season/episode/track numbers used for ordering |
| `ServerId` / `ImageTags` / `BackdropImageTags` | Artwork URL construction |

## Page hierarchy (reference)

```
Drawer "My Media"  (GET Users/{userId}/Views)
  ├─ Movies view (CollectionType=movies)
  │    └─ list/grid of Movie items  ──▶ /item?id=<movieId>&serverId=..
  │          └─ Movie details → Play
  ├─ TV Shows view (tvshows)
  │    └─ list/grid of Series
  │          └─ Series details
  │                ├─ Seasons (GET Shows/{seriesId}/Seasons)
  │                │     └─ Episodes (GET Shows/{seriesId}/Episodes?SeasonId=..&SeriesId=..)
  │                │           └─ Episode details → Play
  │                └─ Next Up / episodes list
  ├─ Music view (music)
  │    ├─ Artists (GET Artists?UserId=.. or /Artists/{name}?)
  │    │     └─ Albums ──▶ album details ──▶ Tracks (Audio) → Play / queue
  │    └─ Albums / Songs / Playlists / Music genres etc. (library tabs per music module)
  ├─ Books / Games / Videos / Folders / mixed content
  │    └─ same folder/item navigation
  ├─ Playlists (PlaylistServiceApi / drawer section)
  └─ Live TV (dashboard; see Pages/Live-TV)
```

## Source references

| Topic | Source |
| --- | --- |
| Generic list controller | `live-evidence/local-emby-web-4.10.3.0/modules/list/list.js` (19 KB), route `/list/list.html` (`app.js`) |
| Item details controller | `.../modules/item/item.js` (125 KB), `item/item.html` (31.5 KB), route `/item` |
| Page settings/filters/sort UI modules | import map: `viewSettings`, `filterMenu`, `viewsettings`, `sortmenu`? (only `viewSettings`, `filterMenu` verified in import map), `modules/viewsettings/viewsettings.js`, `modules/filtermenu/filtermenu.js` |
| Library-specific controllers | `music/music.js`, `tv/tv.js`, `books/books.js`, `games/games.js`, `videos/videos.js`, `livetv/livetv.js` |
| API methods | `modules/emby-apiclient/apiclient.js` (`getItems`, `getUserViews`, `getSeasons`, `getEpisodes`, `getArtists`, `getAlbumArtists`, `getMusicGenres`, `getInstantMixFromItem`, `getSearchResults`, `getSimilarItems`, ...) |
| Models | `src/Emby.ApiClient/Model/BaseItemDto.cs`, `QueryResultBaseItemDto.cs`, `UserItemDataDto.cs` |

## Implementation Blueprint for Emby External Launcher

- **Existing implementation:** `LibraryViewModel` + `DetailsViewModel` + `SearchViewModel` in
  `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs`; `Views/LibraryView.xaml`,
  `Views/DetailsView.xaml`, `Views/SearchView.xaml`, `Views/Shared.xaml`; `EmbyApiClient` methods
  `GetUserViewsAsync`, `GetItemsAsync`, `GetSeasonsAsync`, `GetEpisodesAsync`, `GetItemAsync`,
  `SearchAsync`, `GetFavoritesAsync`, `SetPlayedAsync`, `SetFavoriteAsync`.
- **Reuse:** the hierarchical navigation stack/`Breadcrumbs`, paging (60), sorting, filters,
  grid/list toggle, selectable poster cards, "Play all" for music; library cache keyed per
  server/user (`Progess.md` A.6, G.5).
- **Add/verify:** view-type-specific layouts per `Library-Overview.md`; ancestors breadcrumb via
  `Items/{id}/Ancestors`; studios/tags filters; playlists; context-menu parity; lazy images;
  correct immediate reload on sort change and persisted grid/list setting (`Progess.md` B).
- **Acceptance:** see each page's blueprint and `../../Migration/Acceptance-Tests.md` libraries
  section.
