# Media Details — Movie Details

Evidence: `[SRC-WEB]` `/item` route + `item/item.js` (partial), `item/item.html` (31.5 KB
template), `apiclient.js` (`getItem`, `getSimilarItems`, `getThemeMedia`, `getIntros`,
`getLocalTrailers`, `getSpecialFeatures`, `getCriticsReviews`, `updateFavoriteStatus`,
`markPlayed`, `getPlaybackInfo`, `reportPlayback*`); `[SRC-API]` `BaseItemDto`,
`MediaSourceInfo`, `MediaStream`, `MovieInfo`, `ChapterInfo`; `[RUNTIME]` not captured
(authenticated page).

## 1. Visual structure `[INFERRED layout; verified data elements]`

```
┌ Header (back to previous list, title = movie name; search/user hidden on TV) ───────────┐
│                                                                                         │
│  Backdrop image (full-width, item Backdrop/0 or parent backdrop) + gradient             │
│   ┌ Poster (Primary, 2:3) ┐   Title (Name)                                              │
│   │                        │   Metadata: ProductionYear • OfficialRating • RunTimeTicks │
│   │                        │   Genres chips • CommunityRating / CriticRating             │
│   └────────────────────────┘   Action row: [Play / Resume] [Favorite] [Watched] [More]  │
│                                Tagline / Overview text                                 │
│  ─────────────────────────────────────────────────────────────────────────────────────  │
│  Tabs/sections (typical Emby item page): Media Info, Cast & Crew, Overview,             │
│  Special Features, Chapters, More Like This / Similar, Theme Media (if any)             │
│  - Media information: container, video/audio tracks, subtitles, file size/path          │
│  - People rows: directors/writers/cast (circular portraits + role text)                 │
│  - Chapters (if item has Chapters)                                                      │
│  - Similar items row (Items/{id}/Similar)                                               │
│  - Trailers (RemoteTrailers / LocalTrailers)                                            │
└─────────────────────────────────────────────────────────────────────────────────────────┘
```

## 2. Components (reference)

| Component | Purpose | Evidence |
| --- | --- | --- |
| Detail header/backdrop/poster | Shows primary artwork + metadata; auto backdrop uses `Movie` type (`home.js getAutoBackdropItemTypes`) | `item/item.html`, `home.js` |
| Action buttons | Play/Resume, Favorite, Mark Played, More | `item/item.js`; API methods verified |
| Resume state | Play label/position from `UserData.PlaybackPositionTicks`; resume rewind setting in `settings/playback.js` | API `UserData`; `[INFERRED]` label |
| People/cast | `BaseItemPerson` list (Directors/Writers/Actors etc. grouped by `Type`) | `BaseItemDto.People` |
| Media info panel | `MediaSources`/`MediaStreams`: resolution, codecs, bitrate, container, frame rate, audio/subtitle tracks | `[SRC-API]` models; web `mediainfo` module in import map |
| Chapters | `Chapters` array (`ChapterInfo`: `StartPositionTicks`, `Name`, `ImageTag`) | `[SRC-API]` `ChapterInfo.cs` |
| More Like This row | Similar items cards | `getSimilarItems` |
| Special features / trailers | Local trailers and special features (if present) | `apiclient.js` methods |
| Critic reviews | `CriticReviews` list | `getCriticReviews` |
| Theme media | Optional theme video/song | route `supportsThemeMedia`; `getThemeMedia` |

## 3. Data and API

