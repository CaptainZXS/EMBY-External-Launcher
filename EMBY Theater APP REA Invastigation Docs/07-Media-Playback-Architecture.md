# 07 — Media Playback Architecture

## 1. Summary of what actually exists

| Component | Exists? | Where | Status |
| --- | --- | --- | --- |
| Windows DirectShow playback / MadVR integration | **No implementation in the cloned repo** | Only `README.md` claim, `.gitignore` filter-zip paths, `TheaterServer.cs` log-filter string `directshowplayer/refresh` | `[UNVERIFIED]` — cannot be reproduced from source |
| libmpv playback plugin in Electron shell | **Yes** | `emby-theater-electron/plugins/libmpv.js` (1489 lines), `libmpv/index.cc` + `libmpv/{arm,arm64,ia32,x64}/mpv-*.node`, Windows `mpv-1.dll` in `emby-theater-windows/Emby.Theater/electronapp/libmpv/{ia32,x64}` | `[SRC-ELEC]` `[SRC-WIN]` |
| mpv settings pages | **Yes** | `plugins/mpvplayer/video.html|js`, `audio.html|js`, `strings/*.json`, registered as settings routes by `libmpv.js:59-92` | `[SRC-ELEC]` |
| Playback orchestration (item → PlaybackInfo → stream URL → player → progress reports) | **Yes, in hosted web frontend** | `modules/common/playback/playbackmanager.js`, `modules/playback/currentplayer.js`, `modules/videoosd/*`, `modules/emby-apiclient/apiclient.js` | `[SRC-WEB]` |
| Shell integration for video/audio | **Yes** | `scripts/videohandler.js`, `scripts/appclose.js`, `scripts/windowsync.js`, `main.js` apphost cases | `[SRC-ELEC]` |
| Current launcher playback | **Yes, different engine** | `LibVlcEngine` (LibVLCSharp 3.10.2 + LibVLC 3.0.24), `PlaybackSessionManager`, `MediaSourceResolver`, `PlaybackEngineRouter`, `AppPlaybackFacade`; external adapters `Players/*` | current repo |

**Conclusion:** for Emby External Launcher, the relevant verified reference behavior is the
web frontend's playback flow plus the libmpv plugin contract. DirectShow/MadVR claims must not
drive implementation decisions unless a private/older build is obtained.

## 2. Hosted web frontend playback pipeline (`[SRC-WEB]`)

### 2.1 PlaybackManager responsibilities

`modules/common/playback/playbackmanager.js` (112,931 bytes minified; method list extracted by
`prototype.<name> = function`):

- Playback initiation: `play`, `canPlay`, `getPlayerInfo`, `trySetActivePlayer`, `setActivePlayer`,
  `getTargets`, `getPlayers`, `getCurrentPlayer`, `setCurrentPlaylistItem`, `queue`, `queueNext`,
  `nextTrack`, `previousTrack`, `nextItem`, `instantMix`, `shuffle`.
- Sources and streams: `getPlaybackMediaSources`, `currentItem`, `currentMediaSource`,
  `playMethod`, `playSessionId`, `setAudioStreamIndex`, `setSubtitleStreamIndex`,
  `getAudioStreamIndex`, `getSubtitleStreamIndex`, `getSubtitleStream`, `getSubtitleUrl`,
  `getAudioStreamUrl`-adjacent methods, `audioTracks`, `subtitleTracks`, `isAudioStreamSupported`,
  `setMaxStreamingBitrate`, `getMaxStreamingBitrate`, `enableAutomaticBitrateDetection`,
  `triggerTranscodingFallback`, `getTranscodingFallbackOptions`, `canTriggerTranscodingFallback`,
  `reattachLocalVideo`.
- Transport: `playPause`, `pause`, `unpause`, `paused`, `stop`, `seek`, `seekRelative`,
  `seekPercent`, `fastForward`, `rewind`, `frameStepForward`, `frameStepBack`,
  `nextChapter`, `previousChapter`, `currentTime`, `duration`, `getBufferedRanges`,
  `getSeekableRanges`.
