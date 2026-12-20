# Playback — Playback Session

Evidence: `[SRC-WEB]` `modules/common/playback/playbackmanager.js` (method list, event/function
excerpts: `onPlaybackStart`, `onPlaybackStop`, `onPlaybackPause`, `onPlaybackUnpause`,
`reportPlayback`, `getPlaybackInfo`, `ensureWebSocket`), `apiclient.js` (`reportPlaybackStart`,
`reportPlaybackProgress`, `reportPlaybackStopped`, `sendPlayCommand`, `sendPlaystateCommand`,
`getPlaybackInfoInternal`, `ensureWebSocket`, `getSessions`, `getPlayQueue`), `inputmanager.js`;
`[SRC-API]` `PlaystateServiceApi`, `SessionsServiceApi`, `PlaybackStartInfo.cs`,
`PlaybackProgressInfo.cs`, `PlaybackStopInfo.cs`, `PlayRequest.cs`, `PlaystateRequest.cs`,
`GeneralCommand.cs`, `PlaystateCommand.cs`, `PlayCommand.cs`; `[SRC-ELEC]` `scripts/videohandler.js`,
`main.js`; `[SRC-WIN]` no playback.

## 1. Session identity and lifecycle

- **Play session ID:** `playSessionId` from playback info response (generated `PlaybackInfoResponse`
  model has `PlaySessionId` / `MediaSources`; `apiclient.js getPlaybackInfo` normalizes response);
  passed in every playback report and stop. `playbackManager.playSessionId()` accessor exists.
- **Start:** `playbackManager.play({items, ...})` → resolves player + media source →
  `onPlaybackStart` path: `playqueuestart`, player `playbackstart`, manager `playbackstart`
  events → `reportPlayback(self, setCurrentPlayer, 0, mediaSource, serverId,
  "reportPlaybackStart")` → `POST Sessions/Playing` with `PlaybackStartInfo`; then starts the
  progress timer and `ensureWebSocket()` runs inside `reportPlaybackStart` (API client) so
  remote-control commands can arrive.
- **Progress:** timer-driven and event-driven reports (`timeupdate`, plus immediate reports for
  `pause`, `unpause`, `volumechange`, `subtitletrackchange`, `repeatmodechange`,
  `shufflechange`, `sleeptimerchange`) → `POST Sessions/Playing/Progress` with
  `PlaybackProgressInfo` (`EventName` etc.).
- **Pause/unpause:** `onPlaybackPause` → `sendProgressUpdate(self, this, "pause")` +
  `events.trigger(self, "pause", [this])`; `onPlaybackUnpause` → `"unpause"` + event.
- **Stop:** `onPlaybackStop` → clears stream info; sets `State.PlayState.PositionTicks`; raises
  `playbackstop` events; reports `reportPlaybackStopped` → `POST Sessions/Playing/Stopped`
  (with playlist info when applicable); if no next media type, destroys/removes current player.
- **Natural end / error:** `eof-reached` → `_onStopped` in libmpv → playback manager stop path;
  `onPlaybackError` handles player errors and may attempt transcoding fallback
  (`getTranscodingFallbackOptions`, `triggerTranscodingFallback`, `canTriggerTranscodingFallback`).
- **App close:** `scripts/appclose.js` defines `AppCloseHelper.onClosing` → overrides
  `history.back` and calls `playbackManager.onAppClose()`; `videoosd`/player should report stop
  when app closes. Electron `scripts/videohandler.js` turns playbackstart/stop into power-save
  `video-on/off`, `audio-on/off` calls.

## 2. What is reported (`PlaybackStartInfo` / `PlaybackProgressInfo` / `PlaybackStopInfo`)

Generated C# model references: `src/Emby.ApiClient/Model/PlaybackStartInfo.cs` (21 KB),
`PlaybackProgressInfo.cs` (21 KB), `PlaybackStopInfo.cs` (10.9 KB). Fields used by the web
client from `apiclient.js` / `playbackmanager.js` excerpts and generated models include:

- `ItemId`, `MediaSourceId`, `PlaySessionId`
- `PositionTicks` (position at report; start position for start), `CanSeek`
- `IsPaused`, `IsMuted`, `VolumeLevel`
- `PlayMethod` (`DirectPlay`/`DirectStream`/`Transcode`; web `playMethod` accessor)
- `AudioStreamIndex`, `SubtitleStreamIndex`
- `PlaylistItemId`, `PlaylistIndex`, `PlaylistLength`? (playlist reporting helpers
  `addPlaylistItemsToPlaybackReport` seen in `playbackmanager.js` excerpt — exact field names in
  generated models), `RepeatMode`, `PlaybackRate`, `SubtitleOffset`
