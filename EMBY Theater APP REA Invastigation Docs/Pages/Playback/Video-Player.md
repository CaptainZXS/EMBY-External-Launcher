# Playback — Video Player

Evidence: `[SRC-WEB]` `videoosd/videoosd.html` (17,788 bytes; class names verified),
`videoosd/videoosd.js` (111,626 bytes; not fully read), `modules/common/playback/playbackmanager.js`,
`modules/common/inputmanager.js`, `apiclient.js`; `[SRC-ELEC]` `plugins/libmpv.js`,
`scripts/videohandler.js`, `scripts/appclose.js`, `fullscreenmanager.js`, `main.js`;
`[RUNTIME]` video playback not captured (authenticated/private media not used).

## 1. Visual structure (hosted web OSD)

- The video OSD is a routed page: `path:"/videoosd/videoosd.html"`, `controller:"videoosd/videoosd.js"`,
  `type:"video-osd"`, `contentPath`/template `videoosd.html`; it overlays the video surface
  inside the Electron window. `[SRC-WEB]` route object (`app.js`)
- OSD template classes verified in `videoosd.html`:
  - Container/top: `videoOsdBottom`, `videoOsdBottom-buttons`, `videoOsdBottom-buttons-topright`,
    `videoOsdBottom-maincontrols`, `videoOsdBottom-center-controls`,
    `videoOsdBottom-center-controls-button`, `videoOsdBottom-center-controls-btnPause`,
    `videoOsdBottom-contentbuttons`, `videoOsdBottom-tabs`, `videoOsdBottom-belowtransportbuttons`,
    `videoOsdBottom-hidden`, `osdContentSection`, `osdContentSectionToggleButton`,
    `osd-ff-animationtext`, `osd-rew-animationtext`, `osd-transport-animationtext`,
    `osdPosterContainer`, `upNextContainer`, `mediaInfoItems`, `lyricsSection`,
    `lyricsIcon` (some for lyrics/music visualizer).
  - Transport icons: `btnPreviousTrack`, `btnNextTrack`, `btnRewind`,
    `btnOsdFastForward`, `btnVideoOsd-stop`, `btnVideoOsd-stop-center`, `btnPlayNextFromUpNext`,
    `btnPlayNextFromUpNext-inner`/`-progress`/`-text`, `btnSkipChapter`, `skipChapterContainer`,
    `btnPreviousTrack`, `btnNextTrackTopRight`.
  - Feature toggles: `btnAudio`, `btnSubtitles`, `btnChapters`, `btnPlayQueue`,
    `btnOsdShuffle`, `btnOsdRepeatMode`, `btnPlaybackSpeed`, `btnRecord`, `btnMute`,
    `btnOsdMore`, `btnVideoOsdSettings`, `btnLyrics`, `btnHideUpNext`.
  - Overlays: `osdVolumeDisplayIcon`, `osdVolumeDisplayIcon-left/right`, `sliderContainer`,
    `brightnessSliderContainer`, `emby-slider-container-vertical`, `toggleButton`,
    `toggleButton-active`, `toggleButtonIcon-active`, `fieldItems`, `buttonItems`,
    `buttonIcon`.
- The OSD auto-hides when the pointer/keyboard is idle (CSS classes `hide-mouse-idle-tv`,
  `osdForceHide`, JS toggle classes; exact timers in `videoosd.js` not read → `[UNVERIFIED]`).
- Fullscreen: Electron `fullscreenmanager.js` maps fullscreen request to window state
  `Maximized`; `main.js` `setWindowState` maps `Maximized` → fullscreen. The web `inputmanager`
  command `togglefullscreen` calls `playbackManager.toggleFullscreen()`. `[SRC-ELEC]` `[SRC-WEB]`

## 2. Playback path in the reference

1. Page/card calls `playbackManager.play({items, startPositionTicks?, mediaSourceId?,
   audioStreamIndex?, subtitleStreamIndex?})`.
2. PlaybackManager picks a registered `mediaplayer` plugin; on Electron the libmpv plugin
   (`name:"libmpv"`, `type:"mediaplayer"`, `id:"libmpvmediaplayer"`, `priority:-2`) can play
   `video` and `audio`.
3. Playback info: `POST Items/{itemId}/PlaybackInfo` with `DeviceProfile` (mpv plugin's
   `getDeviceProfile` advertises universal DirectPlay + HLS/TS transcode profiles, high bitrate
   limits), then source selection (`supportsDirectPlay` etc.). Streaming URLs come from the
   server / stream builder.
4. `libmpv.play(options)`:
   - if `options.fullscreen && item.MediaType === 'Video'`: `await embyRouter.showVideoOsd()`;
   - `await displaySync()` (refresh-rate/display sync handling);
   - `await createMediaElement(options)`: creates dialog with `<embed type="application/x-mpvjs">`,
     observes properties: `pause`, `time-pos`, `duration`, `volume`, `mute`, `eof-reached`,
     `demuxer-cache-state`, `demuxer-cache-time`, `estimated-vf-fps`, `sub-delay`, `speed`,
     `core-idle`;
   - `playInternal(options)`:
     - resolves External subtitle `DeliveryUrl` via `getTextTrackUrl(track, item.ServerId)` →
       `playbackManager.getSubtitleUrl(subtitleStream, serverId)`;
     - builds `playerOptions` from `appSettings` (`mpv-volume`, `audio-display:"no"`,
       `wid: window.PlayerWindowId`, `keep-open:"yes"`, `speed:1`, `sub-delay:0`, plus
       `hwdec` from `mpv-hwdec` unless `"unset"`, `vo` from `mpv-vo` on win32,
       `video-output-levels` from `mpv-outputlevels`, `profile:'opengl-hq'` when `mpv-openglhq`,
       `video-sync` from `mpv-videosyncmode`, `interpolation:true` when `mpv-interpolation`,
       `fullscreen:true` when fullscreen video, `demuxer-readahead-secs:1800` when no runtime or
       recording, subtitle font/color/background from `userSettings.getSubtitleAppearanceSettings()`
       plus delay/interlace/CC/audio options);
     - `sendCommand(['loadfile', url])`;
     - if `mediaSource.DefaultAudioStreamIndex && playMethod != 'Transcode'` →
       `setAudioStream(default index)`;
     - default subtitle index → `mediaSource.DefaultSubtitleStreamIndex ?? -1`;
     - `setProperty({ start: floor(startPositionTicks/10_000_000), pause: false })`.
   - resolves on `core-playing` event; video dialog opacity depends on `mpv-vo` (hidden when
     using an external `vo` on Windows other than `libmpv`).
