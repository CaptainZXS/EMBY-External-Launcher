# Connections and Authentication — Overview

This section documents how Emby Theater finds, connects to, signs in to, remembers and
disconnects from Emby servers, and how the same flows should work in Emby External Launcher.
Full technical detail and evidence: `../../06-Authentication-and-Connections.md`,
`../../Backend/Authentication-Flow.md`, `../../Backend/WebSocket-and-Events.md`.

## Reference flow (summary)

```
splash → welcome → (welcome settings) → server selection/manual address
   ├─ LAN discovery: electronserverdiscovery://findservers (UDP broadcast :7359 "who is EmbyServer?")
   ├─ saved servers from web app storage key "servercredentials3"
   └─ manual URL entry (/startup/manualserver.html)
        → public user list GET users/public (or saved user)
        → sign-in POST Users/authenticatebyname {Username, Pw}   [or Emby Connect routes]
             → AuthenticationResult { User, AccessToken, ... }
             → credentials saved; API client authenticated
                  → REST calls with X-Emby-* query auth / X-Emby-Token
                  → WebSocket ws(s)://<server>/embywebsocket?api_key=<token>&deviceId=<id>
```

Reference auth surfaces are the hosted web client's startup routes (see
`../Startup/README.md`) and `modules/emby-apiclient/{apiclient,connectionmanager,credentials}.js`.
The Electron shell only contributes LAN discovery (`serverdiscovery-native.js`), Wake-on-LAN
(`wakeonlan-native.js`), and window/exit/sleep bridges; the WinForms host contributes the legacy
`:8154` local bridge and autorun handling. `[SRC-WEB]` `[SRC-ELEC]` `[SRC-WIN]`

## Documents

- [Server Discovery](Server-Discovery.md) — LAN broadcast, manual address, saved servers
- [Server Connection](Server-Connection.md) — connection lifecycle, address switching, status
- [User Authentication](User-Authentication.md) — password sign-in, public users, Emby Connect
- [API Key Authentication](API-Key-Authentication.md) — Emby API keys and how launcher auth differs
- [Connection Persistence](Connection-Persistence.md) — storage formats, remembered tokens, security

## Current launcher baseline (from `README.md`, `Progess.md` A.2–A.4, source)

- Profiles: multiple saved `ServerProfile`s in `%APPDATA%\Emby External Launcher\settings.json`
  (add/rename/duplicate/default/delete/switch; per-profile `EmbyApiClient` instance through
  `ConnectionManager`).
- Credentials: DPAPI-encrypted `secrets.dat` with per-profile `CredentialBundle` (`ApiKey`,
  `Password`, `AccessToken`); never in logs/clipboard.
- Auth modes: API key (`EmbyApiKeyAuthenticator`), username/password
  (`EmbyPasswordAuthenticator` → `/Users/AuthenticateByName`), saved token
  (`EmbyKnownTokenAuthenticator`). Identity rule: stored user id → exact username match → only
  user on server → ask user; never assume first of several.
- Lifecycle: `ConnectionStatus` states (`Unknown`, `Disconnected`, `Connecting`, `Connected`,
  `AuthenticationRequired`, `InvalidCredentials`, `ServerUnreachable`, `ConnectionError`),
  `RestoreAsync` on startup, explicit `ReconnectAsync`, `VerifyAsync` non-destructive credential
  check, `WebSocketManager` reconnect + 401 detection.
- Tests: profile persistence/isolation, session restore, protocol-stub auth classification;
  live saved-profile API-key auth and read-only pipeline (per `Progess.md` E).

## Gaps identified (all already tracked in `Planned Features/Progess.md` B/C/D)

| Gap | Reference behavior to match | Priority |
| --- | --- | --- |
| No LAN server discovery | UDP broadcast port 7359 → server list in setup | Phase 1 |
| No Wake-on-LAN | Magic packet via saved server WOL info | Low/future |
| No Emby Connect | Startup connect login/signup routes + connect.emby.media service | Deferred (future) |
| WebSocket 401/AccessDenied not wired into `ConnectionManager` | Treat like REST 401 (re-auth prompt) | Phase 1 |
| Background REST revalidation/backoff missing | Web client falls back between addresses on network change | Phase 1 |
| Duplicate-profile connect shortcut doesn't validate supplied secret | Should verify secret or state "already connected with different profile" | Phase 1 |
| Failed user lookup may invalidate working server-level credential | Keep credential; ask user selection | Phase 1 |
| `WebSocketManager.Dispose` not full teardown; no heartbeat/backoff/frame limit | Robust reconnection | Phase 1/0 |

## Implementation Blueprint for Emby External Launcher (connections)

- **Services:** `ConnectionManager` (orchestration), `EmbyApiClient` (official client + local
  extensions), new `ServerDiscoveryService` (UDP 7359), `WebSocketManager`, `SettingsManager`
  (settings + DPAPI secrets).
- **ViewModels/Views:** `SetupViewModel` + `SetupView` (profile list, auth method, URL, secret,
  verification, user selection, history/log entries); `MainViewModel` status bar/disconnect;
  `DashboardViewModel.AvailableUsers` for post-connect user selection.
- **Acceptance criteria:** each doc below defines tests; overall: discovery finds a local test
  listener; password sign-in live test; API key live test; token restore; multi-user prompt;
  unreachable ≠ invalid credentials; 401 from REST or WS triggers re-auth; credentials never
  written to logs/settings; per-profile isolation; all existing tests stay green.
