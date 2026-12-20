# Backend — Playback Data Flow

Evidence: `[SRC-WEB]` `modules/common/playback/playbackmanager.js` (method list and excerpts
`getPlaybackInfo`, `supportsDirectPlay`, `onPlaybackStart`, `onPlaybackStop`,
`onPlaybackPause`, `onPlaybackUnpause`, `reportPlayback`), `apiclient.js`
(`getPlaybackInfoInternal`, `reportPlaybackStart/Progress/Stopped`, throttle rules,
`getAudioStreamUrl`), `videoosd/videoosd.html`; `[SRC-ELEC]` `plugins/libmpv.js`
(`getDeviceProfile`, `play`, `playInternal`, `supports`, `setAspectRatio`),
`scripts/videohandler.js`; `[SRC-API]` `PlaybackInfoResponse/Request`, `MediaSourceInfo`,
`PlaybackStartInfo`, `PlaybackProgressInfo`, `PlaybackStopInfo`, `PlaystateServiceApi`;
current launcher `MediaSourceResolver`, `PlaybackSessionManager`, `PlaybackManager`,
`LibVlcEngine`, `MediaResolver`.

## 1. End-to-end flow (web + Electron + server)

```
User clicks item / episode / album track
  │
  ▼
playbackManager.play({items, startPositionTicks?, mediaSourceId?, audioStreamIndex?,
                      subtitleStreamIndex?})
  │  choose player (libmpv plugin in Electron; name libmpv, priority -2, video+audio)
  ▼
build request: PlaybackInfoRequest {
     UserId, StartPositionTicks, MediaSourceId?, AudioStreamIndex?, SubtitleStreamIndex?,
     MaxStreamingBitrate, DeviceProfile (from player/plugin), EnableDirectPlay,
     EnableDirectStream, AllowVideoStreamCopy, AllowAudioStreamCopy, ...
  }
  │  POST Items/{itemId}/PlaybackInfo
  ▼
PlaybackInfoResponse { MediaSources[], PlaySessionId, ErrorCode? }
  │  source selection: supportsDirectPlay()/supportsDirectStream()/supportsTranscoding()
  │  preferred: direct play local/reachable source; else direct stream; else transcode
  │  URL = DirectStreamUrl / TranscodingUrl / player-specific via PlaybackInfo
  ▼
player.play(options)  ── libmpv plugin:
      showVideoOsd() if fullscreen video → displaySync() → createMediaElement (embed)
      → playInternal: build playerOptions (appSettings, subtitle style), loadfile url,
        set default audio (if not transcode) & subtitle indices, set start ticks & unpause
  │
  ├─ playbackstart events (playqueuestart → player playbackstart → manager playbackstart)
  ├─ report start: POST Sessions/Playing {PlayStartInfo + PlaySessionId,...}
  ├─ ensureWebSocket() → /embywebsocket?api_key=...&deviceId=...
  ├─ progress timer: timeupdate reports throttled (≥10 s and ≥5 s position delta)
  ├─ pause/unpause/seek/volume/tracks/repeat/shuffle events → immediate progress reports
  └─ stop/EOF/error: playbackstop events → POST Sessions/Playing/Stopped {PlayStopInfo}
```

## 2. PlaybackInfo request / response details (verified)

- JS `getPlaybackInfoInternal(itemId, options, deviceProfile, signal)` sends
  `POST Items/{itemId}/PlaybackInfo` with body `JSON.stringify({DeviceProfile: deviceProfile})`
  plus query options from `options` (the parameter list assembled in `getPlaybackInfo` includes
  `MaxStreamingBitrate`, `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`,
  `SubtitleStreamIndex`, `EnableDirectPlay`, `EnableDirectStream`,
  `AllowVideoStreamCopy`, `AllowAudioStreamCopy`, `EnableAutomaticBitrateDetection`,
  `CurrentPlaySessionId`, `LiveStreamId`, `AutoOpenLiveStream` — verified names in
  `getPlaybackInfo` signature; some are query/body per server API).
