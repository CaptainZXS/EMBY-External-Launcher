# Playback — Playback Controls

Evidence: `[SRC-WEB]` `modules/common/inputmanager.js` (full file read), `modules/input/keyboard.js`
(partial read), `videoosd/videoosd.html` class names, `modules/common/playback/playbackmanager.js`
methods; `[SRC-ELEC]` `main.js` `onAppCommand` mapping and `apphost.getKeyOptions`,
`cec/command-map.js` (exists; not read), `scripts/appclose.js`, `scripts/videohandler.js`;
`[SRC-WIN]` no playback UI. `[RUNTIME]` player controls not captured.

## 1. On-screen controls (OSD classes verified in `videoosd.html`)

| Control group | Elements/classes (verified names) | Behavior (from playback manager methods / `inputmanager`) |
| --- | --- | --- |
| Play/pause | `videoOsdBottom-center-controls-btnPause`, `videoOsdBottom-center-controls-button`, `videoOsdBottom-center-controls-button-icon` | Calls `playbackManager.playPause()`; icon switches with player state (`[INFERRED]` icon class toggling) |
| Stop | `btnVideoOsd-stop`, `btnVideoOsd-stop-center` | `playbackManager.stop()` |
| Previous/next | `btnPreviousTrack`, `btnNextTrack`, `btnNextTrackTopRight` | `playbackManager.previousTrack()` / `nextTrack()` |
| Rewind / fast-forward | `btnRewind`, `btnOsdFastForward`, `osd-ff-animationtext`, `osd-rew-animationtext` | `rewind()` / `fastForward()` (seek relative) |
| Skip chapter | `btnSkipChapter`, `skipChapterContainer` | `nextChapter()` / `previousChapter()` depending button state `[INFERRED]` |
| Seek | `sliderContainer`, playback progress slider (inside OSD) | `seek` / `seekPercent` |
| Mute/volume | `btnMute`, `btnMuteOSD-remotecontrol`, `osdVolumeDisplayIcon`, `osdVolumeDisplayIcon-left/right`, `sliderContainer`, `emby-slider-container-vertical` | `setMute`, `toggleMute`, `setVolume`, `volumeUp`/`volumeDown` |
| Audio track | `btnAudio` | `changeAudioStream()` / `setAudioStreamIndex()` |
| Subtitles | `btnSubtitles` | `changeSubtitleStream()` / `setSubtitleStreamIndex()` |
| Chapters | `btnChapters`, `chaptersIcon` | Opens chapter list; `nextChapter`/`previousChapter` |
| Queue | `btnPlayQueue` | Opens play queue |
| Shuffle/repeat | `btnOsdShuffle`, `btnOsdRepeatMode` | `toggleShuffle()`, `toggleRepeatMode()` / `setRepeatMode()` |
| Speed | `btnPlaybackSpeed` | `setPlaybackRate()` |
| Up Next | `upNextContainer`, `btnPlayNextFromUpNext(-inner/-progress/-text)`, `btnHideUpNext` | Plays next item / hides prompt |
| More/settings | `btnOsdMore(-title/-bottom)`, `btnVideoOsdSettings(-right/-transport)` | Opens more/settings menu |
| Brightness | `brightnessSliderContainer` | `setBrightness()`/`getBrightness()` |
| Record | `btnRecord` | Live TV record (`[INFERRED]`) |

Exact slider/click handlers live in `videoosd/videoosd.js` (not fully read) — behavior column
names the playbackManager methods those controls use.

## 2. Input commands (`inputmanager.js` `handleCommand`)

| Input command | Action |
| --- | --- |
| `play` | `playbackManager.unpause()` |
| `pause` | `playbackManager.pause()` |
| `playpause` | `playbackManager.playPause()` |
| `stop` | `playbackManager.stop()` (debounced: ignores repeats within 1 s) |
| `fastforward`, `rewind` | `fastForward()`, `rewind()` |
| `next`, `nexttrack`, `previous`, `previoustrack` | `nextTrack()`, `previousTrack()` |
| `nextchapter`, `previouschapter` | `nextChapter()`, `previousChapter()` |
| `togglemute`, `mute`, `unmute` | `toggleMute()`, `setMute(true/false)` |
| `volumeup`, `volumedown` | `volumeUp()`, `volumeDown()` |
| `changeaudiotrack` | `changeAudioStream()` |
| `changesubtitletrack` | `changeSubtitleStream()` |
| `changezoom` | `toggleAspectRatio()` |
| `togglefullscreen` | `toggleFullscreen()` |
| `channelup`, `channeldown` | Live TV channel change if current item is `TvChannel`, else channel change manager |
| `repeatnone`, `repeatall`, `repeatone` | `setRepeatMode("RepeatNone"|"RepeatAll"|"RepeatOne")` |
| `triggertranscodingfallback` | `triggerTranscodingFallback()` |
| `disabledisplaymirror`, `enabledisplaymirror`, `toggledisplaymirror` | `enableDisplayMirroring(false/true)`, `toggleDisplayMirroring()` |
| `togglestats` | handled by page/OSD (no global action) |
| `nowplaying` | `appRouter.showNowPlaying()` |
| `screensaver`, `refresh`, `save`, `changebrightness`, colour keys | no action in inputmanager |