- Audio: `setVolume`, `getVolume`, `volumeUp`, `volumeDown`, `isMuted`, `setMute`, `toggleMute`.
- Display: `isFullscreen`, `toggleFullscreen`, `togglePictureInPicture`,
  `isPictureInPictureEnabled`, `toggleAspectRatio`, `setAspectRatio`, `getAspectRatio`,
  `getSupportedAspectRatios`, `customZoom`, `incrementCustomZoom`, `setBrightness`,
  `getBrightness`, `displayContent`.
- Playback mode: `setRepeatMode`, `getRepeatMode`, `toggleRepeatMode`, `toggleShuffle`,
  `setShuffle`, `getShuffle`, `setPlaybackRate`, `getPlaybackRate`, `setSubtitleOffset`,
  `getSubtitleOffset`, `incrementSubtitleOffset`, `getSubtitleEnableReason`,
  `setSleepTimer`, `getSleepTimerMode`, `getSleepTimerEndTime`, `onSleepTimerFired`.
- Session/remote: `getPlaybackStartTime`, `newAbortSignal`, `sendAbortSignal`,
  `getSupportedCommands`, `onControllingAppConnected`, `getPlayerState`, `onAppClose`,
  `beginPlayerUpdates`, `endPlayerUpdates`, `setDefaultPlayerActive`, `removeActivePlayer`,
  `removeActiveTarget`, `sendCommand`, `getPlaylist`, `isPlaying`, `isPlayingMediaType`,
  `isPlayingLocally`, `isPlayingVideo`, `isPlayingAudio`, `isBackgroundPlayback`,
  `isFullscreen`, `canQueue`, `canQueueMediaType`, `isPairing`, `channelUp`, `channelDown`.

Internal (non-prototype) functions found by search: `getPlaybackInfo`, `supportsDirectPlay`,
`getDeviceProfile`, `reportPlayback`, `startPlaybackProgressTimer`, `stopPlaybackProgressTimer`,
`sendProgressUpdate`, `onPlaybackStart`, `onPlaybackStop`, `onPlaybackPause`, `onPlaybackUnpause`,
`onPlaybackError`, `onPlaybackErrorFromPlayer`, `onPlaybackVolumeChange`, `onPlaybackChanging`.

### 2.2 Playback info and source selection

- `getPlaybackInfo(...)` builds the `POST Items/{itemId}/PlaybackInfo` request with a device
  profile, `MaxStreamingBitrate`, `EnableDirectPlay`/`EnableDirectStream`/
  `AllowVideoStreamCopy`/`AllowAudioStreamCopy`, `MediaSourceId`, `AudioStreamIndex`,
  `SubtitleStreamIndex`, `StartPositionTicks`/session fields (`getPlaybackInfo` in
  `playbackmanager.js`; methods wrap `apiClient.getPlaybackInfo`).
- `supportsDirectPlay(apiClient, item, mediaSource, signal)` returns true for local items and for
  sources with `SupportsDirectPlay` (or folder-rip containers `bluray`/`dvd`) when protocol is
  `Http` etc.; remote sources on remote connections disabled (function excerpt).
- Playback source resolution uses the server-returned `MediaSources`, including
  `DirectStreamUrl`/`TranscodingUrl` and `MediaStreams`; stream URL selection is done in
  playbackmanager/stream builder. Exact stream-URL builder functions were not fully read (large
  minified file); treat URL construction details as `[INFERRED]` beyond endpoint evidence.
- The mpv plugin's `getDeviceProfile` (lines 206-300+) advertises very high bitrate limits
  (`MaxStreamingBitrate` / `MaxStaticBitrate` = 200,000,000, `MusicStreamingTranscodingBitrate`
  = 192,000), universal DirectPlay profiles for `Video` and `Audio` (container left null),
  transcoding profiles: Video `ts` / `hls` with `h264,mpeg2video,hevc` and `ac3,mp3,aac`
  (max 6 audio channels, 3 s segments, vtt subtitles), Audio `ts`/`hls` `aac` and `mp3`/`http`,
  plus `ContainerProfiles`/`CodecProfiles` (details beyond excerpt not verified). This is the
  device capability declaration libmpv makes to Emby Server.

