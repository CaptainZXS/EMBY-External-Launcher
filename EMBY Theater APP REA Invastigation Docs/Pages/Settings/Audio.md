# Settings — Audio

Audio options exist in four distinct places in the reference. Do not confuse them:

1. **mpv player plugin audio settings** — `/mpvplayer/audio.html` registered by
   `plugins/libmpv.js` `getRoutes` (`title:"Audio"`, `category:"Playback"`, icon `audiotrack`,
   `settingsTheme:true`); implemented by `plugins/mpvplayer/audio.html` + `audio.js` and applied to
   libmpv via `appSettings` keys. Electron-specific. `[SRC-ELEC]`
2. **mpv player plugin video settings** — `/mpvplayer/video.html` (video output, hwdec, output
   range, deinterlace, audio delay, display sync, interpolation, OpenGL HQ). `[SRC-ELEC]`
3. **App Playback settings (device)** — `/settings/appplayback.html` (streaming quality by
   network, background playback, ReplayGain, audio conversion options, cinema mode, resolution/
   refresh switching, external player flag, etc.) — app/device settings for the hosted web client.
   `[SRC-WEB]`
4. **User Playback settings** — `/settings/playback.html` audio language/preferred track/remember
   track selections — see [Playback](Playback.md). `[SRC-WEB]`

## 1. mpv audio settings (verified controls and appSettings keys)

Source: `plugins/mpvplayer/audio.html`, `audio.js`, `strings/en-US.json`. Saved on page pause via
`appSettings.set`, rendered on resume when `options.refresh`.

| Control (label key) | `appSettings` key | Options / default |
| --- | --- | --- |
| Speaker layout (`LabelSpeakerLayout`) | `mpv-speakerlayout` | empty = Auto, `stereo`, `5.1`, `7.1` |
| Audio passthrough for (`LabelEnableAudioPassthroughFor`, multi-checkbox `.chkSpdif`) | `mpv-audiospdif` (comma-joined values) | `ac3`, `eac3`, `dts`, `dts-hd`, `truehd` |
| Dynamic range compression (`LabelDynamicRangeCompression`, `selectDrc`) | `mpv-drc` | empty = None, `10`..`100` in 10% steps |
| Exclusive audio mode (`EnableExclusiveAudioMode`) | `mpv-exclusiveAudio` (boolean) | on/off; help: system is locked out, only Emby outputs audio |
| Upmix audio channels for (`LabelUpmixAudioFor`, `.chkUpmixAudioFor`) | `mpv-upmixaudiofor` (comma list) | `music`; help: utilize all speaker channels |

Help strings: `EnableExclusiveAudioModeHelp`, `LabelUpmixAudioForHelp`; `en-US.json` has full
text (see `live-evidence/.../emby-theater-electron` is source path
`EMBY Theater GIT Clonned/emby-theater-electron/plugins/mpvplayer/strings/en-US.json`).

Related mpv **video** page keys that affect audio: `mpv-audiodelay` (default audio delay, ms,
default `0`) and `mpv-audiodelay2325` (delay for 23–25 fps, ms, default `0`), applied in
`libmpv.js` via `audioDelay()` in `playerOptions`. Also `mpv-hwdec`, `mpv-vo`,
`mpv-outputlevels`, `mpv-videosyncmode`, `mpv-displaysync`, `mpv-displaysync_override`,
`mpv-deinterlace`, `mpv-openglhq`, `mpv-interpolation`. `[SRC-ELEC]` `libmpv.js`

These settings are only used by the libmpv plugin's `playInternal` (`createMpvAudioOptions`,
`audioDelay`, etc.). They are **not** part of Emby External Launcher's LibVLC engine.

## 2. App Playback settings (audio-related controls in `appplayback.html`)

