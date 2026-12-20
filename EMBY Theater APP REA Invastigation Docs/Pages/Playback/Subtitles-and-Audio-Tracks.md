# Playback — Subtitles and Audio Tracks

Evidence: `[SRC-ELEC]` `plugins/libmpv.js` (option building, track selection, subtitle appearance,
supported features), `plugins/mpvplayer/{video,audio}.html|js` (mpv audio settings),
`plugins/mpvplayer/strings/en-US.json`; `[SRC-WEB]` `playbackmanager.js` methods
(`setAudioStreamIndex`, `setSubtitleStreamIndex`, `getAudioStreamIndex`, `getSubtitleStreamIndex`,
`getSubtitleStream`, `getSubtitleUrl`, `audioTracks`, `subtitleTracks`, `changeAudioStream`,
`changeSubtitleStream`, `setSubtitleOffset`, `getSubtitleOffset`, `getSubtitleEnableReason`),
`inputmanager.js`, `videoosd.html` (`btnAudio`, `btnSubtitles`), `settings/subtitles.js|html`,
import map (`subtitleOffsetDialog`, `subtitleEditor`, `subtitleAppearanceHelper`, `mediaInfo`);
`[SRC-API]` `MediaStream`, `SubtitleDeliveryMethod`, `SubtitleProfile`, `SubtitleServiceApi`.

## 1. Stream model (`MediaStream`, `[SRC-API]`)

- `Index` (int; used by stream-selection APIs), `Type` (`Video`, `Audio`, `Subtitle`,
  `EmbeddedImage`, ... per `MediaStreamType.cs`), `Codec`, `Language`, `DisplayTitle`,
  `Title`, `IsDefault`, `IsForced`, `IsExternal`, `IsTextSubtitleStream` (derived/boolean),
  `DeliveryMethod` (`Encode`, `Embed`, `External`, `Hls`, `Drop` per
  `SubtitleDeliveryMethod.cs`), `DeliveryUrl`, `IsExternalUrl`, `SupportsExternalStream`,
  `Path`, `Width`/`Height`, `AverageFrameRate`, `BitRate`, `Channels`, `ChannelLayout`,
  `SampleRate`, `Profile`, `Level`, `PixelFormat`, `RefFrames`, `AspectRatio` etc.
- Each `MediaSourceInfo` has `DefaultAudioStreamIndex`, `DefaultSubtitleStreamIndex`,
  `MediaStreams[]`.
- Launcher's `PlaybackTrack` (`PlaybackModels.cs`) mirrors these fields (`Index`, `Kind`,
  `Codec`, `Language`, `DisplayTitle`, `IsDefault`, `IsExternal`, `Width`, `Height`,
  `FrameRate`, `BitRate`, `ExternalUrl`) and classifies tracks into `AudioTracks`,
  `SubtitleTracks`, `VideoTrack` in `MediaSourceResolver.ResolveAsync`.

## 2. Selecting tracks in the reference

### Video OSD
- `btnAudio` button → chooses audio stream; `btnSubtitles` → subtitle stream selection menu;
  `mediaInfo` module may show detailed stream info.
- Playback manager exposes `changeAudioStream()` / `changeSubtitleStream()` (cycles or opens
  menu) and `setAudioStreamIndex(index)` / `setSubtitleStreamIndex(index)`;
  `canSetSubtitleStreamIndex()`, `isAudioStreamSupported()`.

### libmpv plugin specifics (`[SRC-ELEC]` verified in `plugins/libmpv.js`)
- `self.setAudioStreamIndex(index)` → `setAudioStream(index)`;
  `self.setSubtitleStreamIndex(index)` → `setSubtitleStream(index)`;
  `self.canSetAudioStreamIndex()` returns `true`; plugin supports features list:
  `SetAspectRatio`, `SetPlaybackRate`, `SetSubtitleOffset`.