### 2.3 Playback lifecycle

1. Page/controller calls `playbackManager.play({ items: [...], startPositionTicks,
   mediaSourceId, audioStreamIndex, subtitleStreamIndex, ... })`.
2. PlaybackManager selects/creates a player from registered `mediaplayer` plugins
   (`libmpv` has `type:'mediaplayer'`, `id:'libmpvmediaplayer'`, `priority:-2`,
   `canPlayMediaType('video'|'audio') === true`), asks the API client for playback info,
   picks a media source/stream URL, and calls `player.play(options)`.
3. On successful start, events are raised in this order (seen in `playbackmanager.js` around
   `onPlaybackStart`): `playqueuestart`, player `playbackstart`, manager `playbackstart`;
   then `startPlaybackProgressTimer(player)` and the first `reportPlayback(self, ..., 'reportPlaybackStart')`.
4. Progress is reported periodically through `reportPlayback(..., 'reportPlaybackProgress', eventName)`
   with events such as `timeupdate`, `pause`, `unpause`, `volumechange`, `repeatmodechange`,
   `subtitletrackchange`, `shufflechange`, `sleeptimerchange` (seen in `sendProgressUpdate` /
   `onPlayback*` handlers). `apiClient.reportPlaybackProgress` drops `timeupdate` reports unless
   ≥ 10 s since last report and position changed by ≥ 5 s worth of ticks (`1e4` ms loop logic
   in `apiclient.js:91419` excerpt); non-`timeupdate` events (pause/unpause/etc.) report
   immediately and reset throttling.
5. Stop/pause/error: `pause`/`unpause` send progress with `EventName:"pause"|"unpause"` and
   raise events; `onPlaybackStop` clears stream info, sets `State.PlayState.PositionTicks`,
   raises `playbackstop` for manager and player, and reports stop (includes playlist info when
   applicable). `onPlaybackError` handles player errors and triggers transcoding fallback when
   possible (`canTriggerTranscodingFallback` / `triggerTranscodingFallback`).
6. `apiClient.reportPlaybackStopped` posts `Sessions/Playing/Stopped`; `reportPlaybackStart`
   posts `Sessions/Playing` and calls `ensureWebSocket()` so remote control commands work.

### 2.4 Video OSD

`videoosd/videoosd.html` (17.8 KB) and `videoosd/videoosd.js` (111.6 KB) implement the
in-player overlay page. Verified class names in the static template include transport buttons
(`btnPreviousTrack`, `btnNextTrack`, `btnRewind`, `btnOsdFastForward`,
`videoOsdBottom-center-controls-btnPause`, `btnVideoOsd-stop`), audio/subtitle/chapter selectors
(`btnAudio`, `btnSubtitles`, `btnChapters`), queue/shuffle/repeat/speed controls
(`btnPlayQueue`, `btnOsdShuffle`, `btnOsdRepeatMode`, `btnPlaybackSpeed`), mute/volume
(`btnMute`, `osdVolumeDisplayIcon`, `sliderContainer`), and `upNextContainer` for next-episode
prompt. The OSD is a routed page `contentPath:"/videoosd/videoosd.html"`, `type:"video-osd"`.
`[SRC-WEB]`

### 2.5 Audio player

Audio playback is handled by the same `playbackmanager.js` and the same `libmpv` player
(`canPlayMediaType('audio') === true`; `getDeviceProfile` includes Audio direct-play profile,
Audio `ts` HLS transcode, `mp3` HTTP transcode via profile). The web app also has
`nowplaying`/audio UI modules (not fully inspected) and `audio.html` in the mpv plugin is a
settings page, not the player. `currentplayer.js` tracks the current player instance. The shell
`scripts/videohandler.js` sends `electronapphost://audio-on` on playbackstart for audio and
`audio-off` on playbackstop (powerSaveBlocker `prevent-app-suspension`). `[SRC-ELEC]` `[SRC-WEB]`