5. Playback events from mpv messages: `ready`, `property_change` → time/duration/pause/volume/
   mute/eof/reached/cache/fps/sub-delay/speed/core-idle handlers; `seek` events; `pause`/`unpause`
   events. Playback manager reports session start/progress/stop to Emby.
6. On app close: `AppCloseHelper.onClosing` → `playbackManager.onAppClose()` (and overrides
   `history.back` to avoid stopping video via back navigation). `[SRC-ELEC]` `scripts/appclose.js`.

## 3. States

| State | Reference behavior |
| --- | --- |
| Loading/buffering | OSD loading indicator; mpv `core-idle`/cache properties are observed (`demuxer-cache-state`, `demuxer-cache-time`); `demuxer-readahead-secs=1800` for unknown-duration/recording items |
| Playing | OSD visible on input then auto-hides; `core-playing` resolved on start |
| Paused | `pause` property change → `_onPlayPause(true)` emits `pause`; `playPause` cycles pause; OSD shows play icon (`videoOsdBottom-center-controls-btnPause` toggles) |
| Ended | `eof-reached` property → `_onStopped`; playback manager raises `playbackstop` and reports stop; `keep-open:"yes"` keeps last frame until closed/stopped |
| Error | PlaybackManager `onPlaybackError` raises error; `triggerTranscodingFallback`/`canTriggerTranscodingFallback` attempts fallback; OSD error message (`[INFERRED]` text rendering) |
| Fullscreen | Electron window state `Fullscreen`; `togglefullscreen` command |
| Stop | mpv `stop` command or destroy (`self.stop(destroyPlayer)`) → `_onStopped(true)` |
| App close | `playbackManager.onAppClose()` stops playback cleanly |

## 4. Current launcher (baseline) and gaps

- **Existing:** `VideoPlayerView.xaml(.cs)` — cinematic surface, auto-hiding controls, seek bar,
  current/total time, play/pause, stop, volume/mute, audio/subtitle selectors, fullscreen, back,
  playback info, error state (`Progess.md` G.2). Keyboard: Space, ←/→, ↑/↓, F, M, Escape; text
  inputs excluded. `VideoPlayerViewModel.OpenAsync(item, forceTranscode)` calls
  `_playback.StartWithOptionsAsync(...)`; status updates from `IPlaybackEngine.StatusChanged`.
- **Gaps vs reference:** no Up Next prompt; no chapters; no playback speed; no aspect ratio/zoom;
  no subtitle delay; no queue-next for episodes; subtitle appearance prefs not applied;
  hardware acceleration setting not verified; true fullscreen/GUI controls not manually verified;
  optional "Up Next" data source (`GetNextUp`/episodes) needed.

## Implementation Blueprint for Emby External Launcher

- **Keep** `VideoPlayerView`/`VideoPlayerViewModel`/`LibVlcEngine` architecture. Add to
  `IPlaybackEngine`/`PlaybackStatusSnapshot` any state LibVLC exposes (buffering %, chapters list,
  audio/video track lists, playback rate, subtitle delay, video size/aspect) guarded for external
  engines.
- **ViewModel features:**
  - `UpNext` (next episode title, thumbnail, countdown/Play Next) shown near end of episode;
    compute from series episode list (pre-fetch next episode on `OpenAsync` when `item.Type ==
    "Episode"` and `item.SeriesId` available) or from playback queue; commands `PlayNext`,
    `DismissUpNext`.
  - `Chapters` list from `item.Chapters`; click seeks to `StartPositionTicks`; next/prev chapter.
  - `PlaybackRate` (0.5–2.0, steps), `AspectRatioMode` (`Auto`, `Cover`, `Fill` mapped to
    LibVLC crop/aspect), `SubtitleDelayMs` (−10 s..+10 s steps) if LibVLC supports delay.
  - OSD info panel: media source (direct/transcode), container, resolution, video/audio codecs,
    bitrates, track list (existing selectors).
- **Input:** keep existing keys; add `]`/`[` or menu for playback speed; `A` cycle aspect; `C`
  chapters if desired; ensure focus is restored after hiding controls; don't hijack keys while
  text input focused (existing rule).
- **Error handling:** display `PlaybackManager.Message`/`EngineError` in player overlay with a
  Retry/Stop action; on transcode fallback attempt, notify the user of the switch.
- **Acceptance:** play/pause/seek/volume/track selection work with keyboard and mouse; stop
  reports Emby stop once and returns to previous page; EOF reports stop and shows Up Next;
  close app during playback reports stop (test stub/live read-only); aspect/speed/subtitle delay
  verified by manual checklist; fullscreen on real display verified.