Labels extracted from `/settings/appplayback.html`: `Audio` section with
`LabelAudioInternetQuality` (`selectMusicInternetQuality`), `LabelCellularAudioQuality`/
`LabelInternetQuality` (`selectMusicCellularQuality`), ReplayGain:
`LabelReplayGainMode` (`selectReplayGainMode`: `None`, `Smart`, `Album`, `Track`);
`AudioGainDirectPlayOnly`; `ConvertUnsupportedAudio` + `ConvertUnsupportedAudioHelp`;
`DirectPlaySubtitles` + help; video quality selectors (`selectVideoInNetworkQuality`,
`selectVideoInternetQuality`, `selectVideoCellularQuality`, `selectChromecastVideoQuality`);
background playback (`selectBackgroundVideo`), cinema mode (`chkEnableCinemaMode`), resolution
switching (`chkEnableResolutionSwitch`), refresh-rate switching (`chkEnableRefreshRate`),
external player (`chkExternalVideoPlayer`), etc. `[SRC-WEB]`
Storage: app/device settings (client-side) via `appSettings`/playback settings builder (JS not
fully read; `settings/appplayback.js` 8,148 bytes downloaded). Quality options come from
`modules/common/qualityoptions.js`.

## 3. Current launcher (baseline)

Launcher audio settings live in `PlaybackPreferences` (`DefaultVolume`, `Shuffle`, `Repeat`,
`ContinueAudioWhileNavigating`, `ShowMiniPlayer`, `InternalAudioLanguage`,
`UseInternalAudioPlayer`, `PreferredQuality`, `PreferDirectPlay`, `AudioLanguage`) and in
`SettingsView` sections "Playback" (app/user) plus audio player UI. There is no separate
"Audio" settings section in `SettingsSections` (only `SettingsSections.PlaybackApp` and
`PlaybackUser`; see `SettingsViewModels.cs:10-34`). Per `Progess.md` B, `PreferredQuality`,
`PreferDirectPlay`, `AudioLanguage` are persisted but not consumed; `DefaultVolume`,
`Shuffle`, `Repeat`, `ShowMiniPlayer`, `ContinueAudioWhileNavigating`, `UseInternalAudioPlayer`
are applied per G.3/G.5.

## Implementation Blueprint for Emby External Launcher

- **Do not copy mpv audio settings.** LibVLC does not expose identical speaker layout/passthrough
  surfaces; mapping them would be misleading. Document in the Settings UI (help text) that
  advanced mpv audio options are not available; only the launcher's supported audio prefs are
  shown. If specific LibVLC options are verified later (e.g., audio output module), add them as
  new settings only with tests.
- **Wire existing audio prefs:**
  - `DefaultVolume` → set engine volume at player start (`LibVlcEngine` init) and persist changes;
  - `InternalAudioLanguage` (canonical; migrate `AudioLanguage` into it) → audio track
    auto-selection in `MediaSourceResolver`/`TrackSelector`;
  - `PreferredQuality` / `PreferDirectPlay` → pass to `MediaSourceResolver` as
    transcode/direct preference (e.g., `PreferDirectPlay=false` → `forceTranscode=true`; support
    quality values `Auto`, `Direct`, `Transcode`, or bitrate presets mapped in `GetTranscodeUrl`);
  - `UseInternalAudioPlayer=false` → external player path (existing).
- **Add user playback audio prefs from [Playback](Playback.md):** `PlayDefaultAudioTrack`,
  `RememberSelectedTracks`, `AutoPlayNextEpisode`, `ShowUpNextPreview`, etc. — those live in
  the Playback section, not a new Audio page.
- **Optional new "Audio" subsection in SettingsView:** only if needed to group
  `DefaultVolume`, `InternalAudioLanguage`, `PreferDirectPlay`, `PreferredQuality`,
  `UseInternalAudioPlayer`, shuffle/repeat defaults; keep within existing `SettingsSections`
  to avoid navigation churn, or add a new key with tests.
- **API/services:** no new API for audio prefs (local); server-side user preferences optional
  as in Playback.md. Audio quality conversions happen server-side via transcode URL parameters
  already in `EmbyApiClient.GetTranscodeUrl` (VideoCodec/AudioCodec/MaxWidth/VideoBitrate/
  AudioBitrate); extend `GetTranscodeUrl` to accept quality/bitrate parameters when wiring
  `PreferredQuality`.
- **Acceptance tests:** unit tests for audio track selection with language pref; default volume
  applied at engine start; `PreferDirectPlay=false` forces transcode URL selection (with a stub
  media source); existing audio playback test still passes; no mpv-specific settings shown as
  functional.
