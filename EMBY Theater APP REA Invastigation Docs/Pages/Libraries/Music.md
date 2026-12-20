# Libraries — Music

Evidence: `[SRC-WEB]` routes `/music` → `music/music.js` + `music/music.html` (headerTabs),
`home_horiz/home.js` (`music|audiobooks` → `music/suggestions.js`), `apiclient.js` methods
`getArtists`, `getAlbumArtists`, `getArtist`, `getMusicGenres`, `getMusicGenre`,
`getInstantMixFromItem`, `getItems`, `getAudioStreamUrl`, `getThemeMedia`; `[SRC-API]`
`ArtistsServiceApi`, `AudioServiceApi`, `MusicGenresServiceApi`, `PlaylistServiceApi`,
`InstantMixServiceApi`; `[SRC-ELEC]` audio playback through libmpv plugin and
`scripts/videohandler.js` audio power-save. Detailed `music/music.js` markup was not read
line-by-line; UI descriptions below are `[INFERRED]` where marked.

## 1. Visual structure

- **Music library** (`/music`): header "Music" with `headerTabs` (typical tabs: Suggestions,
  Artists, Albums, Songs, Genres, Playlists — exact tab labels set in `music/music.js`, not
  verified here → `[INFERRED]`). Content area lists cards/rows per tab.
- **Artists:** grid/list of artist cards (circular or portrait art, name); artist details page
  (`/item?id=<artistId>`) with albums and top songs.
- **Albums:** album cover grid (square art), title + artist subtitle; album details
  (`/item?id=<albumId>`) with play/shuffle actions and track list.
- **Songs/tracks:** list rows with index, title, artist/album, duration, play button; inline
  favorite/watched? (audio uses play count/favorite).
- **Now playing / audio player:** the web client plays audio through the same playback manager
  and `libmpv` plugin (`canPlayMediaType('audio')` true; `getDeviceProfile` includes Audio
  direct-play and transcode profiles). In the Electron shell, `videohandler.js` sends
  `audio-on`/`audio-off` for power-save. The web app has a now-playing/queue UI
  (`playQueueManager`, audio OSD modules in import map) — exact layout not captured.
  `[SRC-WEB]` `[SRC-ELEC]`

## 2. Data model and relationships

```
Music library view (CollectionType=music)
  ├─ MusicArtist (Type=MusicArtist / Artist)   [GET Artists?UserId=..&Recursive=true... / AlbumArtists]
  │    └─ MusicAlbum (Type=MusicAlbum)         [Albums by artist or GET Items?ArtistIds=..]
  │         └─ Audio (Type=Audio, MediaType=Audio)  [GET Items?ParentId=albumId&IncludeItemTypes=Audio]
  ├─ MusicGenre (GET MusicGenres?UserId=..) ─▶ albums/songs filtered by genre
  └─ Playlists (Type=Playlist) ─▶ playlist items (GET Playlists/{id}/Items)
```

Verified API methods in `apiclient.js` (grep): `getArtists`, `getAlbumArtists`, `getArtist`,
`getArtistPrefixes`, `getMusicGenres`, `getMusicGenre`, `getInstantMixFromItem`.
- C# `ArtistsServiceApi` (69 KB) covers artist queries and `/Artists/{name}` style routes;
  `AudioServiceApi` (58 KB) covers audio streaming endpoints; `MusicGenresServiceApi` (36 KB);
  `InstantMixServiceApi` (240 KB) covers instant mix endpoints.
- Audio stream URL: JS `getAudioStreamUrl(...)` → `Audio/{itemId}/universal` with `UserId`,
  `DeviceId`, media capabilities, `MaxStreamingBitrate`, `Container`, `AudioCodec`,
  `MaxAudioSampleRate`, `MaxAudioBitDepth`, start position, `EnableRemoteMedia`.
- `getInstantMixFromItem(itemId, options)` → `Items/{itemId}/InstantMix` (seed-based mix).

## 3. Playback