- `EventName` (progress events: `"timeupdate"`, `"pause"`, `"unpause"`, etc.)
- `NowPlayingQueue`/queue info in newer models (not confirmed used by web client).
`PlaybackStopInfo` fields: same identity/session/position plus? (inspect generated model before
implementing; launcher already sends Start/Progress/Stop via `PlaybackSessionManager`).

## 3. Progress throttling (`apiclient.js`)

`reportPlaybackProgress` (excerpt around offset 91419):
- For `EventName === "timeupdate"` (default): computes time since `lastPlaybackProgressReport`;
  if `msSinceLastReport <= 10000` (10 s):
  - if no `positionTicks` → resolve (skip);
  - if absolute difference between new `positionTicks` and last reported position (+ estimated
    elapsed) is `< 5e7` ticks (5 seconds = 5×10^7 ticks where 1 s = 10^7 ticks) → resolve (skip).
- Non-`timeupdate` events (pause/unpause/volume/etc.) bypass the throttle and reset
  `lastPlaybackProgressReport=null`.
- `reportPlaybackStart` resets both `lastPlaybackProgressReport` and
  `lastPlaybackProgressReportTicks`.
- `reportPlaybackStopped` resets both throttle fields.
- `reportPlaybackStart` calls `ensureWebSocket()` when `options.ItemId` is not a local ID.

## 4. Remote control (Emby session commands)

- Official API (`PlaystateServiceApi` / `SessionsServiceApi`, `[SRC-API]`):
  - `GetSessions(controllableByUserId, deviceId, id)` — active sessions; launcher wraps raw
    `GET /Sessions`.
  - `PostSessionsByIdPlaying` (PlayCommand) — send play to a session with `PlayRequest` body
    (`ItemIds`, `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`, `SubtitleStreamIndex`,
    `PlayCommand`); endpoint `Sessions/{id}/Playing`.
  - `PostSessionsByIdPlayingByCommand` (PlaystateRequest body, `PlaystateCommand` command) —
    endpoint `Sessions/{id}/Playing/{command}`; command enum values (per `PlaystateCommand.cs`):
    `Stop`, `Pause`, `Unpause`, `NextTrack`, `PreviousTrack`, `Seek`, `Rewind`, `FastForward`.
  - `PostSessionsByIdCommand` (GeneralCommand body) / `...ByCommand` — volume/mute/other generic
    commands (endpoint `Sessions/{id}/Command`); `GeneralCommand` model has fields such as
    `Name`, `ControllingUserId`.
  - `PostSessionsCapabilities` / `PostSessionsCapabilitiesFull` — register supported commands etc.
  - `PostSessionsByIdMessage`, `PostSessionsByIdViewing`, `PostSessionsByIdUsersByUserid(Delete)`,
    `PostSessionsLogout`, `GetAuthKeys`, `PostAuthKeys`, `DeleteAuthKeysByKey`,
    `GetSessionsPlayqueue`.
- **WebSocket push:** `apiClient.onWebSocketMessage` (`apiclient.js`) dispatches incoming
  messages; during playback this is how the server sends remote `Play` and `Playstate` commands
  to the client. The server's own handler (`Emby.Server.Implementations.Session.SessionManager`)
  is outside the cloned repos, but the client-side event handling is verified in
  `playbackmanager.js`/launcher history.
- **Current launcher remote handling:** `PlaybackManager.WsOnCommandReceived` routes WebSocket
  `Play`/`Playstate`/`GeneralCommand` with start position, media source, audio/subtitle indices
  (implemented per `Progess.md` G.1 and `Planned Implementation.md` §8). Gaps per `Progess.md` B:
  `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`, `SubtitleStreamIndex` were ignored
  for remote `Play` in an earlier status snapshot — verify current code; no
  repeat/shuffle/rate/next/previous commands yet.

## 5. Current launcher session architecture (baseline)

- `PlaybackModels.cs`: `PlaybackSource` (Id, MediaSourceId, Url, Method, IsTranscode, CanSeek,
  RunTimeTicks, Container, BitrateKbps, DisplayNote, AudioTracks, SubtitleTracks, VideoTrack),
  `PlaybackTrack`, `PlaybackStatusSnapshot` (position, duration, volume, muted, paused,
  buffering?, track indices?), `IPlaybackEngine`, playback status/session event args.