- `getPlaybackInfo` returns normalized response; `MediaSources` normalized
  (URLs/fields), `PlaySessionId` used in reports.
- **Device profile (libmpv):** see `Data-Models.md` §4 (values verified from `getDeviceProfile`).
- **Direct play evaluation:** `supportsDirectPlay(apiClient, item, mediaSource, signal)` returns
  true for local items; for `SupportsDirectPlay` or folder-rip containers (`bluray`/`dvd`) when
  not remote and protocol HTTP etc. (excerpt). Other checks (`supportsDirectStream`,
  `supportsTranscoding`) exist in playback manager; exact conditions beyond excerpt not read.
- **Stream URLs:** server returns `DirectStreamUrl`/`TranscodingUrl` on `MediaSources`; web
  playback manager composes stream URLs using the server's stream builders when needed
  (`getStreamUrl` etc. not extracted). Launcher `MediaSourceResolver` uses server-provided
  `DirectStreamUrl`/`TranscodingUrl` first, else its own documented URL builders
  (`GetDirectStreamUrl`, `GetTranscodeUrl`, `GetSubtitleUrl`).

## 3. Subtitle/audio path

- Subtitle: `MediaStreams` type Subtitle; external text subtitle `DeliveryMethod:"External"`
  → URL built by playback manager `getSubtitleUrl(stream, serverId)` (libmpv plugin does this
  before loadfile); embedded subtitles handled by mpv/LibVLC.
- Audio: `MediaStreams` type Audio; default index from `DefaultAudioStreamIndex` (unless
  transcoding, libmpv sets it only when `playMethod != 'Transcode'`); audio-only universal
  stream endpoint exists for web (`Audio/{id}/universal`).
- Track selection methods propagate to player (`setAudioStreamIndex`/`setSubtitleStreamIndex`)
  and are included in progress reports.

## 4. Reporting (see `../Pages/Playback/Emby-Progress-Synchronization.md` for full table)

- Start `POST Sessions/Playing` (`PlaybackStartInfo`), progress `POST Sessions/Playing/Progress`
  (`PlaybackProgressInfo` with `EventName`), stop `POST Sessions/Playing/Stopped`
  (`PlaybackStopInfo`); ping endpoint generated. Throttle: timeupdate only every ≥10 s and ≥5 s
  position change; non-timeupdate events immediate. Stop sent once. `PlaySessionId` from
  PlaybackInfo.
- Remote control via WebSocket `Play`/`Playstate`/`GeneralCommand`; `ensureWebSocket()`
  invoked by `reportPlaybackStart`.

## 5. Current launcher implementation map (baseline; no code change here)

| Stage | Class / method (`src/`) | Notes |
| --- | --- | --- |
| Start request | `MainViewModel.PlayVideoAsync(item, transcode)` / `PlayItemAsync` / `PlayAudioQueueAsync` → `PlaybackManager.StartAsync` / `StartWithOptionsAsync` | views call these, not REST |
| Source resolution | `MediaSourceResolver.ResolveAsync(item, preferences, forceTranscode, mediaSourceId)` | uses item `MediaSources` (fetches full item if list DTO lacks sources); prefers `SupportsDirectStream` then `SupportsDirectPlay`; chooses transcode if `forceTranscode || PreferredQuality=="Transcode" || (PreferredQuality!="Auto" && !SupportsDirectStream)`; URL = server `TranscodingUrl`/`DirectStreamUrl` or `GetTranscodeUrl`/`GetDirectStreamUrl`; appends `api_key` when missing (`WithToken`); builds `PlaybackSource` with `Method`, `IsTranscode`, `RunTimeTicks`, container, bitrate, display note, tracks; external subtitle URL via `GetSubtitleUrl`; logs resolved info. |
| PlaybackInfo | **Not called in resolver** | gap: no device profile negotiation/PlaySessionId; add in Phase 6 |
| Engine routing | `PlaybackEngineRouter` + `AppPlaybackFacade` (registered in `App.xaml.cs`), `PlaybackManager.ResolveKind(PreferredPlayer)` and `StartWithOptionsAsync` | internal LibVLC when `UseInternalVideoPlayer`/`UseInternalAudioPlayer`; else external adapter; one active engine |
| Internal engine | `LibVlcEngine` (LibVLCSharp `MediaPlayer`, WPF host), `IPlaybackEngine` in `PlaybackModels.cs` | start/pause/resume/seek/volume/mute/tracks; status events; proper disposal |
| External engine | `Players/{MpcHc,Vlc,Mpv,CustomPlayerAdapter}`, `ProcessPlayerBase`, `PlayerFactory`, `MediaResolver` | launch/poll/control per player; known gaps in `Progess.md` B |
| Session reporting | `PlaybackSessionManager` (`StartAsync`, `PushStatusAsync`, `SetPausedAsync`, `SeekAsync`, `SetVolumeAsync`, `StopAsync`, `PollAsync`) | serialized reports, throttled progress, stop once; emits state events |
| Remote commands | `PlaybackManager.WsOnCommandReceived` | handles Play/Playstate/GeneralCommand; gaps listed in B |
| Cleanup | `Dispose` on manager/router/engine | ensure awaits stop/close (Progess B notes) |
| Verification | `Progess.md` G.6 live internal stream + session sync PASS | GUI control clicking and fullscreen not manually verified |

