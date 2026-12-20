# Libraries — TV Shows

Evidence: `[SRC-WEB]` `home_horiz/home.js` (`CollectionType` switch includes `tvshows`),
`apiclient.js` (`getNextUpEpisodes`, `getEpisodes`, `getSeasons`, `getItems`,
`getResumableItemsFromSeries`, `getSearchResults`); route `/tv` → `tv/tv.js`; `[SRC-API]`
`TvShowsServiceApi` (139 KB) and `ItemsServiceApi`. Exact on-screen layout of `tv/tv.js` /
`list.js` for the Series view was not read line-by-line — where described beyond verified
API/route evidence it is marked `[INFERRED]`.

## 1. Visual structure

- **TV Shows library root:** header "TV Shows", optional library tabs (`headerTabs` route
  metadata for `/tv` and list pages), toolbar sort/filter/view controls, poster grid/list of
  series (and optionally "Next Up"/"Latest" rows within the TV library or home sections).
- **Series detail page** (`/item?id=<seriesId>`): backdrop + series poster, title, year/rating/
  status, overview, Play/Resume/Next Up actions for the next episode, favorite/watched controls,
  seasons list (vertical or horizontal posters), cast/crew, similar.
- **Episode list per season:** usually rendered as part of the series details (seasons → episodes)
  or via the generic folder/list view (`/list` with `ParentId=seasonId&IncludeItemTypes=Episode`).
- `home_horiz` maps `tvshows` tabs to `tv/suggestions.js` (TV home suggestions controller)
  `[SRC-WEB]` `home_horiz/home.js`.

## 2. Components

| Component | Purpose | Evidence |
| --- | --- | --- |
| Series card/list (`cardbuilder`, `emby-itemscontainer`) | Series poster with title/year/status, unplayed count/progress | `[SRC-WEB]` |
| `tv/tv.js` controller | TV library controller with tabs (`headerTabs`) | route `/tv`; file downloaded (`tv/tv.js`) |
| Series details (`item/item.js`) | Seasons list, next-up episode, actions | `[SRC-WEB]` |
| Next Up card/row | Next episode to watch; `getNextUpEpisodes` / `getResumableItemsFromSeries` | `apiclient.js` |
| Season list (`getSeasons`) | `GET Shows/{seriesId}/Seasons` | `apiclient.js` |
| Episode list (`getEpisodes`) | `GET Shows/{seriesId}/Episodes` | `apiclient.js` |
| User data actions | Mark series/season/episode played, favorite | `apiclient.js` |

## 3. Data and API

| Purpose | Web client call | Endpoint | Notes |
| --- | --- | --- | --- |
| List series in library | `getItems(userId, { ParentId: viewId, IncludeItemTypes: "Series", Recursive: true, ... })` | `GET Users/{userId}/Items` | `[INFERRED]` exact query options; endpoint and parameters verified |
| Next up (global) | `getNextUpEpisodes(options)` | `GET Shows/NextUp` (options include `UserId`, `Limit`, `Fields`, `SeriesId`, `EnableImageTypes` etc.) | `[SRC-WEB]` verified; parameter names from C# `TvShowsServiceApi` |
| Next up for one series | `getResumableItemsFromSeries(options)` | SeriesId & local ID guard; on server ≥ 4.9.1 with `Limit=1` queries `Users/{userId}/Items/Resume` with `IncludeItemTypes=Episode`, `ParentId=SeriesId`, `SeriesId=null`; else `Shows/NextUp` | `apiclient.js` |
| Seasons | `getSeasons(seriesId, options)` | `GET Shows/{seriesId}/Seasons` | `[SRC-WEB]` |
| Episodes | `getEpisodes(seriesId, options)` | `GET Shows/{seriesId}/Episodes` with `SeasonId`, `StartItemId`, `Limit`, `Fields`, etc. | `[SRC-WEB]` (includes pre-4.8.0.29 `StartItemId` post-processing) |
| Upcoming episodes | `getUpcomingEpisodes(options)` | `GET Shows/Upcoming` | `[SRC-WEB]` |
| Missing episodes | `getMissingEpisodes(options)` | `GET Shows/Missing` on server ≥ 4.8.0.59 | `[SRC-WEB]` |
| Resumable episodes | `getResumableItems(userId, options)` | `GET Users/{userId}/Items/Resume` | `[SRC-WEB]` |
| Series details | `getItem(userId, seriesId, options)` | `GET Users/{userId}/Items/{seriesId}` | `[SRC-WEB]` |
| Mark played | `markPlayed(userId, [ids])` / `markUnplayed` | `POST Users/{userId}/PlayedItems/{itemId}` / `/Delete` | `[SRC-WEB]` |
| Favorite | `updateFavoriteStatus(userId, [id], bool)` | `POST Users/{userId}/FavoriteItems/{id}` or `/Delete` | `[SRC-WEB]` |

Data relationship: Series view → `Series` items → each series `Id` → `Shows/{seriesId}/Seasons`
(seasons with `IndexNumber`, `Id`) → `Shows/{seriesId}/Episodes?SeasonId={seasonId}` (episodes
with `ParentIndexNumber` = season number, `IndexNumber` = episode number, `UserData` per
episode, `SeriesId`, `SeasonId`). `UserData.UnplayedItemCount` on Series/Season gives badge
counts. Specials are usually `IndexNumber=0` / `Season 0` (`[INFERRED]`, not explicitly verified
in fetched code).

## 4. States

- Loading/empty/error as generic list; series with no episodes show an explicit empty season.
- Watched progress: played checkmarks and unplayed count.
- Next-up vs resume: next-up chooses next unwatched/resumable episode; play action starts at
  `UserData.PlaybackPositionTicks` if resuming.
- Refresh: route `canRefresh` re-fetches series and next-up.

## Implementation Blueprint for Emby External Launcher

- **Reuse:** `LibraryViewModel` for the TV Shows view; `DetailsViewModel` (currently loads
  `GetSeasonsAsync`/`GetEpisodesAsync` in `LoadDetailsAsync`) for series details; `ItemTile`
  for series/season/episode cards; `PlaybackManager` for episodes; `ImageCache`.
- **Add/verify:**
  - Series cards show `UserData.UnplayedItemCount` badge and progress.
  - Next Up row on Dashboard/Series: `EmbyApiClient.GetNextUpAsync` (new wrapper using generated
    `TvShowsServiceApi` `GetShowsNextup` if present, else raw `GET Shows/NextUp?UserId=...&Limit=...`)
    and `GetResumableItemsFromSeriesAsync` if needed for the series-level "Next Up".
  - In `DetailsViewModel`, add `NextUpEpisode`/`PlayNextUp` command; prefer `UserData` on the
    next-up item; for series Play button start the next up episode rather than the first episode.
  - Mark series played/unplayed via existing `SetPlayedAsync(seriesId, played)`; verify Emby
    applies to children (server-side behavior; live test read-only vs mutation only on a
    disposable server).
  - Upcoming/Missing rows are optional; skip unless Live TV/hyper-local library needs them.
- **Settings dependencies:** `DisplaySettings.ShowMetadata`, `HomeScreenSettings.ItemLimit`.
- **API models:** `BaseItemDto` fields `Status`, `EndDate`, `AirDays`, `AirTime`,
  `UserData.UnplayedItemCount`, `IndexNumber`, `ParentIndexNumber`, `SeriesId`, `SeasonId`.
- **Acceptance tests:** open TV library lists only `Series`; open series loads seasons and
  episodes grouped correctly (specials separate if present); Next Up returns first resumable
  episode; Play on series plays correct episode at saved position; mark played updates counts;
  empty series/season states visible.
