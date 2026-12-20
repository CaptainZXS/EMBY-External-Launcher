# Media Details — TV Show Details

Evidence: `[SRC-WEB]` `/item` route (`item/item.js`), `apiclient.js` (`getItem`, `getSeasons`,
`getEpisodes`, `getNextUpEpisodes`, `getResumableItemsFromSeries`, `getSimilarItems`,
`getThemeMedia`, `markPlayed`, `updateFavoriteStatus`, `reportPlayback*`); `[SRC-API]`
`TvShowsServiceApi` (139 KB), `BaseItemDto` (`SeriesId`, `SeasonId`, `Status`, `EndDate`,
`AirDays`, `AirTime`, `UserData.UnplayedItemCount`), `SeriesInfo`/`SeriesDisplayOrder` models;
`[RUNTIME]` not captured (authenticated page).

## 1. Visual structure `[INFERRED layout; verified data elements]`

```
┌ Header (back, title = series name; item route hides search/user only on TV) ───────────┐
│  Series backdrop (Backdrop/0 or ParentBackdrop) + gradient                             │
│   ┌ Poster (Primary) ┐  Series Name                                                     │
│   │                  │  Year • OfficialRating • Status (Continuing/Ended) • Genres      │
│   │                  │  Community/Critic rating • Air days/time (if present)           │
│   └──────────────────┘  [Resume / Play Next Up] [Favorite] [Mark Played] [More]         │
│                         Tagline/Overview                                                │
│  ────────────────────────────────────────────────────────────────────────────────────  │
│  Next Up / Resume row (next episode card(s), from Shows/NextUp or resume)               │
│  Seasons section: season cards (GET Shows/{seriesId}/Seasons)                           │
│    └ selecting a season shows its episodes (title, SxEy, thumb, overview, air date,     │
│       progress, played state)                                                           │
│  Cast & Crew, Media Info/Series Info, More Like This, Theme Media                        │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

## 2. Components and behavior

| Component | Purpose / data | Evidence |
| --- | --- | --- |
| Series header | `Name`, `ProductionYear`, `OfficialRating`, `Status`, `EndDate`, `Genres`, `Overview`, ratings, poster/backdrop tags | `BaseItemDto` properties from `SeriesInfo`/`BaseItemDto`; `[SRC-WEB]` item route |
| Play/Next Up action | Plays next-up episode or resumes partially watched episode; series-level `UserData.UnplayedItemCount` | `getNextUpEpisodes`, `getResumableItemsFromSeries` (`apiclient.js`) |
| Seasons list | `GET Shows/{seriesId}/Seasons`; each season has `IndexNumber` (0 = specials `[INFERRED]`), `Id`, poster tag, `UserData` | `apiclient.js` `getSeasons` |
| Episodes list | `GET Shows/{seriesId}/Episodes` with `SeasonId`; episode rows with `IndexNumber`, `ParentIndexNumber`, `Overview`, `PrimaryImageAspectRatio`/thumb, `UserData` | `apiclient.js` `getEpisodes`; model fields |
| Next Up row | Episodes from `GET Shows/NextUp` (filtered by `SeriesId` or parent), resume support | `apiclient.js`; C# `TvShowsServiceApi` |
| Mark played/unplayed | Series/season/episode user data via `PlayedItems` | `apiclient.js` `markPlayed`/`markUnplayed` |
| Favorite | `FavoriteItems` add/delete | `apiclient.js` |
| More Like This | Similar series via `Items/{id}/Similar` | `getSimilarItems` |
| Theme media | Series theme video/song (`supportsThemeMedia` route flag; `Items/{id}/ThemeMedia`) | `[SRC-WEB]`; `getThemeMedia` |

## 3. Data/API summary

| Need | JS method | Endpoint |
| --- | --- | --- |
| Series details | `getItem(userId, seriesId, options)` | `GET Users/{userId}/Items/{seriesId}` |
| Seasons | `getSeasons(seriesId, options)` | `GET Shows/{seriesId}/Seasons` |
| Episodes for season | `getEpisodes(seriesId, { SeasonId, Fields, ... })` | `GET Shows/{seriesId}/Episodes` |
| Next up | `getNextUpEpisodes({ SeriesId, Limit, Fields, ... })` | `GET Shows/NextUp` |
| Series-scoped resume | `getResumableItemsFromSeries({ SeriesId, Limit:1, ... })` | `Users/{userId}/Items/Resume` (server ≥ 4.9.1) or `Shows/NextUp` |
| Similar | `getSimilarItems(seriesId, { Limit })` | `GET Items/{seriesId}/Similar` |
| Played/favorite | `markPlayed` / `updateFavoriteStatus` | `Users/{userId}/PlayedItems|FavoriteItems/{id}` |
| Playback reporting | playback manager | `POST Sessions/Playing*` |

Data relationship summary: Series (`Type:"Series"`, `Id`) → Seasons (`ParentId?`/`SeriesId`,
`IndexNumber`) → Episodes (`SeriesId`, `SeasonId`, `ParentIndexNumber`, `IndexNumber`) →
Playback. `UserData.UnplayedItemCount` is returned on Series/Season for badges; after playing an
episode, refresh series/seasons to update counts (or apply returned list changes).

## 4. States

- Loading series / seasons / episodes independently (partial render allowed — show header as
  soon as item loads, episodes spinner within season area `[INFERRED]`).
- Empty seasons or empty season (no episodes) state.
- Next Up absent (series completed or unwatched with no resume) → Play starts S01E01
  (`[INFERRED]` standard Emby behavior).
- Errors on seasons fetch → inline retry; keep header.
- Series marked played → episodes update on refresh.

## Implementation Blueprint for Emby External Launcher

- **Existing:** `DetailsViewModel` handles `Series` items and calls `GetSeasonsAsync` and
  `GetEpisodesAsync`; renders child items generically. `EmbyApiClient.GetSeasonsAsync` and
  `GetEpisodesAsync(seriesId, seasonId)` already exist.
- **Add:**
  - Typed view-model collections: `Seasons` (SeasonRow: Id, Name/"Season N", IndexNumber,
    PosterUrl, UnplayedCount, IsPlayed) and `Episodes` (EpisodeRow extending `ItemTile` with
    `EpisodeCode`, `Overview`, `AirDate`, `ProgressFraction`, `ThumbUrl`, `IsPlayed`).
  - `SelectedSeason` property; on change either filter loaded episodes by `SeasonId` or call
    `GetEpisodesAsync(seriesId, seasonId)` (prefer filtering if all seasons' episodes were
    fetched; otherwise per-season fetch with caching).
  - `NextUpEpisode` + `PlayNextUpCommand` using new `EmbyApiClient.GetNextUpAsync(seriesId?)`
    (generated `TvShowsServiceApi` if available or raw `GET Shows/NextUp?UserId=...&SeriesId=...
    &Limit=1&Fields=...`), falling back to first unwatched episode; respect resume ticks.
  - `SeriesStatusText` from `Status`/`EndDate`; `AirSchedule` from `AirDays`/`AirTime` if present.
  - `SimilarShows` row via `GetSimilarAsync(seriesId)`; `GoToSeriesCommand` for episode
    navigation.
- **API additions in `EmbyApiClient`:** `GetNextUpAsync(seriesId, limit, ct)`,
  `GetSimilarAsync(itemId, limit, ct)`, `GetUpcomingEpisodesAsync` (optional).
- **Settings dependencies:** metadata visibility, item limit per row; resume settings.
- **Error handling:** if seasons request fails but item loaded, show header + inline error with
  retry; 401 propagates to re-auth; never clear loaded item.
- **Performance:** fetch series, seasons and first season's episodes in parallel after the
  series id is known; cache per series while the view is open; lazy-load episode thumbnails.
- **Acceptance tests:** series loads with seasons; first/selected season episodes correct;
  Next Up selects resumable/unwatched episode and Play starts at right ticks; marking an episode
  played refreshes unplayed badge; completed series Next Up behavior defined and tested; similar
  row optional; loading/empty/error states verified.