## Implementation Blueprint for Emby External Launcher

- Add PlaybackInfo step to `MediaSourceResolver`:
  1. Build `DeviceProfile` reflecting LibVLC capabilities (container/codec direct play lists,
     HLS transcoding fallback); simple conservative profile initially (`DirectPlayProfiles` for
     Video/Audio with known codecs/containers LibVLC handles; `TranscodingProfiles` for HLS/TS
     h264/aac).
  2. `POST Items/{item.id}/PlaybackInfo` with `StartPositionTicks`? (No — start ticks are a
     player concern; pass `UserId`, `MaxStreamingBitrate`, `MediaSourceId?`,
     `AudioStreamIndex?`, `SubtitleStreamIndex?`, `EnableDirectPlay=true`,
     `EnableDirectStream=true`, `AllowVideoStreamCopy=true`, `AllowAudioStreamCopy=true`,
     `DeviceProfile`), using generated `ItemsServiceApi` method if available or a documented raw
     `RestRequest` in `EmbyApiClient.GetPostedPlaybackInfoAsync` (same pattern as `/Sessions`).
  3. Parse `PlaybackInfoResponse`: select source (prefer direct play if local/reachable file via
     `MediaResolver`; else direct stream if `SupportsDirectStream`; else transcode), URL from
     server fields or builders, `PlaySessionId`, `MediaStreams`, default track indices.
  4. Save `PlaySessionId` and defaults into `PlaybackSource`; fallback to current path if the
     request fails (log warning, never block playback).
  5. Optional local direct play: if mapped local file exists (same logic as `MediaResolver`),
     open file path in LibVLC and report `PlayMethod.DirectPlay`.
- **Track auto-selection** happens after negotiation using `TrackSelector` (see Playback →
  Subtitles/Audio blueprints) and defaults; record chosen indices in `PlaybackSource`/engine
  state for progress reports.
- **Reporting:** set `PlaySessionId`, `PlayMethod`, `AudioStreamIndex`, `SubtitleStreamIndex`,
  `PositionTicks`, `IsPaused`, `VolumeLevel`, `EventName`; throttle per web rules; stop once;
  surface errors.
- **External players:** keep existing adapters; PlaybackInfo can still supply stream URLs and
  `MediaSourceId` when launching external players; do not force external players through
  LibVLC-only profile (keep current `MediaResolver` for local files).
- **Tests:** PlaybackInfo request body/profile unit test; response→PlaybackSource mapping
  (direct stream/direct play/transcode); `PlaySessionId` propagated to all reports (fake API
  recorder); fallback when PlaybackInfo 500/timeout; live internal playback test (existing
  `EMBY_TEST_INTERNAL_PLAYBACK=1`).
