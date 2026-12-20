# Playback — Audio Player

Evidence: `[SRC-WEB]` `modules/common/playback/playbackmanager.js` method list (audio methods,
`audioTracks`, `nextTrack`, `previousTrack`, `setRepeatMode`, `toggleShuffle`, `getPlayQueue`,
`isPlayingAudio`), `modules/playback/currentplayer.js`, import map (`playbackManager`,
`playQueueManager`, audio OSD modules), `apiclient.js` (`getAudioStreamUrl`,
`reportPlaybackStart/Progress/Stopped`, `Sessions/Playing*`), `/music` route; `[SRC-ELEC]`
`plugins/libmpv.js` (`canPlayMediaType('audio') === true`, `getDeviceProfile` audio entries),
`scripts/videohandler.js` (`audio-on`/`audio-off`), `main.js` (audio power-save blocker);
`[SRC-RUNTIME]` not captured.

## 1. What the reference does for audio

- Audio (`MediaType:"Audio"`, items of `Type:"Audio"`) is played by the same `playbackManager`
  and the same player plugin abstraction as video; on Electron that is the libmpv plugin
  (`canPlayMediaType` returns true for `'audio'`). `[SRC-ELEC]` `libmpv.js:204-213`
- libmpv's `getDeviceProfile(item)` includes DirectPlay profiles for `Video` and `Audio` with
  container unset (all containers) and high bitrate caps; transcoding profiles include Audio
  `ts`/`hls` with `aac` and Audio `mp3`/`http`; the mpv plugin builds the same player options for
  audio items; `isVideo = options.item.MediaType == 'Video'`; for audio it does not request the
  video OSD (`options.fullscreen && options.item.MediaType == 'Video'` guard). Whether
  `createMediaElement` creates a hidden embed for audio is not line-verified → `[INFERRED]` it
  still uses the libmpv embed without video output.
- The web client has a separate audio now-playing UI path (audio OSD) in its modules; the
  import map lists `playQueueManager`, `playbackManager`, `currentPlayer`, `mediaSession`, and
  the `videoosd.html` template includes audio-related elements (`audioIcon`, `lyricsSection`,
  `audioInfo` classes) reused for audio display (`[SRC-WEB]` `videoosd.html` class names).
- Play queue: `playQueueManager.js` manages the play queue; playback manager methods:
  `queue`, `queueNext`, `nextTrack`, `previousTrack`, `getPlaylist`, `getCurrentPlaylistIndex`,
  `movePlaylistItem`, `removeFromPlaylist`, `setCurrentPlaylistItem`, `getCurrentPlaylistLength`.
- Queue events seen in `playbackmanager.js`: `playqueuestart`, `playbackstart`, `playbackstop`,
  `pause`, `unpause`, `seek`, `timeupdate`, `volumechange`, `repeatmodechange`,
  `shufflechange`, `sleeptimerchange`, track changes via `subtitletrackchange` (video) and
  playlist change events (`playlistitemchange`? not verified).
- Shuffle/repeat: `toggleShuffle`, `setShuffle`, `getShuffle`, `toggleRepeatMode`,
  `setRepeatMode("RepeatNone"|"RepeatOne"|"RepeatAll")`, `getRepeatMode`; remote/in-app commands
  `repeatnone`, `repeatall`, `repeatone` map to `setRepeatMode`.
- Audio stream URL: `getAudioStreamUrl(...)` → `Audio/{itemId}/universal` (used for universal
  audio streaming with transcoding parameters); direct playback of audio items uses the
  `PlaybackInfo`/`MediaSources` path like video.
- Sleep timer: `setSleepTimer`, `getSleepTimerMode`, `getSleepTimerEndTime`, `onSleepTimerFired`;
  playback manager checks `PlayState.SleepTimerMode/EndTime` in progress handling.
- Playback continues while navigating in the SPA; the Electron shell keeps the window open and
  `scripts/videohandler.js` posts `electronapphost://audio-on` on `playbackstart` when
  `playbackManager.isPlayingAudio()` and `audio-off` on `playbackstop` (powerSaveBlocker
  `prevent-app-suspension`). `[SRC-ELEC]`

## 2. Visual structure `[INFERRED from module names/template classes]`

