# Backend — WebSocket and Events

Evidence: `[SRC-WEB]` `apiclient.js` (`ensureWebSocket`, WebSocket URL construction, message
handling, `reportPlaybackStart` calls `ensureWebSocket`), `modules/emby-apiclient/events.js`,
`modules/playback/currentplayer.js`, `playbackmanager.js` (event names), `approuter.js` event
`navigate`; `[SRC-API]` official C# client has **no** WebSocket support (launcher added
`WebSocketManager`); `[SRC-ELEC]` no WS logic (Chromium page owns socket); `[RUNTIME]` WS not
observed in research; current launcher `WebSocketManager.cs`, `ConnectionManager`, `PlaybackManager`.

## 1. WebSocket endpoint (reference web client, verified)

- URL construction (`apiclient.js`):
  ```
  serverUrl = _serverAddress (strip trailing "/")
  if serverUrl ends with "/emby" (case-insensitive):
      url = getUrl("embywebsocket")       // <base>/embywebsocket
  else:
      url = replaceAll(getUrl("socket"), "emby/socket", "embywebsocket")
  url = replaceAll(url, "https:", "wss:")
  url = replaceAll(url, "http:", "ws:")
  url += "?api_key=" + accessToken + "&deviceId=" + this.deviceId()
  url += "&X-Emby-Language=" + encodeURIComponent(currentLocale)
  new WebSocket(url)
  ```
  (Verified from `apiclient.js` around offset 22092; exact fallback `getUrl("socket")` base for
  non-`/emby` paths resolves to `<server>/embywebsocket`.)
- `ensureWebSocket()` called from `reportPlaybackStart` for non-local items so remote control
  commands can reach the client during playback; also used by `getSessions`/capabilities flows.
- WebSocket lifecycle tied to API client auth (`closeWebSocket()` in `logout()`); reconnection
  handled by web client/connection manager on reconnect (`[INFERRED]` details not extracted).
- Server URL prefix handling: works both for root deployments (e.g., `http://host:8096`) and
  `/emby` subpath (`http://host:8096/emby` → `/emby/embywebsocket`?) — verified replace logic
  for paths containing `emby/socket`; test both forms with a local server.

## 2. Message flow (reference)

- Incoming messages are JSON payloads parsed by `onMessageReceivedInternal` (name seen in
  `apiclient.js` around socket setup) and dispatched as events on the API client (`events`
  module); `onWebSocketMessage` handlers/event consumers include:
  - **Session/remote control commands** consumed by the playback manager: `Play` (play request),
    `Playstate` (pause/unpause/stop/seek/etc.), `GeneralCommand` (volume/mute/commands), possibly
    `SetVolume`, `SetRepeatMode` etc. (command shape defined by Emby server session API; C#
    generated models `PlayRequest`, `PlaystateRequest`, `GeneralCommand`, `PlaystateCommand`).
  - **Server messages/notifications**: e.g., `message` events with `MessageType`/`Data` (seen in
    `createApiKey` JS triggering `events.trigger(instance, "message", [{MessageType:"ApiKeyCreated", ...}])`).
  - **Session events** (session updates, user data updates) may trigger UI refresh (`[INFERRED]`
    from Emby client architecture; not all message types verified in fetched JS).
- Outgoing: web client mostly receives; `sendPlayCommand`/`sendPlaystateCommand` are REST POSTs
  (not WS sends) to other sessions; `apiClient.ensureWebSocket()` opens channel.
- HTML/JS event bus: `modules/emby-apiclient/events.js` (`events.on/off/trigger`), used across
  app (`events.on(playbackManager, "playbackstart"|"playbackstop"|"pause"|"unpause"|...)`,
  `events.on(apiClient, "message"|...)`).
- Playback events observed in `playbackmanager.js` excerpts: `playbackstart`, `playbackstop`,
  `playqueuestart`, `pause`, `unpause`, `seek`, `timeupdate`, `volumechange`, `repeatmodechange`,
  `shufflechange`, `sleeptimerchange`, `subtitletrackchange`; app events: `navigate` (appRouter),
  `appHost` `pause`/`resume` from `apphost.js` visibility listeners, `move` custom event on
  window move (`main.js`).

## 3. Current launcher WebSocket implementation (baseline, `WebSocketManager.cs`)

- `BuildUrl()`: `ws(s)://<base>/embywebsocket?api_key=<token>` (+ `deviceId` per source line 58;
  token hidden in logs via `HideToken`).
- `Start()`/`StopAsync()`/`RunAsync` reconnect loop with `ReconnectIntervalSeconds` (default 10
  from `AppSettings`); `ConnectAndReceiveAsync` uses `ClientWebSocket`; `HandleMessage` parses
  JSON `MessageType`/`Data` → raises `CommandReceived` (`WsCommandEventArgs`) and event args for
  `Play`/`Playstate`/`GeneralCommand`/`SetVolume`; `SendAsync(messageType, data)` for outgoing;
  `IsUnauthorized` detects 401/denied and raises `AccessDenied`.