## 3. Electron mpv player plugin contract (`plugins/libmpv.js`, `[SRC-ELEC]`)

| Aspect | Verified detail |
| --- | --- |
| Identity | `self.name='libmpv'`, `self.type='mediaplayer'`, `self.id='libmpvmediaplayer'`, `self.priority=-2` |
| Settings routes | `mpvplayer/audio.html` (title Audio, category Playback, icon `audiotrack`) and `mpvplayer/video.html` (title Video, icon `tv`) |
| Supported media | `canPlayMediaType(mediaType)` true for `'video'` and `'audio'` (case-insensitive) |
| Embedding | creates `<embed type="application/x-mpvjs">` in an overlay dialog appended as first body child (or uses native window id `mpv-vo` on Windows); `window.PlayerWindowId` comes from Electron main `getNativeWindowHandle` |
| Native binding | `libmpv/index.cc` (12.8 KB C++), `binding.gyp`; Chromium pepper plugin registered in `main.js` via `app.commandLine.appendSwitch('register-pepper-plugins', mpv-<platform>-<arch>.node;application/x-mpvjs)` |
| Observed mpv properties | `pause`, `time-pos`, `duration`, `volume`, `mute`, `eof-reached`, `demuxer-cache-state`, `demuxer-cache-time`, `estimated-vf-fps`, `sub-delay`, `speed`, `core-idle` (observed in `createMediaElement`) |
| Message events | `ready`, `property_change` with cases `time-pos`, `pause`, `duration`, `volume`, `mute`, `eof-reached`, `demuxer-cache-state`, `demuxer-cache-time`, `estimated-vf-fps`, `sub-delay`, `speed`, `core-idle`; converts seconds to .NET-style ticks (`val * 10,000,000`) for time updates and duration |
| Playback start | `self.play(options)` (line ~476): optionally `embyRouter.showVideoOsd()` when fullscreen video; `displaySync()`; `createMediaElement(options)`; `playInternal(options)`; resolves on `core-playing` event |
| `playInternal` | Resolves External subtitle streams via `getTextTrackUrl(track, serverId)` → `playbackManager.getSubtitleUrl`; builds `playerOptions` from `appSettings` keys; `sendCommand(['loadfile', url])`; sets default audio stream when `playMethod != 'Transcode'`; sets default subtitle index (or -1); `setProperty({ start: floor(startPositionTicks/10^7), pause: false })` |
| appSettings keys used | `mpv-vo`, `mpv-hwdec`, `mpv-outputlevels`, `mpv-displaysync`, `mpv-displaysync_override`, `mpv-videosyncmode`, `mpv-deinterlace`, `mpv-audiodelay`, `mpv-audiodelay2325`, `mpv-interpolation`, `mpv-openglhq`, `mpv-speakerlayout`, `mpv-drc`, `mpv-exclusiveAudio`, `mpv-audiospdif`, `mpv-upmixaudiofor`, `mpv-volume` |
| Transport | `currentTime(val)` seek absolute (`seek <sec> absolute exact`), triggers `seek` event; `seekRelative(offsetMs)` relative; `duration()` from `playerState.durationTicks/10000` or cached; `stop(destroyPlayer)` sends `stop` or destroys; `playPause()` `cycle pause`; `pause()`/`unpause()` set `pause`; `volume`/`volumeUp/Down`; `setMute` |
| Tracks | `setSubtitleStreamIndex(index)`, `setAudioStreamIndex(index)`, `canSetAudioStreamIndex()` true |
| Supported features (plugin `supports`) | `SetAspectRatio`, `SetPlaybackRate`, `SetSubtitleOffset` |
| Aspect ratios | `auto`, `cover`, `fill`; `setAspectRatio` sets mpv properties `video-unscaled`, `video-aspect`, `panscan` |
| Buffered/seekable | from `demuxer-cache-state` `seekable-ranges`, converted to ticks (details around line 821-845) |
| Stops/destroys | `_onStopped`, `destroyInternal`; events `pause`/`unpause`/`seek`/`playbackstart` etc. forwarded to playbackManager |