| Data | Source | Endpoint |
| --- | --- | --- |
| Full movie item | `getItem(userId, itemId, options)` | `GET Users/{userId}/Items/{itemId}` |
| Playback | `playbackManager.play` → `getPlaybackInfo` | `POST Items/{itemId}/PlaybackInfo` |
| Start/progress/stop | playback manager | `POST Sessions/Playing`, `.../Progress`, `.../Stopped` |
| Similar | `getSimilarItems(itemId, {Limit, Fields})` | `GET Items/{itemId}/Similar` |
| Local trailers | `getLocalTrailers(itemId)` | `Users/{userId}/Items/{itemId}/LocalTrailers` |
| Special features | `getSpecialFeatures(itemId)` | `Users/{userId}/Items/{itemId}/SpecialFeatures` |
| Intros | `getIntros(itemId)` | `Users/{userId}/Items/{itemId}/Intros` |
| Theme media | `getThemeMedia(itemId)` | `Items/{itemId}/ThemeMedia` |
| Critic reviews | `getCriticReviews` | `Items/{itemId}/CriticReviews` |
| Favorite/watched | `updateFavoriteStatus`, `markPlayed`/`markUnplayed` | `Users/{userId}/FavoriteItems/{id}`, `/PlayedItems/{id}` |
| User state refresh | `getItem`/`getUserItemData` after mutation (web `onUserDataUpdated` cache invalidation) | client cache invalidation |

## 4. States

- Loading item (skeleton / spinner); error + retry; not found (deleted item).
- Unplayed vs in-progress vs played → Play/Resume/Replay labels (resume ticks); progress bar.
- Favorite on/off; watched toggle optimistic update with rollback on error `[INFERRED]`.
- Media source selection when multiple versions (`MediaSources.Count > 1`) — version picker
  `[INFERRED]` (not verified in excerpt).
- Empty rows (no cast/similar/special features) hidden.

## Implementation Blueprint for Emby External Launcher

- **Current state:** `DetailsViewModel.LoadDetailsAsync` loads item via `GetItemAsync` and
  populates text/people/media info (see `CatalogViewModels.cs:940-1050`); `DetailsView.xaml`
  binds it; children (seasons/episodes/albums? tracks) are loaded; Play calls `PlayVideoAsync(item,
  transcode)`.
- **Changes:**
  - Add `IsLoading` + loading overlay; make `Load` awaited (no fire-and-forget); refresh
    `Title`/`Subtitle` from full item (`Progess.md` B).
  - Add `PlaybackLabel`: `Play` vs `Resume` (based on `UserData.PlaybackPositionTicks > 0` and
    `PlaybackPreferences.ResumePlayback`), and a `PlayFromBeginningCommand`.
  - Add collapsible/optional sections: `MoreLikeThis` (`GetSimilarAsync`), `LocalTrailers`,
    `SpecialFeatures`, `Chapters` (from item), `CriticReviews` (optional), theme media (defer).
  - Actions: Favorite/Watched update via `SetFavoriteAsync`/`SetPlayedAsync`, then refresh item
    from server or apply returned `UserItemDataDto` to `UserData` (avoid stale counts).
  - Context menu: Play, Play from beginning, Favorite, Mark played/unplayed, Go to Library,
    Copy title/path/ID (never copy tokens).
- **API additions in `EmbyApiClient`:** `GetSimilarAsync`, `GetLocalTrailersAsync`,
  `GetSpecialFeaturesAsync`, `GetIntrosAsync`, `GetThemeMediaAsync`, `GetCriticReviewsAsync`
  (wrappers over generated services or documented raw endpoints; add tests).
- **Data models:** reuse `BaseItemDto`, `BaseItemPerson`, `MediaSourceInfo`, `MediaStream`,
  `ChapterInfo`, `UserItemDataDto`; local view-model rows for people/media streams.
- **Settings:** `DisplaySettings.ShowMetadata`; `PlaybackPreferences.ResumePlayback`,
  `RememberPosition`; subtitle/audio language prefs.
- **Acceptance tests:** movie loads metadata and media info from live read-only fixture; Play
  starts at resume position; Play-from-beginning passes `startPositionTicks=0`; favorite/watched
  reflect server response after mutation on disposable account/stub; similar row loads only when
  endpoint returns items; loading/error states visible; missing item shows error without crash.
