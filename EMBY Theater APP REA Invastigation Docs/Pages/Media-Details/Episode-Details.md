# Media Details — Episode Details

Evidence: `[SRC-WEB]` `/item` route (`item/item.js`), `apiclient.js` (`getItem`, `getEpisodes`,
`getNextUpEpisodes`, `getResumableItemsFromSeries`, `getThemeMedia`, `getIntros`,
`markPlayed`, `updateFavoriteStatus`); `[SRC-API]` `BaseItemDto` (`SeriesId`, `SeriesName`,
`SeasonId`, `SeasonName`, `IndexNumber`, `ParentIndexNumber`, `Overview`, `PremiereDate`,
`RunTimeTicks`, `MediaSources`, `MediaStreams`), `ChapterInfo`; `[RUNTIME]` not captured.

## 1. Visual structure `[INFERRED layout; verified data elements]`

```
┌ Header (back to season/series; title = episode name) ───────────────────────────────────┐
│  Episode still image (Primary/Thumb) or series backdrop                                  │
│   Title: "SxEy — Episode Title" (ParentIndexNumber/IndexNumber or IndexNumber only)      │
│   Series name link • Air date (PremiereDate) • Runtime • OfficialRating • ratings         │
│   Actions: [Play / Resume] [Favorite] [Watched] [More]                                    │
│   Overview                                                                                │
│  ─────────────────────────────────────────────────────────────────────────────────────   │
│  Media info: container, video/audio codecs, resolution, bitrate, audio/subtitle tracks   │
│  People / guest cast (if any)                                                             │
│  Chapters (if any)                                                                        │
│  More Like This / Next Up / Other Episodes rows (as provided by item controller)          │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

## 2. Components and behavior

| Component | Data / behavior | Evidence |
| --- | --- | --- |
| Episode header | `SeriesName`, `SeasonName`, `ParentIndexNumber` (season), `IndexNumber` (episode), `Name`, `Overview`, `PremiereDate`, `RunTimeTicks`, `OfficialRating`, `CommunityRating` | `[SRC-API]` `BaseItemDto`; `[SRC-WEB]` item controller/data |
| Series link | Navigate to `/item?id=<SeriesId>`; episode has `SeriesId`/`SeriesName` | item model fields; navigation `[INFERRED]` from standard detail behavior |
| Still/thumb | `ImageTags`/`Primary` image (landscape still for episodes; web requests item Primary image; `[INFERRED]` type) | `BaseItemDto.ImageTags`, `getImageUrl` |
| Play/Resume | `playbackManager.play({items:[episode], startPositionTicks})`; resume from `UserData.PlaybackPositionTicks` | `playbackmanager.js`; `UserData` |
| Watched/favorite | `markPlayed` / `markUnplayed`, `updateFavoriteStatus` | `apiclient.js` |
| Next episode | Playback manager queue/next-item; "Up Next" OSD (`videoosd.html` `upNextContainer`) | `[SRC-WEB]` `videoosd.html`; `[INFERRED]` queue behavior |
| Chapters | `Chapters` list on item; OSD chapters button; `nextChapter`/`previousChapter` commands | `[SRC-API]` `ChapterInfo`; `[SRC-WEB]` `inputmanager.js`, `videoosd.html` `btnChapters` |
| Media info | `MediaSources`/`MediaStreams` details | `[SRC-API]` models |
| Theme media / intros | Route supports theme media; `getIntros` returns intros before episode playback (`[INFERRED]` usage in playback manager `playTrailers`/`getIntros`) | `apiclient.js`; route flag |

## 3. Data/API summary

| Need | Call | Endpoint |
| --- | --- | --- |
| Episode details | `getItem(userId, episodeId, options)` | `GET Users/{userId}/Items/{episodeId}` |
| Series / season context | `SeriesId`, `SeasonId`, `ParentIndexNumber`, `IndexNumber`, `SeriesName`, `SeasonName` in DTO; optional `getItem(seriesId)` / `getSeasons` / `getEpisodes` | item endpoints |
| Play | `POST Items/{episodeId}/PlaybackInfo` → stream; reports `Sessions/Playing*` | playback manager |
| Played/favorite | `POST Users/{userId}/PlayedItems/{episodeId}` (`/Delete`), `FavoriteItems/{episodeId}` (`/Delete`) | `apiclient.js` |
| Next up | `getNextUpEpisodes` / `getResumableItemsFromSeries` | `Shows/NextUp`, `Users/{userId}/Items/Resume` |
| Chapters | in `BaseItemDto.Chapters` (`StartPositionTicks`, `Name`) | item payload |
| Intros | `getIntros(itemId, options)` | `Users/{userId}/Items/{itemId}/Intros` |
| Theme media | `getThemeMedia(itemId)` | `Items/{itemId}/ThemeMedia` |

## 4. States

- Loading; error; not found.
- Not started / in progress (progress bar, Resume label) / played (check, replay).
- Playback completes → progress reported stopped; episode marked played by server/client
  (`[INFERRED]` server handles played when playback reaches end; client reports stop with
  position; verify on live playback test).
- Next episode availability (last episode of series → no Up Next).

## Implementation Blueprint for Emby External Launcher

- **Existing:** `DetailsViewModel` handles any `BaseItemDto` including episodes; Play via
  `PlayVideoAsync(item, transcode)`; user data via item tiles/details.
- **Add/verify:**
  - Header formatting for episodes: prefer `SxEy` from `ParentIndexNumber`/`IndexNumber`, fall
    back to `IndexNumber`; show `SeriesName` + `SeasonName` with a `GoToSeriesCommand`
    (`GetItemAsync(SeriesId)` → reload details) and `GoToSeasonCommand` if useful.
  - `PlaybackLabel` (`Play`/`Resume`/`Replay`), progress bar from `UserData.PlayedPercentage` /
    `PlaybackPositionTicks` / `RunTimeTicks`.
  - Next/previous episode context: fetch series episodes (already via `GetEpisodesAsync`) to
    compute next episode; after playback stop/completion offer Up Next in video player (see
    `../Playback/Video-Player.md`).
  - `Chapters` display list if `item.Chapters` present; chapter-seeking in player later.
  - `Intros`: optional; if implemented, call `GetIntrosAsync(episodeId)` before main playback
    (play intro then main content) — mark as optional unless verified server returns intros.
- **API additions:** `GetIntrosAsync(itemId)`; `GetEpisodesAsync` already exists for next-episode
  lookup.
- **Error handling:** if `SeriesId` fetch fails when navigating to series, show toast and stay
  on episode; playback errors shown in player error state.
- **Acceptance tests:** episode renders SxEy + series link; resume position honored; marking
  played updates progress; next episode resolved correctly including season boundary and last
  episode; chapter list displays when fixture has chapters; series navigation loads series
  details.