- During `playInternal`:
  - For each `MediaStream` of type `Subtitle` with `DeliveryMethod === 'External'`, sets
    `track.DeliveryUrl = getTextTrackUrl(track, item.ServerId)` (which calls
    `playbackManager.getSubtitleUrl(subtitleStream, serverId)` — external text subtitle URL).
  - Loads file (`sendCommand(['loadfile', url])`), then sets default audio stream if
    `DefaultAudioStreamIndex && playMethod != 'Transcode'`.
  - Sets default subtitle: `DefaultSubtitleStreamIndex ?? -1` (`setSubtitleStream(index)`).
- Subtitle appearance from `userSettings.getSubtitleAppearanceSettings()` mapped to mpv:
  - `textSize`: `smaller` → `sub-font-size 35`, `small` → 45, `large` → 65, `larger` → 75,
    `extralarge` → 85 (no `textSize` → no `sub-font-size` set);
  - `textBackground` → `sub-back-color` as `r/g/b/a` via `hexToRgbA(hex, backgroundOpacity or 1)`;
  - `textColor` starting with `#` → `sub-color`;
  - `sub-delay` initial `0`; property `sub-delay` changes update subtitle offset
    (`_onSubtitleOffsetUpdate`), `self.setSubtitleOffset` supported via `SetSubtitleOffset`.
- Subtitle appearance settings are user settings (web settings `settings/subtitles.html`
  uses `subtitleAppearanceEditor`; stores via `userSettings` APIs) — exact storage keys
  `[UNVERIFIED]` in fetched excerpts.
- Subtitle mode options verified in `settings/subtitles.js` (server ≥ 4.8.0.67 adds
  HearingImpaired):
  - `Default` ("DefaultSubtitlesHelp"), `Smart` ("SmartSubtitlesHelp"), `OnlyForced`
    ("OnlyForcedSubtitlesHelp"), `HearingImpaired` ("AutoSelectHearingImpairedHelp"),
    `Always` ("AlwaysPlaySubtitlesHelp"), `None` ("NoSubtitlesHelp").