- Audio now-playing view: album art (Primary image), track title, artist/album lines, seek bar
  with elapsed/total time, transport (previous, play/pause, next), shuffle/repeat toggles,
  volume/mute, play queue list (reorder/remove), optional lyrics/visualizer area, favorite
  button.
- In the reference web app the video OSD template includes audio elements; the exact audio OSD
  layout is not captured here. The launcher already has a dedicated WPF audio player design
  (see below) which fulfills the same user needs.

## 3. States

- Playing / paused / stopped; buffering (`demuxer-cache-state` properties observed on libmpv);
  error (`onPlaybackError`); queue end (stop vs repeat).
- Shuffle on/off; repeat none/one/all; sleep timer active (web).
- Current track highlight in album/queue.
- Power-save active during audio playback (Electron).

## 4. Current launcher (baseline) and gaps

- **Existing:** `Views/AudioPlayerView.xaml(.cs)` — album artwork, track/artist/album, transport,
  seek, volume, queue, shuffle, repeat; `Views/MiniPlayerView.xaml(.cs)` remains visible while
  navigating and audio continues (`PlaybackPreferences.ContinueAudioWhileNavigating`,
  `ShowMiniPlayer`); `AudioPlayerViewModel` — queue, next/previous, shuffle/repeat cycling,
  independent artwork loading; settings persist shuffle/repeat/volume/mini-player
  (`Progess.md` G.3). `LibVlcEngine(audioOnly)` handles playback; session reporting via
  `PlaybackSessionManager`.
- **Gaps vs reference:** sleep timer; lyrics/visualizer (optional, out of scope); audio stream
  quality preference not consumed (`PreferredQuality`/`PreferDirectPlay` unused per `Progess.md`
  B); gapless/crossfade not mentioned; queue editing (reorder/remove/add next) not confirmed;
  instant mix/radio mode not implemented; `SetRepeatMode`/shuffle remote commands not handled.

## Implementation Blueprint for Emby External Launcher

- **Keep** `AudioPlayerViewModel`, `AudioPlayerView`, `MiniPlayerView`, `LibVlcEngine(audioOnly)`,
  `MainViewModel.PlayAudioQueueAsync`. Do not build a web-style OSD.
- **Add/enhance:**
  - Queue editing: `PlayNextCommand`, `AddToQueueCommand`, `RemoveFromQueueCommand`,
    `MoveQueueItemUp/Down`; bind in `AudioPlayerView` queue list; expose in item context menus
    (`Play Next`, `Add to Queue`).
  - Shuffle semantics: maintain original order list to restore when shuffle off; `RepeatMode`
    cycling None → All → One; ensure album/artist "Shuffle all" enables shuffle + queues all
    tracks (`AudioPlayerViewModel.OpenQueueAsync(tracks, startIndex, shuffle?)`).
  - Sleep timer optional (`DispatcherTimer` + `PlaybackPreferences`/session setting) — low
    priority.
  - Audio quality: when `PreferDirectPlay = false` or `PreferredQuality` set, pass transcode
    intent to `MediaSourceResolver` (it already supports `forceTranscode` and
    `PreferredQuality` values `"Auto"`, `"Transcode"`; wire settings).
  - Report audio playback via the same `PlaybackSessionManager` (already); ensure `PlayMethod`
    correct for transcoded audio.
- **API needs:** `GetItemsAsync` for album/artist track queues, `GetInstantMixAsync` for radio,
  `GetAudioStreamUrl` equivalent not needed (server `MediaSources` + `MediaSourceResolver`);
  search results audio action.
- **Settings dependencies:** `PlaybackPreferences.UseInternalAudioPlayer`, `DefaultVolume`,
  `Shuffle`, `Repeat`, `ContinueAudioWhileNavigating`, `ShowMiniPlayer`, `InternalAudioLanguage`;
  `SubtitlePreferences` n/a.
- **Acceptance:** queue plays sequentially; next/previous wrap per repeat; shuffle on/off
  preserves set; mini-player visible across navigation when enabled; pause/seek/volume update
  engine and Emby progress; closing app reports stop; remote playstate commands work for audio;
  audio continues when switching pages; tests cover repeat/shuffle state machine.
