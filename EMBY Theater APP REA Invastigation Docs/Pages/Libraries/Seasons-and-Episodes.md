# Libraries — Seasons and Episodes

Evidence: `[SRC-WEB]` `apiclient.js` `getSeasons`, `getEpisodes`, `getResumableItemsFromSeries`,
`getNextUpEpisodes`; `[SRC-API]` `TvShowsServiceApi`, `LibraryServiceApi`; `[SRC-WEB]`
`item/item.html`/`item/item.js` (series details); `list/list.js` for folder-style episode lists.

## 1. Navigation hierarchy

```
TV Shows library view (CollectionType=tvshows)
  └─ Series item (Type=Series, Id=seriesId)
       ├─ Seasons: GET Shows/{seriesId}/Seasons
       │     └─ Season item (Type=Season, Id=seasonId, IndexNumber)
       │           └─ Episodes: GET Shows/{seriesId}/Episodes?SeasonId={seasonId}&SeriesId={seriesId}
       │                 └─ Episode item (Type=Episode, Id, IndexNumber, ParentIndexNumber, SeriesId, SeasonId)
       │                       └─ Play → playbackManager → PlaybackInfo/stream → player
       └─ Next Up / Resume: Shows/NextUp (or Users/{userId}/Items/Resume scoped by ParentId/SeriesId)
```

- Seasons are fetched per series (`Shows/{id}/Seasons`), not per view.
- Episodes can be fetched via `/Shows/{seriesId}/Episodes` with optional `SeasonId`,
  `StartItemId`, `Limit`; the web API client contains backward-compatibility handling for
  `StartItemId` on servers older than 4.8.0.29 (`apiclient.js` `getEpisodes`).
- Series Next Up (`getResumableItemsFromSeries`): for `Limit=1` on servers ≥ 4.9.1 it calls
  `Users/{userId}/Items/Resume` with `IncludeItemTypes=Episode`, `ParentId=seriesId`,
  `SeriesId=null`; otherwise `Shows/NextUp` with the `SeriesId` option (`apiclient.js`).

## 2. Visual structure (series details)

- Header backdrop (series backdrop), poster art, title, year/rating, status (Continuing/Ended),
  overview, genre chips, action row (Resume/Play, favorite, watched, more).
- Seasons section: horizontal/vertical list of season cards (season poster + name/number);
  selecting a season loads its episodes (either replaced in place or shows all episodes grouped
  under season headers — `[INFERRED]`; item controller behavior not read line-by-line).
- Episode rows: episode thumbnail (`Primary` image, landscape), episode number/title,
  description snippet, air date, runtime, played checkmark/resume progress, overflow menu.
- Episode details: still image, title "SxEy - Title", overview, air date, runtime, cast/crew,
  play/resume, favorite/watched, next episode.
- "Play" on a series typically starts the next-up/first-unwatched episode (`[INFERRED]` common
  Emby behavior; `getResumableItemsFromSeries` exists for this purpose).

## 3. Episode ordering and numbering

- `ParentIndexNumber` = season number (0 = specials typically), `IndexNumber` = episode number.
- Query sort: Emby server default orders episodes by production/air order depending on series
  `DisplayOrder`/`SeriesDisplayOrder` (generated enum exists: `Model/SeriesDisplayOrder.cs`);
  client can pass `SortBy=ParentIndexNumber,IndexNumber` (or `SortName`) — exact web client
  options not line-verified → `[INFERRED]`.
- Season 0 / specials: server returns as regular season with `IndexNumber=0`; UI may label
  "Specials" (`[UNVERIFIED]`).

## 4. Data/API summary

| Need | Method (JS) | Endpoint |
| --- | --- | --- |
| Series metadata | `getItem(userId, seriesId)` | `GET Users/{userId}/Items/{seriesId}` |
| Seasons | `getSeasons(seriesId, options)` | `GET Shows/{seriesId}/Seasons` |
| Episodes | `getEpisodes(seriesId, options)` | `GET Shows/{seriesId}/Episodes` |
| Episode details | `getItem(userId, episodeId)` | `GET Users/{userId}/Items/{episodeId}` |
| Next up for series | `getResumableItemsFromSeries(options)` | `Shows/NextUp` or `Users/{userId}/Items/Resume` |
| Resume position | part of `UserData.PlaybackPositionTicks` | N/A (returned on items) |
| Mark played/unplayed | `markPlayed`/`markUnplayed` | `POST Users/{userId}/PlayedItems/{id}` / `/Delete` |
| Favorite | `updateFavoriteStatus` | `POST Users/{userId}/FavoriteItems/{id}` / `/Delete` |

## 5. States

- Season with no episodes → empty message; series with no seasons → empty message.
- Resume/progress: partially watched episodes show progress bar (`UserData.PlayedPercentage` /
  `PlaybackPositionTicks`); fully played show check; next episode marked.
- Errors: series details load failure shows error state; retry via refresh.

## Implementation Blueprint for Emby External Launcher

- **Current code:** `DetailsViewModel.LoadDetailsAsync(BaseItemDto)` fetches full item with
  `GetItemAsync`; when item has child items/seasons, it calls `GetSeasonsAsync` and
  `GetEpisodesAsync` (see `CatalogViewModels.cs:940-1050`; existing `EmbyApiClient.GetSeasonsAsync`,
  `GetEpisodesAsync`, `GetEpisodesAsync(seriesId, seasonId)`); renders child items in
  `Views/DetailsView.xaml`. `LibraryViewModel` can also browse seasons/episodes as folder items
  from `GetItemsAsync`.
- **Add:**
  - `DetailsViewModel.ChildItems` model distinguishing Season vs Episode vs Track groups;
    season selector that filters `Episodes` by `SeasonId` without re-fetching everything if
    already loaded; else call `GetEpisodesAsync(seriesId, seasonId)`.
  - `NextUp` command/property: `EmbyApiClient.GetNextUpAsync` (generated `TvShowsServiceApi`
    method if available, else explicit documented `GET Shows/NextUp?...`) and series-scoped
    resume call.
  - Episode card fields: `EpisodeLabel` (`S{ParentIndexNumber}:E{IndexNumber}`),
    `AirDate`, `Runtime`, `Overview`, `ThumbUrl`, `ProgressFraction`, `Played`.
  - `PlayEpisodeCommand` / `PlayNextUpCommand` call `MainViewModel.PlayVideoAsync(episode)`.
  - "Go to Series" from episode details (context menu + link) via `GetItemAsync(seriesId)`.
- **Data models:** `BaseItemDto` already has `SeriesId`, `SeasonId`, `ParentIndexNumber`,
  `IndexNumber`, `SeriesName`, `SeasonName`, `UserData`, `Chapters` (if present).
- **Performance:** cache seasons/episodes per series in the details request scope; load images
  lazily (thumbnails); do not re-request full series on each season switch.
- **Acceptance tests:** series details loads seasons and episodes; selecting season filters
  correctly; Play Next Up chooses the first resumable/unwatched episode; episode Play uses
  resume ticks when `PlaybackPreferences.ResumePlayback` and `RememberPosition`; played toggling
  updates episode and series unplayed count on next refresh; error on seasons fetch shows retry.