- Clicking a track plays it via `playbackManager.play({items:[...], startPositionTicks})`;
  album/artist Play/Shuffle buttons queue the album/artist tracks (common web client pattern;
  `btnPlay`/`btnShuffle`/`btnShuffle` classes exist in UI CSS/list views, e.g. welcome-page DOM
  query showed hidden `.btnPlay`/`.btnShuffle` buttons while list view scripts loaded).
- Queue management (`playQueueManager.js`): play now, play next, add to queue; shuffle and
  repeat modes (`RepeatNone`, `RepeatAll`, `RepeatOne` via `setRepeatMode`).
- Audio continues while browsing in the web app (single-page app window); Electron shell keeps
  the same window. The mpv plugin handles `audio` playback through libmpv with
  `--no-video`-like behaviour? In `libmpv.js`, `isVideo = item.MediaType == 'Video'` and
  `videoDialog`/embed creation depends on video; `audio-only` behavior is in `createMediaElement`
  for non-video items (`[SRC-ELEC]` partial read; audio path for non-video items not fully
  line-verified → `[INFERRED]`).
- Server reports start/progress/stop for audio the same way as video (`Sessions/Playing*`).

## 4. Music settings in reference

- `mpvplayer/audio` settings (speaker layout, passthrough codecs, DRC, exclusive mode, upmix) —
  mpv-specific; see `../Settings/Audio.md`.
- User playback `AudioLanguage` etc. under `settings/playback.html`.
- Subtitles n/a.

## 5. States

- Empty music library → empty state; artist without albums; album without tracks.
- Loading spinners for artists/albums; images lazy loaded.
- Now playing state reflected in player/OSD; audio power-save active during playback.
- Errors during track playback trigger `onPlaybackError` and may fall back to transcoding.

## Implementation Blueprint for Emby External Launcher

- **Current:** `LibraryViewModel` for music libraries; `AudioPlayerViewModel` +
  `AudioPlayerView.xaml` + `MiniPlayerView`; `MainViewModel.PlayAudioQueueAsync(tracks,
  startIndex)`; `LibVlcEngine(audioOnly)`; `PlaybackPreferences` (shuffle/repeat/volume/
  continue while navigating/mini player). `Progess.md` G.3/G.5: "♫ Play all" in library sends
  folder's real audio tracks to the music player; album art loaded in `AudioPlayerViewModel`
  (`LoadArtworkAsync`).
- **Add:**
  - Music-specific library tabs (artists/albums/songs/genres) in `LibraryView.xaml` when
    `CollectionType=="music"`, using `GetArtistsAsync`/`GetAlbumArtistsAsync`/`GetMusicGenresAsync`
    wrappers (generated `ArtistsServiceApi`/`MusicGenresServiceApi`).
  - Artist/Album detail templates with Play/Shuffle buttons, track table (track no., title,
    duration, favorite/played state).
  - `PlayNext` / `AddToQueue` queue behavior in `AudioPlayerViewModel` (currently queue + next/
    previous + shuffle/repeat); "Instant Mix" from artist/album/song using
    `GetInstantMixAsync` (`Items/{id}/InstantMix`).
  - Now-playing view parity: artwork, title/artist/album, transport, seek, volume, queue list,
    shuffle/repeat; keep mini-player while navigating if `ShowMiniPlayer` and
    `ContinueAudioWhileNavigating`.
- **API:** `GetItemsAsync` with `IncludeItemTypes="Audio"`, `ParentId`, `ArtistIds`, `AlbumIds`,
  `Genres`, `SortBy` (`Album,ParentIndexNumber,IndexNumber,SortName` etc.), `Recursive`;
  `GetArtistsAsync`/`GetAlbumArtistsAsync`; `GetMusicGenresAsync`; `GetInstantMixAsync`.
- **Settings:** audio quality/bitrate mapping (`PreferredQuality`, `PreferDirectPlay`),
  shuffle/repeat persistence, volume (`DefaultVolume`), continue-on-navigation.
- **Acceptance tests:** list artists/albums/tracks; album Play queues all tracks in order;
  previous/next/shuffle/repeat behave per `RepeatMode`; audio continues after navigating pages
  when enabled; mini-player shows current track; playback start/progress/stop reported; Instant
  Mix returns and plays items; artwork loads via `ImageCache`.