- Clear saved track selections: `btnClearTrackSelections` with `data-mode`, confirm dialog
  `QuestionClearSavedTracks`, calls `apiClient.clearUserTrackSelections(userId, mode)` (JS method
  name observed; endpoint is `/Users/{userId}/TrackSelections/{tracktype}/Delete` style — exact
  literal not captured → `[UNVERIFIED]`; C# `UserServiceApi.DeleteUsersByIdTrackselectionsByTracktype`).
- Subtitle offset dialog module exists (`subtitleOffsetDialog` in import map); commands/methods
  `setSubtitleOffset`, `incrementSubtitleOffset`, `getSubtitleOffset`, `getSubtitleEnableReason`.

### Audio tracks vs video
- Audio items have no subtitle selection UI in the audio player; `audioTracks` returns the audio
  streams of the current source. Audio downmix/passthrough handled in mpv plugin audio settings
  (`mpv-audiospdif`, `mpv-upmixaudiofor`, `mpv-audio...`; see `../Settings/Audio.md`).
- Track choice persistence: Emby server can remember per-user track selections
  (`TrackSelections` endpoint in C# `UserServiceApi`), and the web settings page can clear them.

## 3. Current launcher (baseline) and gaps

- **Existing:** `PlaybackSource.AudioTracks`/`SubtitleTracks`/`VideoTrack` from
  `MediaSourceResolver` (resolves server `MediaSources`/`MediaStreams`, external subtitle URL
  built by `GetSubtitleUrl`); `VideoPlayerViewModel` exposes `AudioTracks`/`SubtitleTracks`
  selectors (`TrackOption`), `SelectAudioAsync`/`SelectSubtitleAsync` calling
  `PlaybackManager.SelectAudioTrackAsync`/`SelectSubtitleTrackAsync` → engine
  `SetAudioTrack`/`SetSubtitleTrack` (LibVLC); external adapters support varies (VLC/mpv/MPC).
- **Gaps:** `SubtitlePreferences` (`Language`, `FontSize`, `FontFamily`, `Foreground`,
  `Background`, `Position`, `PreferForced`, `SourcePreference`) are persisted but not consumed
  by the internal LibVLC engine or external players (`Progess.md` B "all subtitle styling...
  not consumed"); subtitle mode (Default/Smart/OnlyForced/HearingImpaired/Always/None) not
  implemented for auto-selection; subtitle offset/delay not exposed; saved track selections not
  persisted/cleared; audio language preference `AudioLanguage`/`InternalAudioLanguage` stored but
  not used for default track auto-selection (`Progess.md` B).

## Implementation Blueprint for Emby External Launcher

- **Track model:** keep `PlaybackTrack`; add `IsTextSubtitle`, `DeliveryMethod`, `IsForced`,
  `Channels`, `ChannelLayout`, `DisplayLanguage` (if needed) mapped from `MediaStream` in
  `MediaSourceResolver`. Ensure `ExternalUrl` only built when needed (external text subtitles,
  not embedded/HLS encoded ones).
- **Engine contract (`IPlaybackEngine`/`LibVlcEngine`):** implement `SetAudioTrack(int index)`,
  `SetSubtitleTrack(int index?)` (`-1`/null disables), `GetTracks()`, optional
  `SetSubtitleDelay(ms)`, `SetSubtitleStyle(fontSize/color/bg)` using LibVLC media player APIs
  (`SetSpu`, `SetSpuDelay`? verify LibVLCSharp/VideoLAN.LibVLC 3 support — only claim what
  compiles and is tested), and re-apply selected tracks after seek/restart where needed.
  Subtitle files: for external URLs, feed LibVLC `Media.AddOption(":sub-file=...")` or
  `SetSpu`/libvlc_media_slave_add` (verify LibVLC 3 API); test with a local SRT/VTT fixture.
- **Auto-selection rules (`MediaSourceResolver` or new `TrackSelector`):**
  - Audio: if `PlaybackPreferences.AudioLanguage`/`InternalAudioLanguage` not `"auto"`, prefer
    audio track whose `Language` matches (ISO 639-1/2 normalization), else server
    `DefaultAudioStreamIndex`, else first/marked default track.
  - Subtitles: implement modes — `None` (off), `Always` (default language track or first),
    `OnlyForced` (only forced tracks), `HearingImpaired` (prefer hearing-impaired tracks),
    `Smart`/`Default` (server `DefaultSubtitleStreamIndex`, only when foreign audio? keep simple:
    follow server default unless mode says otherwise). Use `SubtitlePreferences.Language`,
    `SourcePreference` (Embedded/External preference), `PreferForced`.
  - After user picks a track, optionally report/save to server track selections (needs verified
    endpoint; defer until live probe confirms).
- **Subtitle appearance:** map `SubtitlePreferences` (`FontSize` 18 default, `FontFamily`
  "Segoe UI", `Foreground #FFFFFFFF`, `Background #80000000`, `Position Bottom`) to LibVLC
  options if available (e.g., `:freetype-rel-fontsize`, `:freetype-font`, `:freetype-color`/
  `:freetype-background` — only after verifying LibVLC 3 option names and behavior); never
  pretend it applies if LibVLC cannot honor it; document limitation in UI.
- **Subtitle delay/offset:** `VideoPlayerViewModel.SubtitleDelayMs` + commands; call engine API
  if supported; show current value in player info.
- **Settings UI:** expose subtitle mode/language/prefer-forced/source preference in
  `Pages/Settings/Subtitles.md`; expose audio language in playback settings.
- **Acceptance tests:** unit tests for track selection with fixture `PlaybackSource` (language
  matching, forced-only, none, server default); live/offline LibVLC test with a bundled local
  SRT/VTT verifies subtitle enabling/disabling; manual GUI test for track menus; assert no
  regression in `PlaybackSessionManager`.
