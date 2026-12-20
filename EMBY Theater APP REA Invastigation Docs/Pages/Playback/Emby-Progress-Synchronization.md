# Playback — Emby Progress Synchronization

Evidence: `[SRC-WEB]` `modules/emby-apiclient/apiclient.js` (`reportPlaybackStart`,
`reportPlaybackProgress`, `reportPlaybackStopped`, `shouldSkipProgressReport`, throttle logic,
`ensureWebSocket`), `modules/common/playback/playbackmanager.js` (`reportPlayback`,
`startPlaybackProgressTimer`/`stopPlaybackProgressTimer`, `sendProgressUpdate`),
`settings/playback.js` (resume rewind, skip lengths, clear saved tracks);
`[SRC-API]` `PlaystateServiceApi` (`PostSessionsPlaying`, `PostSessionsPlayingProgress`,
`PostSessionsPlayingStopped`, `PostSessionsPlayingPing`), DTOs; current launcher
`PlaybackSessionManager`, `MediaSourceResolver`, `EmbyApiClient.ReportPlayback*`; `Progess.md`
G.1/G.6 (live verification).

## 1. Endpoints (official API)

| Phase | Method (C# generated) | HTTP | Web JS method |
| --- | --- | --- | --- |
| Start | `PlaystateServiceApi.PostSessionsPlaying(PlaybackStartInfo body)` | `POST Sessions/Playing` | `apiClient.reportPlaybackStart` |
| Progress / events | `PlaystateServiceApi.PostSessionsPlayingProgress(PlaybackProgressInfo body)` | `POST Sessions/Playing/Progress` | `apiClient.reportPlaybackProgress` |
| Ping (keep-alive) | `PlaystateServiceApi.PostSessionsPlayingPing(string playSessionId)` | `POST Sessions/Playing/Ping` | — (not seen in JS grep; generated only) |
| Stop | `PlaystateServiceApi.PostSessionsPlayingStopped(PlaybackStopInfo body)` | `POST Sessions/Playing/Stopped` | `apiClient.reportPlaybackStopped` |
| Legacy per-user variants | `PostUsersByUseridPlayingitemsById`, `PostUsersByUseridPlayingitemsByIdProgress`, `DeleteUsersByUseridPlayingitemsById` | `Users/{userId}/PlayingItems/...` | — (not used by current web client) |

Current launcher uses `PostSessionsPlaying`, `PostSessionsPlayingProgress`,
`PostSessionsPlayingStopped` through `EmbyApiClient.ReportPlaybackStartAsync/ProgressAsync/StoppedAsync`
(`src/EmbyLauncher.Core/Services/EmbyApiClient.cs:861-868`).

## 2. Report payload (fields to set)

From generated models (`PlaybackStartInfo.cs`, `PlaybackProgressInfo.cs`,
`PlaybackStopInfo.cs`) and web client usage:

| Field | Start | Progress | Stop | Notes |
| --- | --- | --- | --- | --- |
| `ItemId` | ✓ | ✓ | ✓ | Played item id |
| `MediaSourceId` | ✓ | ✓ | ✓ | Chosen media source id |
| `PlaySessionId` | ✓ | ✓ | ✓ | From `PlaybackInfo` response |
| `PositionTicks` | start position | current position | final position | 1 s = 10,000,000 ticks |
| `CanSeek` | ✓ | ✓ | — | from source/player |
| `IsPaused` | false | current | — | |
| `IsMuted` | current | current | — | |
| `VolumeLevel` | current | current | — | 0–100 (verify generated type) |
| `PlayMethod` | `DirectPlay`/`DirectStream`/`Transcode` | same | same | |
| `AudioStreamIndex` | selected default | current | — | |
| `SubtitleStreamIndex` | selected default | current | — | |
| `EventName` | — | `timeupdate`/`pause`/`unpause`/etc. | — | |
| `RepeatMode`, `PlaybackRate`, `SubtitleOffset` | — | optional current values | — | generated models include these (verify) |
| `PlaylistItemId`/playlist info | — | — | ✓ (when applicable) | web `addPlaylistItemsToPlaybackReport` |

Also set `NowPlayingItem`? — generated `PlaybackStartInfo` may include embedded items; web
client sends only ids/indices; keep payload minimal and consistent with generated model.

## 3. Timing semantics (verified web logic)

- **Start report** immediately when playback begins; before/with it open WebSocket
  (`ensureWebSocket()` inside `reportPlaybackStart` for non-local items).
- **Progress timer** started (`startPlaybackProgressTimer(player)`) after start events; stopped on
  stop/player change.
- **`timeupdate` reports:** skipped if less than 10 s since last timeupdate report AND position
  moved less than 5 s (5×10^7 ticks); position update references last reported position plus
  elapsed estimate. So with a 10 s timer and normal playback, reports occur about every 10 s.
- **Non-`timeupdate` events** (`pause`, `unpause`, `volumechange`, `subtitletrackchange`,
  `repeatmodechange`, `shufflechange`, `sleeptimerchange`, `seek`?) bypass throttle and report
  immediately; they reset throttle state.
- On server < 4.8.0.56, `timeupdate` while `info.IsPaused` is skipped
  (`reportPlayback(self, ...)` guard in `playbackmanager.js` excerpt: `"timeupdate"===progressEventName
  && info.IsPaused && apiClient.isMinServerVersion("4.8.0.56")? Promise.resolve(): ...`).
- **Stop report** once per playback; clears throttle fields; final position = last known player
  position (`onPlaybackStop` sets `State.PlayState.PositionTicks = 1e4 * (playerStopInfo.positionMs || 0)`
  in `playbackmanager.js` excerpt; 1 ms = 10^4 ticks).
- **Resume:** server stores `UserData.PlaybackPositionTicks` (returned on items/resume queries);
  next play starts at that position. `PlaybackPreferences.ResumePlayback` and
  `RememberPosition` gate behavior in launcher; web `settings/playback.html` has "resume rewind"
  option (seconds) and skip forward/back lengths (5/10/15/20/25/30 s options from
  `settings/playback.js` `fillSkipLengths`) which adjust resume/seek behavior.
- "Played" status: server marks item played based on stop report reaching a threshold
  (server-side logic; `[UNVERIFIED]` exact threshold, not in client code). Client side
  `markPlayed`/`markUnplayed` are explicit user toggles.

## 4. Current launcher behavior and gaps (`Progess.md` A.8, G.1, G.6, B)

- `PlaybackSessionManager`:
  - `StartAsync` builds `PlaybackStartInfo` and posts via `EmbyApiClient.ReportPlaybackStartAsync`;
    `PlaybackManager` invokes when engine starts; `PollAsync` loop pushes snapshots; progress
    throttled; `SetPausedAsync`/`SeekAsync`/`SetVolumeAsync` report immediately; `StopAsync`
    posts `PlaybackStopInfo` once (completed flag) and stops polling; reports serialized via
    semaphore; events for UI.
  - Live verification (G.6): internal engine opened a live stream; Emby start/progress/stop
    reported without conflict.
- **Known gaps / points to verify:**
  - `PlaySessionId` from PlaybackInfo is not currently captured (`MediaSourceResolver` doesn't
    call PlaybackInfo; uses item's `MediaSources` and URL builders) → add negotiation and
    propagate play session id.
  - `PlayMethod.Transcode` reporting — earlier bug reported transcodes as DirectStream; G.1 says
    fixed (`MediaSourceResolver` now sets Transcode when transcoding). Verify in tests.
  - Pause/unpause `EventName` values and immediate reporting — confirm implemented in
    `PlaybackSessionManager.SetPausedAsync`; align with web semantics (`"pause"`/`"unpause"`).
  - Progress interval: web uses 10 s time-based throttle; launcher `PushStatusAsync` throttles
    based on `ProgressIntervalSeconds` (default in settings); confirm default matches ~10 s and
    tests cover the skip-by-position rule.
  - Stop position consistency: `RememberPosition` / final position differences between polling
    loop and `StopAsync` were noted in early status (B); G.1 claims fixed — verify by test.
  - Remote `Play` fields and missing repeat/shuffle/rate/next/previous commands (B) — fix in
    `WsOnCommandReceived`.

## Implementation Blueprint for Emby External Launcher

- **Add `PlaySessionId` end-to-end:** `PlaybackSource.PlaySessionId`; `MediaSourceResolver`
  calls new `EmbyApiClient.GetPostedPlaybackInfoAsync(itemId, body)` (`POST Items/{id}/PlaybackInfo`
  via generated `ItemsServiceApi` if a method exists; otherwise documented raw RestRequest like
  `GetSessionsAsync`), chooses `MediaSources` from the response, stores `PlaySessionId`; fallback
  to existing item sources with `PlaySessionId=null` if request fails (still works). Set
  `PlaySessionId` on start/progress/stop DTOs in `PlaybackSessionManager`.
- **Align report semantics:** in `PlaybackSessionManager`:
  - start: `PositionTicks = startPosition`, `CanSeek`, `PlayMethod`, audio/subtitle indices,
    `PlaySessionId`, `MediaSourceId`, `ItemId`.
  - time progress: only post if ≥ `ProgressIntervalSeconds` (default 10 s) elapsed AND position
    changed by ≥ 5 s (or paused state changes — those go immediate); set `EventName="timeupdate"`.
  - seek: immediate progress report (plus engine seek); pause/unpause: immediate report with
    `EventName="pause"`/`"unpause"`, `IsPaused` updated; volume change: immediate report if web
    behavior needed (web sends `volumechange` via sendProgressUpdate; optional).
  - stop: set final position from engine's last known position; `PlaySessionId`, method, etc.;
    only once; `completed` flag maps to generated `PlaybackStopInfo` field if present (check model;
    if no `Completed` property, don't invent it).
- **Resume rewind / skip lengths:** add `PlaybackPreferences.ResumeRewindSeconds` (default 0),
  `SkipForwardSeconds`, `SkipBackSeconds` (defaults 30/10? reference options 5–30; choose 30/10
  as app defaults and document), apply on resume start (`startTicks = saved - rewind` clamped ≥0)
  and to `fastForward`/`rewind`/remote commands.
- **Played threshold:** leave to server; when playback completes (`completed=true` / EOF), rely
  on stop report and refresh item; do not locally mark played unless server result indicates.
- **Tests:** fake `IPlaybackEngine` + fake `EmbyApiClient` recorder asserting payload fields and
  call counts; timing tests with adjustable clock; live read-only/playback test verifies start/
  progress/stop once; ensure no duplicate stop after natural end + manual stop.