## 3. Electron hardware/app commands (`main.js` `onAppCommand`)

Translations to input commands (verified `main.js:651-749`): `browser-backward→back`,
`browser-forward→forward`, `browser-stop→stop`, `browser-search`/`find→search`,
`browser-favorites→favorites`, `browser-home→home`, `browser-refresh→refresh`,
`volume-mute→togglemute`, `volume-down→volumedown`, `volume-up→volumeup`,
`media-nexttrack→next`, `media-previoustrack→previous`, `media-stop→stop`, `media-play→play`,
`media-pause→pause`, `media-record→record`, `media-fast-forward→fastforward`,
`media-rewind→rewind`, `media-play-pause→playpause`, `media-channel-up→channelup`,
`media-channel-down→channeldown`, `menu→menu`, `info→info`. Commands are executed in the page
via `require(['inputmanager'], im => im.trigger(cmd))`.

- `apphost.getKeyOptions()` keymaps: `back: [8 (Backspace), 27 (Esc)]`;
  `handleAltLeftBack:true`, `handleAltRightForward:true` (Chromium-level Alt+←/→ handling).
- `onAppCommand` also lists browser back/forward/refresh etc. Electron's `browser-backward`
  handling calls `sendCommand("back")`; `browser-refresh` → `refresh`.
- `apphost.js` exposes `setWindowState`, `getWindowState`, `exit`, `sleep`, `restart`, `shutdown`;
  `fullscreenmanager.js` bridges `requestFullscreen`/`exitFullscreen` to window state.
- CEC remote: `cec/command-map.js` maps HDMI-CEC button codes to these command names; exact
  mapping table not transcribed here (`cec/command-map.js` 7,619 bytes; not read line-by-line).

## 4. Current launcher controls (baseline)

- `VideoPlayerView`: auto-hiding controls with seek bar, current/total time, play/pause, stop,
  volume/mute, audio and subtitle selectors, fullscreen, back, playback info, error text
  (`Progess.md` G.2). Keyboard: **Space** (play/pause), **←/→** (seek), **↑/↓** (volume),
  **F** (fullscreen), **M** (mute), **Escape** (exit/back); text inputs excluded.
- `AudioPlayerView`: transport (previous/play-pause/next), seek, volume, shuffle, repeat, queue.
- `ShortcutService` handles configurable global shortcuts from `KeyboardSettings.Shortcuts`
  (`Space` Play/Pause currently skipped globally; `Alt+Left` Back; `Ctrl+F` focus search etc.).
- External adapters' controls depend on the player; MPC-HC web interface/VLC HTTP/mpv IPC.

## Implementation Blueprint for Emby External Launcher

- **Input routing:** centralize player commands in `VideoPlayerViewModel`/`AudioPlayerViewModel`
  and expose `ICommand`s; route window-level key bindings (`MainWindow`/views) to the active
  player only when a player is visible and no text box has focus (existing rule). Add:
  - `Next`/`Previous` (episodes/tracks), `NextChapter`/`PreviousChapter`, `PlaybackSpeed`
    up/down, `ToggleMute` (exists), `CycleAspectRatio`, `SubtitleDelay+/-`, `ShowUpNext`.
  - Avoid adding global multimedia-key hooks unless a real requirement; the reference's
    `onAppCommand` is Electron-only. If implemented for Windows, use `WM_APPCOMMAND` handling
    in `MainWindow` carefully (`[UNVERIFIED]` necessity).
- **OSD parity:** extend `VideoPlayerView.xaml` controls: chapters popup, speed popup, Up Next
  overlay, aspect menu, info panel, subtitles offset; keep auto-hide behavior and ensure controls
  remain keyboard reachable. Mirror `videoosd.html` class grouping as layout inspiration, not code.
- **State:** `PlaybackStatusSnapshot` should expose `IsBuffering`, `PlaybackRate`,
  `SubtitleDelayMs`, `AspectRatioMode`, `Chapters` (via `IPlaybackEngine`); commands call
  `PlaybackManager`/engine, never libVLC directly from views.
- **Remote command parity:** handle `PlaystateCommand` variants `Stop`, `Pause`, `Unpause`, `Seek`,
  `NextTrack`, `PreviousTrack`, `Rewind`, `FastForward` and `GeneralCommand` volume/mute/repeat
  variants in `PlaybackManager.WsOnCommandReceived` (see `Playback-Session.md`).
- **Acceptance tests:** unit tests for command routing (e.g., `Stop` debounce, mute toggle,
  repeat mode cycling), VM tests with fake `IPlaybackEngine` verifying each command calls the
  right engine method; manual checklist for mouse + keyboard on the real player.
