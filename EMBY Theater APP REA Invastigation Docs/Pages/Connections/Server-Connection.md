# Connections — Server Connection

Evidence: `[SRC-WEB]` `modules/emby-apiclient/connectionmanager.js` (selected functions:
`getConnectUrl`, `findServers`, `onAuthenticated`, `apiclientcreated`), `apiclient.js` (address
handling, `serverAddress`, `getUrl`, `onNetworkChanged`, `getPublicSystemInfo`, `serverId`,
`isMinServerVersion`), `credentials.js`; `[SRC-ELEC]` `apphost.js` (`multiserver`), `main.js`;
`[SRC-WIN]` `TheaterServer.cs` legacy bridge only; current launcher `ConnectionManager`.

## 1. Reference connection model

- **Multi-server client:** `connectionmanager.js` maintains API client instances per server id
  (`getApiClient(serverId)`, `currentApiClient()`, `getOrAddApiClient`) and emits
  `apiclientcreated` for each. App host supports `multiserver`; drawer offers "Change Server"
  / "Change User". `[SRC-WEB]` `[SRC-ELEC]` `apphost.js`.
- **Server records** (`servercredentials3` entry): `Id` (server id from `System/Info/Public`),
  `Name`, `ManualAddress`, `LocalAddress`, `RemoteAddress`, `LastConnectionMode`,
  `DateLastAccessed`, `IsLocalServer`, `Users`, `UserId`, `AccessToken`, `ExchangeToken`,
  `WakeOnLanInfos`, `ManualAddressOnly`, `ConnectServerId`. `[SRC-WEB]` `credentials.js`.
- **Address selection:** `connectionmanager.js` combines discovery and saved addresses; the
  API client `getAddresses(serverInfo)` prioritizes addresses (loopback/manual local addresses
  when reachable), `onNetworkChanged` resets `connected` and switches address; UI can then
  reconnect to another address. Fallback across Local/Remote/Manual addresses lets a laptop
  move between home LAN and remote access (`[INFERRED]` from address-switching code; exact
  retry policy not line-verified).
- **Reachability vs auth:** public endpoints (`System/Info/Public`, `users/public`) require no
  user token, so the app can identify a server and list users before authentication. A
  connection failure (network) is separate from a 401 (`Unauthorized`) or 403.
- **Connection status signals:** web client `connectionmanager` raises events (`apiclientcreated`,
  `serveraddresschanged`, `connectusersignedin`, credentials updated, etc.); UI shows server/user
  state in drawer and header; errors surface through dialogs/notifications.
- **Legacy Windows host bridge:** `TheaterServer.cs` listens `http://localhost:8154/` for
  `runatstartup-true/false`, `fileexists`, `directoryexists`; nothing in the Electron main or
  fetched web modules calls it → legacy/possibly unused bridge, do not rely on it.

## 2. Current launcher connection lifecycle (baseline, `ConnectionManager.cs`)

- One active profile at a time; per-profile `EmbyApiClient`; no global client. `ConnectCoreAsync`
  builds client and authenticates using profile `AuthMethod` (API key, password, token);
  `RestoreAsync` tries active → default → first profile when `RememberCredentials`; explicit
  `ReconnectAsync`; `VerifyAsync` non-destructive credential test; `SelectUserAsync(string userId)`;
  `DisconnectAsync(revokeToken, clearSecrets)`; `TearDownAsync` before connecting elsewhere.
- `ConnectionStatus` states: `Unknown`, `Disconnected`, `Connecting`, `Connected`,
  `AuthenticationRequired`, `InvalidCredentials`, `ServerUnreachable`, `ConnectionError`
  (`MapStatus(AuthIssue)`).
- Events: `StatusChanged` (marshaled to UI thread) and `StateChanged` (not yet UI-marshaled per
  `Progess.md` B); `Unauthorized` from API client triggers state handling.
- `WebSocketManager`: connects `/embywebsocket` after auth, reconnect interval setting
  (`ReconnectIntervalSeconds` default 10), redacts token in logs, raises `AccessDenied` on 401.

## 3. Required behavior to match reference

1. Connect to a server URL → probe `System/Info/Public` → verify server identity/version → auth.
2. Distinct handling: DNS/timeout/TLS/refused → `ServerUnreachable`/`ConnectionError`; HTTP 401
   on auth → `InvalidCredentials`; authenticated but no user context → `AuthenticationRequired`
   / user selection; HTTP 403 on operation → permission denied message, keep connection.
3. Multiple profiles/servers saved with last-used/default ordering; switching profiles tears down
   previous client/WebSocket/playback manager state (`Instruction.md` rule 20).
4. Reconnect after network recovery (background revalidation) without losing credentials; keep
   secrets intact on offline/invalid attempts.
5. WebSocket and REST auth expiry should lead to the same re-auth UI state.
6. Address fallback (LAN → remote/manual) for saved servers is a reference capability; launcher
   currently stores one URL per profile — optional enhancement (`ServerProfile` could hold
   alternate addresses) — record as future, don't over-engineer Phase 1.

## Implementation Blueprint for Emby External Launcher

- **Extend `ConnectionManager`:**
  - `ProbeServerAsync(url, ct)` using official `GetSystemInfoPublic` (`GET System/Info/Public`);
    return `{Id, ServerName, Version, LocalAddress?}`; URL normalized via `NormalizeUrl`.
  - `ConnectCoreAsync`: after auth, if `UserId` missing resolve via identity rule; if user lookup
    fails with server-level credential, keep the authenticated server credential and move to
    `AuthenticationRequired` with user list (fix `Progess.md` B).
  - Subscribe `_api.Unauthorized` and `_webSocket.AccessDenied` to the same handler; map both to
    `AuthenticationRequired` (or `InvalidCredentials` if credential invalid), stop reconnect,
    raise `StateChanged` on UI thread.
  - Background revalidation: optional timer (e.g., `ReconnectIntervalSeconds` or 30 s) pinging
    `GET System/Info` or `/System/Ping` when connected; on failure state → `ServerUnreachable`
    but keep credentials; retry with capped backoff; stop when disconnected. Guard against
    overlapping probes and dispose timer/cancellation on tear-down.
  - Duplicate-connection shortcut (`ConnectAsync` on already-active profile): always validate the
    supplied secret (call Verify) rather than returning success for any secret.
- **State/events:** marshal both `StatusChanged` and `StateChanged` via `MainViewModel.RunOnUi`;
  expose `IsConnected`, `IsAdministrator`, `CurrentProfile`, `ServerName`, `UserName`.
- **`WebSocketManager`:** full `StopAsync` teardown in `Dispose` (await send close/close socket,
  cancel loop, dispose CTS), exponential backoff with jitter and max interval, heartbeat
  ping/expected pong timeout if supported by server, max inbound frame size guard; keep redaction
  and `AccessDenied` event.
- **Setup UI:** show connection state per profile (badges: Connected/Offline/Auth required/
  Invalid credentials), last attempt time + message, buttons Verify/Connect/Reconnect/Remove;
  while connecting show cancel where feasible; errors actionable.
- **Tests:** extend protocol stub for 401/403/timeout/refused and WS 401; unit tests for state
  mapping, UI marshaling, background probe scheduling, duplicate-connect verification, user
  selection fallback; live read-only test with saved profile; no mutations to real server.