### mpv settings pages (verified fields and appSettings keys)

`plugins/mpvplayer/video.html` + `video.js`:

| UI control | Setting key | Options / defaults |
| --- | --- | --- |
| Video output select (`selectVideoOut`) | `mpv-vo` | empty=Auto, `libmpv`, `gpu`, `gpu-next` |
| Hardware acceleration mode (`selectHwaMode`) | `mpv-hwdec` | empty=Auto, `auto-copy` (Auto copy back), `no` (None), `cuda-copy`, `d3d11va`, `d3d11va-copy`, `nvdec-copy`, `unset` |
| Output range (`selectNominalRange`) | `mpv-outputlevels` | empty=Auto, `full` PC 0–255, `limited` Video 16–235 |
| Deinterlace (`selectDeinterlace`) | `mpv-deinterlace` | empty=Auto, `yes`, `no` |
| Default audio delay (`txtDefaultAudioDelay`) | `mpv-audiodelay` | numeric ms, default `0` |
| Audio delay 23–25 fps (`txtAudioDelay2325`) | `mpv-audiodelay2325` | numeric ms, default `0` |
| Display refresh-rate switching (`chkRefreshRateMode`) | `mpv-displaysync` | checkbox, default unchecked |
| Preferred refresh rates (`txtUserRefreshRate`) | `mpv-displaysync_override` | text e.g. `50;60;23` |
| Video display sync (`selectVideoSync`) | `mpv-videosyncmode` | empty=Auto, `display-resample`, `display-vdrop` |
| OpenGL high quality (`chkOpenglhq`) | `mpv-openglhq` | checkbox (requires high-end system) |
| Interpolation (`chkInterpolation`) | `mpv-interpolation` | checkbox (judder reduction) |

`plugins/mpvplayer/audio.html` + `audio.js`:

| UI control | Setting key | Options / defaults |
| --- | --- | --- |
| Speaker layout (`selectSpeakerLayout`) | `mpv-speakerlayout` | empty=Auto, `stereo`, `5.1`, `7.1` |
| Audio passthrough (`chkSpdif`, multi) | `mpv-audiospdif` (comma list) | `ac3`, `eac3`, `dts`, `dts-hd`, `truehd` |
| Dynamic range compression (`selectDrc`) | `mpv-drc` | empty=None, `10`..`100` (10% steps) |
| Exclusive audio mode (`chkExclusiveMode`) | `mpv-exclusiveAudio` | checkbox |
| Upmix audio for (`chkUpmixAudioFor`, multi) | `mpv-upmixaudiofor` (comma list) | `music` |

Controllers save on `onPause` and render on `onResume` when `options.refresh`. Strings in
`plugins/mpvplayer/strings/en-US.json` (labels/help text). `[SRC-ELEC]`

## 4. Shell-level playback hooks (`[SRC-ELEC]`)

- `scripts/videohandler.js`: subscribes to `playbackManager` events:
  - `playbackstart` → if `isPlayingVideo()` POST `electronapphost://video-on` (powerSaveBlocker
    `prevent-display-sleep`); if `isPlayingAudio()` POST `electronapphost://audio-on`
    (`prevent-app-suspension`);
  - `playbackstop` → `video-off` / `audio-off` stop the blocker;
  - sends `electronapphost://loaded` once at script load (handshake).
- `scripts/appclose.js`: defines `window.AppCloseHelper.onClosing()` → overrides
  `history.back` (prevent backwards navigation from stopping video) and calls
  `playbackManager.onAppClose()`. This is the reference behavior for "app close during
  playback"; the launcher's `MainWindow` closing should stop playback and report Emby
  `PlaybackStop` cleanly instead.
