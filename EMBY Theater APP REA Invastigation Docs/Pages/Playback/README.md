# Playback — Overview

Reference playback is split across three layers (see `../../07-Media-Playback-Architecture.md` for
full detail and evidence):

| Layer | What it does | Evidence |
| --- | --- | --- |
| Hosted web frontend (`modules/common/playback/playbackmanager.js`, `modules/videoosd/videoosd.*`, `modules/currentplayer.js`, plugins) | Chooses player, negotiates playback info, resolves source/tracks, controls transport, reports sessions, drives OSD | `[SRC-WEB]` |
| Electron shell (`main.js`, `apphost.js`, `scripts/videohandler.js`, `scripts/appclose.js`, `plugins/libmpv.js`) | Hosts libmpv native plugin, power-save during playback, hardware/app commands, fullscreen/window state, appclose hook | `[SRC-ELEC]` `[SRC-WIN]` |
| Emby Server | Returns `PlaybackInfo`/`MediaSources`, streams media, records sessions/positions, sends remote control commands | `[SRC-API]` + API docs |

**Verified playback engine in the clones:** libmpv (`plugins/libmpv.js` + `libmpv/*.node` +
`mpv-1.dll`). **Not verified:** DirectShow/MadVR — the Windows repo's README claims them, but the
implementation is absent from the clone (only `.gitignore` entries under
`Emby.Theater.DirectShow/FilterZips/` and the log-filter string `directshowplayer/refresh`).
`[SRC-WIN]` `[UNVERIFIED]`

## Documents

- [Video Player](Video-Player.md) — OSD, libmpv video path, states
- [Audio Player](Audio-Player.md) — audio path, queue, now-playing
- [Playback Controls](Playback-Controls.md) — OSD controls, keyboard/remote/app-command mappings
- [Subtitles and Audio Tracks](Subtitles-and-Audio-Tracks.md) — track model, selection, styling, delay
- [Playback Session](Playback-Session.md) — session lifecycle, IDs, player plugins, WebSocket commands
- [Emby Progress Synchronization](Emby-Progress-Synchronization.md) — start/progress/stop reports and resume

## Current launcher playback (baseline; do not redesign yet)

Everything below already exists in `src/` (per `Progess.md` A.8, G.1–G.6):

- `EmbyLauncher.Core/Services/PlaybackModels.cs` — `PlaybackSource`, `PlaybackTrack`,
  `PlaybackStatusSnapshot`, `IPlaybackEngine`, session event args.
- `MediaSourceResolver` — item `MediaSources` → `PlaybackSource` (direct stream or transcode URL,
  track metadata; external subtitle URL; never assumes server paths).
- `PlaybackSessionManager` — start/progress/pause/seek/volume/stop reporting, throttled progress,
  serialized reports, stop at most once.
- `PlaybackManager` — engine selection (internal vs external), WebSocket command routing,
  `StartAsync`/`StartWithOptionsAsync`/`StopAsync`/`SeekAsync`/`SetPausedAsync`/`SetVolumeAsync`/
  `SelectAudioTrackAsync`/`SelectSubtitleTrackAsync`.
- `App/Services/Internal/LibVlcEngine.cs`, `PlaybackEngineRouter.cs`, `AppPlaybackFacade.cs` —
  single active LibVLC engine (LibVLCSharp 3.10.2 + VideoLAN.LibVLC.Windows 3.0.24).
- UI: `VideoPlayerView.xaml(.cs)` + `VideoPlayerViewModel`, `AudioPlayerView.xaml(.cs)` +
  `AudioPlayerViewModel`, `MiniPlayerView.xaml(.cs)`.
- External adapters: `Core/Players/*` (`MpcHcAdapter`, `VlcAdapter`, `MpvAdapter`,
  `CustomPlayerAdapter`) launched via `MediaResolver`.
- Verification: `Progess.md` G.6 — live internal stream opened, position advanced, Emby
  start/progress/stop verified; 125 tests pass with `EMBY_TEST_INTERNAL_PLAYBACK=1`. GUI clicking
  of player controls, aspect ratio presets and hardware decoding selection remain unverified.

## Implementation Blueprint for Emby External Launcher (all playback pages)

- **Do not** add Electron, mpv, DirectShow, or web OSD pages. Keep WPF + LibVLC.
- **Improve in place** following `../../Migration/Implementation-Roadmap.md` Phase 6/7:
  PlaybackInfo negotiation + DeviceProfile; aspect presets, speed, subtitle delay, chapters
  (where LibVLC supports), Up Next/queue, subtitle style application, and full remote command
  coverage. Use `IPlaybackEngine`/`PlaybackModels` seams so external adapters stay secondary.
- **Keep ownership rules** from `Planned Features/Instruction.md`: URL/auth decisions live in
  `MediaSourceResolver`; Emby lifecycle in `PlaybackSessionManager`; only one engine active via
  `PlaybackEngineRouter`/`AppPlaybackFacade`; views never compose URLs or call REST directly.
- **Acceptance:** existing 125-check suite stays green; new unit tests per feature; manual GUI
  checklist in `../../Migration/Acceptance-Tests.md` executed and recorded.
