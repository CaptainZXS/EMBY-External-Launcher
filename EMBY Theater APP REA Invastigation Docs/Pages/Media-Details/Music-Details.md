# Media Details — Music Details

Evidence: `[SRC-WEB]` `/item` route (`item/item.js`), `/music` route (`music/music.js`),
`apiclient.js` (`getItem`, `getArtists`, `getAlbumArtists`, `getArtist`, `getMusicGenres`,
`getInstantMixFromItem`, `getItems`, `getThemeMedia`, `getSimilarItems`, `updateFavoriteStatus`,
`markPlayed`); `[SRC-API]` `ArtistsServiceApi`, `AudioServiceApi`, `MusicGenresServiceApi`,
`InstantMixServiceApi`, `BaseItemDto` (`ArtistItems`, `AlbumArtist`, `Album`, `AlbumId`,
`Artists`, `IndexNumber`, `ParentIndexNumber`, `RunTimeTicks`, `MediaSources`); `[SRC-EC]
`[SRC-ELEC]` libmpv audio plugin. UI layout not read line-by-line → `[INFERRED]` where layout is
described.

## 1. Item types and hierarchy

```
Music library (CollectionType=music)
  ├─ MusicArtist / Artist (Type MusicArtist/Artist; Id, Name, ImageTags)
  │     ├─ Albums (Type MusicAlbum; AlbumArtist, ProductionYear, ChildCount, UserData)
  │     │     └─ Tracks (Type Audio / MediaType Audio; IndexNumber, ParentIndexNumber=disc?)
  │     └─ Songs (all tracks by artist)
  ├─ MusicAlbum (standalone; album art square, AlbumArtist, ProductionYear)
  │     └─ Track list (Audio items under ParentId=albumId, ordered by ParentIndexNumber, IndexNumber)
  ├─ MusicGenre (from GET MusicGenres) ─▶ albums/songs
  └─ Playlist (see ../Libraries/Playlists.md) ─▶ Audio items