- `scripts/windowsync.js`: Windows-specific sync script (589 bytes; not fully inspected —
  `[UNVERIFIED]` detail).
- Electron's `onAppCommand` + `cec/command-map.js` map media keys/remote keys to playback
  commands; see `Pages/Playback/Playback-Controls.md`.
- Window state fullscreen handling: `fullscreenmanager.js` maps fullscreen requests to window
  state `Maximized` (which `main.js` translates to `Fullscreen`); the video OSD/player uses this.

## 5. What the current launcher does (baseline for migration)

From `Progess.md` and source:

- **Unified playback architecture** (`Services/PlaybackModels.cs`, `MediaSourceResolver.cs`,
  `PlaybackSessionManager.cs`, `PlaybackManager.cs`): resolves an item's `MediaSources` into a
  `PlaybackSource` (direct stream or transcode), exposes tracks, and reports Emby lifecycle.
- **Internal engine:** `App/Services/Internal/LibVlcEngine.cs` using LibVLCSharp 3.10.2 with
  `VideoLAN.LibVLC.Windows` 3.0.24; `VideoPlayerView`, `AudioPlayerView`, `MiniPlayerView` and
  `PlaybackEngineRouter`/`AppPlaybackFacade` ensure one active engine and rebinding per profile.
- **Reporting:** `PlaybackSessionManager` serializes start/progress/pause/stop via generated
  `PlaystateServiceApi` (`PostSessionsPlaying`, `PostSessionsPlayingProgress`,
  `PostSessionsPlayingStopped`), throttles progress, reports stop once.
- **Remote commands:** `PlaybackManager.WsOnCommandReceived` handles WebSocket `Play`/`Playstate`/
  `GeneralCommand` (with start position, media source, audio/subtitle indices per `Progess.md`).
- **External adapters:** `Players/MpcHcAdapter`, `VlcAdapter`, `MpvAdapter`, `CustomPlayerAdapter`,
  `ProcessPlayerBase`, `PlayerFactory`; resolution in `MediaResolver` (local file / UNC /
  HTTP direct). Known gaps listed in `Progess.md` B (CanControlPlayback ignored for HTTP, VLC
  false stop/mute, mpv IPC reconnect, custom launch-only).
- **Media URL builders** in `EmbyApiClient`: `GetDirectStreamUrl` → `Items/{id}/file?api_key=...`,
  `GetTranscodeUrl` → `Items/{id}/Stream.mkv?...VideoCodec=h264&AudioCodec=aac,mp3...`,
  `GetSubtitleUrl` → `Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/Stream.{ext}?api_key=...`.

## 6. Differences and gaps to close

| Area | Reference (web + libmpv) | Current launcher | Action |
| --- | --- | --- | --- |
| Device profile | libmpv advertises universal DirectPlay + HLS/TS transcode profile; playbackmanager sends `PlaybackInfo` POST | `GetPlaybackInfo` via generated `ItemsServiceApi`? (launcher relies on item `MediaSources` from `GetItemAsync` and server `DirectStreamUrl`/`TranscodingUrl`; see `MediaSourceResolver`) | Verify `MediaSourceResolver` calls PlaybackInfo where needed; confirm `PlayMethod` reported accurately (`Progess.md` notes transcode reported as DirectStream in older code; fixed in current per G.1 — verify) |
| Player capabilities | `SetAspectRatio`, `SetPlaybackRate`, `SetSubtitleOffset`; auto/cover/fill | LibVLC engine; aspect presets and hardware decoding selection not manually exercised (`Progess.md` C) | Add aspect ratio presets and playback rate; verify in GUI |
| Audio player | same playback manager + libmpv; queue, shuffle/repeat etc. | `AudioPlayerViewModel` queue/shuffle/repeat/mini-player | Keep; align shuffle/repeat cycling with web behavior (`repeatnone/all/one` commands) |
| Player controls info | OSD with `upNextContainer` (next episode prompt), chapters, queue, speed | Video player has controls, no chapters/Up Next | Add Up Next, chapters if server provides; playback info panel |
| Remote control commands | WebSocket `Play`, `Playstate`, `GeneralCommand`, sessions capabilities | `WsOnCommandReceived` handles many; `repeat/shuffle/rate/next/previous` missing (Progess B) | Add commands; advertise capabilities |
| Fullscreen | Electron window state Fullscreen/Maximized | WPF window fullscreen implemented; "true fullscreen" not verified per `Progess.md` E.5 | Verify on real display |
| macOS/Linux/RPi | Electron supports via is-linux/detect-rpi; out of scope | Windows-only WPF | Out of scope |
| DirectShow/MadVR | no source | N/A | Ignore; do not claim parity |
| mpv config parity | many mpv-specific options (vo, hwdec, video-sync, interpolation, audio passthrough/exclusive, speaker layout, DRC) | LibVLC engine exposes fewer knobs; settings exist for hardware accel only | Map only user-relevant prefs (hardware accel, passthrough not in LibVLC easy API); document unsupported ones honestly |