- `PlaybackManager.WsOnCommandReceived` routes commands to internal/external playback:
  `Play` (first item id + start position/media source/audio/subtitle per G.1), `Playstate`
  (pause/unpause/stop/seek), `GeneralCommand` (volume/mute), `SetVolume`.
- `ConnectionManager` does not yet subscribe to `AccessDenied` (`Progess.md` B); `Dispose` not
  full teardown; no heartbeat/backoff/frame-size limit (B).
- Verified in `Progess.md` A.4/A.8/G.1/G.6: live log "WebSocket started", remote command
  handling code complete, session start/progress/stop verified; actual remote commands from
  another client not runtime-tested in this research.

## 4. Message/command shapes (from official C# models)

- `PlayRequest` (`Model/PlayRequest.cs`): `ItemIds` (list of long? or strings? verify model),
  `StartPositionTicks`, `PlayCommand` (`PlayNow`, `PlayNext`, `PlayLast`, `PlayInstantMix`,
  `PlayShuffle`), `ControllingUserId`?, `MediaSourceId`, `AudioStreamIndex`,
  `SubtitleStreamIndex`. Used by `SessionsServiceApi.PostSessionsByIdPlaying`.
- `PlaystateRequest` (`Model/PlaystateRequest.cs`): `Command` (`PlaystateCommand`: `Stop`, `Pause`,
  `Unpause`, `NextTrack`, `PreviousTrack`, `Seek`, `Rewind`, `FastForward`), `SeekPositionTicks`,
  `ControllingUserId`.
- `GeneralCommand` (`Model/GeneralCommand.cs`): `Name` (e.g., `SetVolume`, `Mute`, `Unmute`,
  `VolumeUp`, `VolumeDown`, `ToggleMute`? — names per server docs/generated enum? inspect model
  for fields), `ControllingUserId`.
- `PlaystateCommand` enum file (`Model/PlaystateCommand.cs`, 2.3 KB) — values as above.
- Launcher's `WsCommandEventArgs`/`Dtos.cs` parse the incoming JSON into these local shapes
  (`src/EmbyLauncher.Core/Models/Dtos.cs`, `Models/Dtos` or `PlaybackModels.cs`).

## Implementation Blueprint for Emby External Launcher

- **`WebSocketManager` hardening (Phase 1/0):**
  - Correct URL for both root and `/emby`-prefixed server bases; include `deviceId` and locale
    if server expects them; log redacted URL only.
  - Reconnect: exponential backoff (e.g., 1s → 2s → 4s … capped at 60s or configurable
    `ReconnectIntervalSeconds` baseline), jitter, reset after successful connect; stop
    reconnecting on 401/AccessDenied or explicit stop.
  - Heartbeat: send periodic ping if server supports (verify protocol by observing official web
    client behavior; only add if documented/verified—otherwise rely on TCP/WebSocket keepalive
    and server-side timeouts). Guard inbound message size (e.g., 1 MB) and JSON parse errors.
  - `StopAsync`: cancel, close output, await receive loop with timeout, dispose `ClientWebSocket`
    and CTS; `Dispose` calls `StopAsync().GetAwaiter().GetResult()` safely or async pattern.
  - Raise `ConnectionStatusChanged`/`AccessDenied`; `ConnectionManager` subscribes to
    `AccessDenied` → session expired state.
- **`PlaybackManager.WsOnCommandReceived` coverage:**
  - `Play`: use `StartPositionTicks`, `MediaSourceId`, `AudioStreamIndex`,
    `SubtitleStreamIndex`, `PlayCommand` (PlayNow; PlayNext/PlayLast appended to audio queue if
    supported; PlayShuffle shuffle queue); resolve item via `GetItemAsync`; start engine with
    options.
  - `Playstate`: `Stop`, `Pause`, `Unpause`, `Seek` (seek position ticks), `NextTrack`,
    `PreviousTrack`, `Rewind`, `FastForward` (relative skip using `PlaybackPreferences`).
  - `GeneralCommand`/`SetVolume`: handle volume/mute command names verified from real server
    messages; unknown names logged and ignored without exceptions.
  - Respect `KeyboardSettings.RemoteControlEnabled` (ignore commands when false; log).
- **Events:** in-process events already exist (`StatusChanged`, `SessionStateChanged`); no need
  to mimic web event bus.
- **Tests:** fake WebSocket server (loopback) sending sample JSON messages for each command;
  assert `PlaybackManager` acts and reports; AccessDenied stops reconnect and sets state;
  backoff/teardown tests; oversized/invalid frame ignored; no token in logs.