```

## 2. Visual structure `[INFERRED layout; verified data elements]`

- **Album details (`/item?id=<albumId>`, Type MusicAlbum):** square album cover (Primary image),
  album title, artist link, year, genres, runtime/track count, action row (Play, Shuffle,
  Instant Mix, Favorite, More), track list rows (track number, title, duration, favorite/played
  state?), "More from artist"/similar albums rows if available.
- **Artist details (`/item?id=<artistId>`, Type MusicArtist):** artist image (Primary), name,
  overview (if any), action row (Play All, Shuffle), Albums grid (horizontal/vertical), Songs
  list, similar artists.
- **Track details:** usually not a separate page; selecting a track plays it or selects row
  actions (Play, Play Next, Add to Queue, Go to Album, Go to Artist, Favorite) — `[INFERRED]`
  from typical music UI; evidence: playbackManager queue methods + context menu module.
- **Now Playing (audio OSD):** separate from details; see `../Playback/Audio-Player.md`.
- **Detail header:** context menu (`itemContextMenu`) + header back button; theme media flag on
  route.

## 3. Data/API

| Need | JS / C# method | Endpoint |
| --- | --- | --- |
| Album/artist item | `getItem(userId, itemId, options)` | `GET Users/{userId}/Items/{itemId}` |
| Album tracks / children | `getItems(userId, { ParentId: albumId, Recursive: true, IncludeItemTypes: "Audio", Fields, SortBy: "ParentIndexNumber,IndexNumber,SortName" })` | `GET Users/{userId}/Items?...` (`[INFERRED]` exact sort options; params verified) |
| Artist albums | `getItems(userId, { AlbumArtistIds or ArtistIds: artistId, IncludeItemTypes: "MusicAlbum", Recursive: true, ... })` / `getArtists`/`getAlbumArtists` | `GET Users/{userId}/Items?...`; `ArtistsServiceApi` |
| Artists list | `getArtists(userId, options)`, `getAlbumArtists(userId, options)` | C# `ArtistsServiceApi` (artists endpoints) |
| Music genres | `getMusicGenres`, `getMusicGenre` | `MusicGenres` endpoints (C# `MusicGenresServiceApi`) |
| Play all / queue | `playbackManager.play({items: tracks, startPositionTicks})` | player + `Items/{id}/PlaybackInfo` + stream URL |
| Instant mix | `getInstantMixFromItem(itemId, options)` | `GET Items/{itemId}/InstantMix` (C# `InstantMixServiceApi`) |
| Similar | `getSimilarItems(itemId, options)` | `GET Items/{itemId}/Similar` |
| Favorite | `updateFavoriteStatus(userId, [itemId], bool)` | `POST Users/{userId}/FavoriteItems/{itemId}` (+ `/Delete`) |
| Played (audio) | `markPlayed`/`markUnplayed` | `POST Users/{userId}/PlayedItems/{itemId}` (+ `/Delete`) |
| Audio stream (universal) | `getAudioStreamUrl(...)` | `Audio/{itemId}/universal?UserId=..&DeviceId=..&...` |
| Theme media | `getThemeMedia(itemId)` | `Items/{itemId}/ThemeMedia` |

Model fields used by album/artist views (verified in `BaseItemDto` / `AlbumInfo`/`ArtistInfo`/
`SongInfo`/`MusicVideoInfo` models exist in `[SRC-API] Model/`): `Name`, `AlbumArtist`,
`Artists`, `ArtistItems`, `Album`, `AlbumId`, `AlbumArtist`, `IndexNumber`, `ParentIndexNumber`,
`ProductionYear`, `Genres`, `RunTimeTicks`, `ChildCount`, `MediaSources`, `ImageTags`.
`AlbumInfo.cs`, `ArtistInfo.cs`, `SongInfo.cs` exist (for lookup); the generic item DTO is used
by pages.

## 4. States

- Loading artist/album tracks; error + retry; empty artist/album (no tracks).
- Playing indicators: current track highlighted in queue/now playing (`[INFERRED]`).
- Favorite/played updates; shuffle/repeat state in playback manager not stored per album.
- Audio continues when navigating away (same window/app); `audio-on` power-save active during
  playback (`videohandler.js`).

## Implementation Blueprint for Emby External Launcher

- **Existing:** `DetailsViewModel` handles any item but is video-centric; music library items
  can be listed with `LibraryViewModel`; `AudioPlayerViewModel` + `AudioPlayerView` +
  `MiniPlayerView`; `MainViewModel.PlayAudioQueueAsync(tracks, startIndex)`; "♫ Play all" in
  library (queue folder's real audio tracks) per `Progess.md` G.5; `ArtistNames.Get(item)`
  helper in `PlayerViewModels.cs`; `LoadArtworkAsync` for album art.
- **Add:**
  - `IsAlbum`, `IsArtist`, `IsAudio` flags in `DetailsViewModel` and dedicated templates
    (`AlbumDetailsTemplate`, `ArtistDetailsTemplate`) in `DetailsView.xaml` (or separate
    `MusicDetailsView`).
  - `Tracks` (observable `ItemTile`/`TrackRow` with `TrackNumber = IndexNumber`,
    `DiscNumber = ParentIndexNumber`, `Duration`, `Artist`, `Album`, `IsPlaying/IsCurrent`),
    loaded by `GetItemsAsync` with `ParentId = album.Id`, `IncludeItemTypes="Audio"`,
    `Recursive=true`, `SortBy="ParentIndexNumber,IndexNumber,SortName"`.
  - `ArtistAlbums` loaded via `GetItemsAsync` with `AlbumArtistIds`/`ArtistIds` (choose the
    parameter verified by a live call) and `IncludeItemTypes="MusicAlbum"`.
  - Commands: `PlayAll` (queue tracks from index 0), `ShuffleAll` (shuffle queue),
    `PlayTrack(track)` (queue from that track), `PlayNext/AddToQueue` (audio queue),
    `InstantMix` (new `EmbyApiClient.GetInstantMixAsync(itemId)` using `InstantMixServiceApi`
    or raw `Items/{id}/InstantMix`), `Favorite`, `GoToArtist`/`GoToAlbum`.
  - `AudioPlayerViewModel` support for album/artist "Play all"/"Shuffle all": accept initial
    queue + start index + optional shuffle flag; show current track title/artist/album/artwork;
    highlight current track in album track list if bound to same playback session.
- **API additions in `EmbyApiClient`:** `GetArtistsAsync`, `GetAlbumArtistsAsync`,
  `GetMusicGenresAsync`, `GetInstantMixAsync` using generated services; keep `GetItemsAsync`.
- **Settings:** `PlaybackPreferences.Shuffle`/`Repeat`/`DefaultVolume`/`ShowMiniPlayer`/
  `ContinueAudioWhileNavigating`; `PreferredQuality`/`PreferDirectPlay` for audio stream
  choice (currently not consumed per `Progess.md` B — wire them).
- **Error handling:** unavailable artwork shows placeholder; playback error message from
  `PlaybackManager.Message` event; no audio queue emptying on transient errors.
- **Acceptance tests:** album loads tracks in disc/track order; Play All sends correct queue and
  starts index 0; Play Track starts at selected index; shuffle toggles order; repeat modes cycle;
  mini-player remains while navigating when enabled; Instant Mix loads and plays returned items;
  artist albums list loads; favorite updates; audio playback reports start/progress/stop.