## 7. Implementation Blueprint for Emby External Launcher

- **Keep LibVLC as the internal engine** (`App/Services/Internal/LibVlcEngine.cs`); do not add
  mpv/Electron. Add to `PlaybackModels`/`IPlaybackEngine` only capabilities LibVLC can honor.
- **Playback start path:** `MainViewModel.PlayVideoAsync/PlayItemAsync/PlayAudioQueueAsync` →
  `PlaybackManager.StartWithOptionsAsync` → `MediaSourceResolver.ResolveAsync` → `LibVlcEngine`.
  Add a `PlaybackInfo` step in `MediaSourceResolver` (POST `Items/{id}/PlaybackInfo` with a
  `DeviceProfile` advertising LibVLC codecs and direct-play/stream abilities) when the item's
  `MediaSources` lack `DirectStreamUrl`/`TranscodingUrl`; cache resolved source per item/version.
  Preserve the fallbacks already used.
- **Local-file playback:** on the same machine as the server, if the item path is reachable after
  path mapping (`MediaResolver`), LibVLC can open the local file (DirectPlay) rather than HTTP
  stream; otherwise use server-provided URL. Keep this decision in `MediaSourceResolver`.
- **Progress reports:** keep `PlaybackSessionManager` as the single owner; ensure pause/unpause
  send immediate progress events (matching web `EventName:"pause"/"unpause"`) and timeupdate
  throttle ~10 s; ensure `PlaySessionId` from `PlaybackInfo` is used in start/progress/stop.
- **Remote commands:** extend `WsOnCommandReceived` for `PlaystateCommand` variants
  `NextTrack`/`PreviousTrack`/`Seek`/`Rewind`/`FastForward`/`Stop`, `GeneralCommand`
  `SetVolume`/`Mute`/`Unmute`/`VolumeUp`/`VolumeDown`/`SetRepeatMode`/`SetShuffleQueue` etc. as
  supported by generated models; advertise `SupportedCommands` in session capabilities if the
  official client exposes it (verify generated `SessionsServiceApi.PostSessionsCapabilities`).
- **Player UI:** add Up Next prompt (from next episode/last played), chapter list if
  `Chapters` exist on item, playback speed (0.5–2× if LibVLC supports), aspect presets
  (`auto`/`cover`/`fill` mapped to LibVLC crop/aspect), subtitle offset (LibVLC delay).
- **Audio UI:** keep queue with shuffle/repeat; ensure shuffle/repeat persist via
  `PlaybackPreferences` and mirror web `repeatnone/all/one` semantics.
- **Tests:** existing `EMBY_TEST_INTERNAL_PLAYBACK=1` live check; add unit tests for PlaybackInfo
  request body/profile, subtitle URL building, progress event naming, remote command handling,
  and stop-once behavior. GUI control clicking still needs manual verification (`Progess.md` G.6).