- `MediaSourceResolver.ResolveAsync(item, preferences, forceTranscode, mediaSourceId)`:
  uses full item's `MediaSources`, chooses first matching source preferring direct stream;
  picks `source.TranscodingUrl` or `_api.GetTranscodeUrl(...)` when transcoding, else
  `source.DirectStreamUrl` or `_api.GetDirectStreamUrl(...)`; appends token if absent;
  builds tracks; sets `Method = Transcode|DirectStream`; logs resolved info.
- `PlaybackSessionManager`: `StartAsync`, `PushStatusAsync` (throttled progress), `SetPausedAsync`,
  `SeekAsync`, `SetVolumeAsync`, `StopAsync(finalPosition, completed)`, polling loop (interval
  `ProgressIntervalSeconds` default 10 from `AppSettings`?), semaphore-serialized reports, stop
  once; events `StateChanged` (`PlaybackSessionEventArgs`).
- `PlaybackManager`: `StartAsync`/`StartWithUrlAsync`/`StartWithOptionsAsync` → internal engine
  if `UseInternalVideoPlayer`/`UseInternalAudioPlayer` (per `PlaybackPreferences`) and
  `MediaSourceResolver` returns a source, else external player path via `EnsureExecutable`/
  `ResolveKind`/`ConfiguredExecutable`; `WsOnCommandReceived`; disposal.
- `LibVlcEngine`: LibVLCSharp `MediaPlayer`, `Play(PlaybackSource, startTicks)`, events for
  position/duration/paused/volume, seek/volume/pause/track selection, fullscreen host,
  `StatusChanged`/`Error`/`SessionCommand` etc. (see `App/Services/Internal/LibVlcEngine.cs`).

## Implementation Blueprint for Emby External Launcher

- **Single owner rule:** every playback report must pass through `PlaybackSessionManager`
  (already). Extend it rather than adding reporting in views/engine.
- **Session IDs:** capture `PlaySessionId` from `PlaybackInfoResponse` in `MediaSourceResolver`
  → add `PlaySessionId` to `PlaybackSource` → set on every `PlaybackStartInfo`/
  `PlaybackProgressInfo`/`PlaybackStopInfo` in `PlaybackSessionManager`. Verify field name in
  generated `PlaybackStartInfo`/`Progress`/`Stop` models (they include `PlaySessionId`).
- **Progress timing parity:** keep timer ~10 s; report immediately for pause/unpause/seek/volume/
  track change with appropriate `EventName`; skip timeupdate if position change <5 s since last
  report; stop once with final position. Add tests for skip logic and event names.
- **PlaybackInfo negotiation:** add `GetPlaybackInfoAsync(itemId, mediaSourceId?, startTicks?,
  deviceProfile, ct)` using generated `ItemsServiceApi` posted PlaybackInfo if available or
  raw `POST Items/{id}/PlaybackInfo`; DeviceProfile describes LibVLC capabilities (containers/
  codecs/direct play); use response `MediaSources` + `PlaySessionId`; fall back to item
  `MediaSources` if endpoint fails. Cache only per-play request.
- **Remote control coverage:** in `PlaybackManager.WsOnCommandReceived` handle:
  - `Play` (`PlayRequest`): honor `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`,
    `SubtitleStreamIndex`, `ItemIds[0]`; look up item via `GetItemAsync` then start engine with
    options; reject unknown item gracefully.
  - `Playstate` (`PlaystateRequest.Command`): `Stop` → `StopAsync`; `Pause`/`Unpause` →
    `SetPausedAsync`; `Seek` → `SeekAsync(request.SeekPositionTicks?)`; `NextTrack`/`PreviousTrack`
    → audio queue/next item; `Rewind`/`FastForward` → seek relative (e.g., −/+10 s, align with
    `PlaybackPreferences`); `Unpause` etc.
  - `GeneralCommand`: volume/mute etc. supported by generated `GeneralCommand` fields.
  - `SetVolume`/`SetRepeatMode`/`SetShuffleQueue` etc. if server sends as general commands —
    implement only command names verified by live WebSocket/log observation or documented in
    Emby server API; don't guess.
- **Session capabilities:** after connecting/starting playback, if launcher needs remote
  control from other clients, call generated `PostSessionsCapabilities` with supported commands
  list; verify with live read-only or documented server behavior before shipping, since
  capabilities affect server-side UI.
- **Cleanup:** on `DisconnectAsync`, logout, window close, app exit: stop engine, report stop,
  dispose WebSocket/session; ensure no stale `PlaybackManager` after reconnect (`Instruction.md`
  rule 20).
- **Tests:** unit tests for throttle/skip/event names; fake engine tests for remote commands;
  live `EMBY_TEST_INTERNAL_PLAYBACK=1` check for start/progress/stop once (existing G.6).
