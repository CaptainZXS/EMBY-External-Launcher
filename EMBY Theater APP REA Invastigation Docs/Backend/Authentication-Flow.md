# Backend — Authentication Flow

Evidence: `[SRC-WEB]` `apiclient.js` (`authenticateUserByName`, `getPublicUsers`, `getPublicUsersQueryResult`,
`setAuthorizationInfoIntoRequest`, `ensureWebSocket`, `logout`, `createApiKey`), `connectionmanager.js`
(connect/auto-login helpers, `getConnectUrl`, `ensureConnectUser`), `credentials.js`,
`settings/notifications.js`? no; `[SRC-API]` authenticators in
`src/Emby.ApiClient/Client/Authentication/*` and generated `UserServiceApi`,
`SessionsServiceApi`, `ConnectServiceApi`; `[SRC-ELEC]` no auth logic; `[RUNTIME]` sign-in route
observed; current launcher `EmbyApiClient`/`ConnectionManager`.

## 1. Reference flow (web client)

1. **Startup** (`apploader` → `app.js` → hosted app start): the connection manager
   (`connectionmanager.js`) and credentials (`servercredentials3`) are initialized; saved servers
   and tokens are loaded; if credentials/server exist the app attempts connection; otherwise
   startup routes (`welcome` → `welcome_settings` → `selectserver`/`manualserver` →
   `login`/`manuallogin`). Route decision logic is partially inspected → flow validated by
   routes and observed redirect.
2. **Server probe/login:**
   - Public probe: `GET System/Info/Public` (no auth) → `serverId`, `serverName`,
     `serverVersion`; `apiclient.js` sets system info (`setSystemInfo`), caches server id.
   - Public users: `GET users/public` → list for user selection (no auth); `setUsersProperties`
     sets `ServerId` etc.
   - Password sign-in: `POST Users/authenticatebyname` with `{Username, Pw}`; response contains
     `AccessToken`, `User`; web client stores user info in cache and triggers
     `instance.onAuthenticated` → `connectionmanager` saves server record (token, user id,
     addresses, users, name, etc.) in `servercredentials3` and updates API client auth state.
   - `getSystemInfo()` is called after authentication too (authenticated server info/version).
3. **Authenticated requests:**
   - Every request URL from `apiclient.js` `setAuthorizationInfoIntoRequest` gets query
     parameters: `X-Emby-Client`, `X-Emby-Device-Name`, `X-Emby-Device-Id`,
     `X-Emby-Client-Version`, `X-Emby-Token` (when access token available) and
     `X-Emby-Language`; `fetchhelper.js` sends `fetch(url, {headers:{accept:"application/json"},
     credentials:"same-origin", method, body})`; JSON content type is converted to
     `text/plain` + `reqformat=json` (top of `apiclient.js`).
   - Media/image URLs also carry auth parameters (`api_key` or X-Emby query values).
4. **WebSocket:** `ensureWebSocket()` opens
   `ws(s)://<server>/embywebsocket?api_key=<token>&deviceId=<deviceId>&X-Emby-Language=<locale>`;
   if the server URL path ends with `/emby`, socket path resolved via `getUrl("embywebsocket")`;
   incoming messages dispatched as events (see `WebSocket-and-Events.md`).
5. **Logout / expiry:** `logout()` posts `Sessions/Logout`, clears auth info, closes WebSocket;
   HTTP 401 / WS access denial clear/refresh credentials and return to sign-in (`[INFERRED]`
   exact UX); saved server record may keep metadata/user list.
6. **Emby Connect:** separate flow via `https://connect.emby.media/service/*` (PIN exchange,
   user lookup, link); Connect tokens differ from server access tokens; `ConnectServiceApi`
   exists in official C# client but is not used by launcher. Not exercised in this research.

## 2. Official C# client authentication (used by launcher)

| Authenticator | File | Behavior |
| --- | --- | --- |
| `EmbyApiKeyAuthenticator` | `Client/Authentication/EmbyApiKeyAuthenticator.cs` (1.4 KB) | Adds API key to requests (`X-Emby-Token` header path per source); no user identity |
| `EmbyPasswordAuthenticator` | `Client/Authentication/EmbyPasswordAuthenticator.cs` (3.1 KB) | `ApiClient.AuthenticateUserAsync` via `/Users/AuthenticateByName`; stores access token/user on client (`EmbyAuthInfo`) |
| `EmbyKnownTokenAuthenticator` | `Client/Authentication/EmbyKnownTokenAuthenticator.cs` (1.9 KB) | Restores previously issued access token; client uses it for user-scoped calls |
| `EmbyAuthInfo`, `IEmbyAuthenticator` | `EmbyAuthInfo.cs` (3 KB), `IEmbyAuthenticator.cs` | Auth info fields (access token/user id? client/device info, authorization scheme) |

Launcher flow (`ConnectionManager.ConnectCoreAsync` → `EmbyApiClient`):

- **ApiKey:** `AuthenticateApiKeyAsync`: official API-key client → `TryGetUsersAsync`/`ResolveUserAsync`
  (stored user id → exact username → only user → prompt; fallback `Users/Query` then `Users/Public`)
  → `SelectUser` sets `_userId` so all user-scoped calls work.
- **UserPassword:** `AuthenticatePasswordAsync`: official password authenticator →
  authentication result includes user and access token; sets `_userId`, `_token`.
- **AccessToken:** `AuthenticateTokenAsync` → known-token authenticator → `ResolveUserAsync` as
  needed; `VerifyAccessTokenAsync` non-destructively validates.
- Storage: `SettingsManager` DPAPI `CredentialBundle` per profile; non-secret identity fields on
  `ServerProfile`; `ConnectionManager` raises status changes.

## 3. Flow diagram (launcher target)

```
Setup (profile + AuthMethod + secret)
   │ ConnectionManager.ConnectAsync
   ├─ ApiKey: EmbyApiKeyAuthenticator → GET users (Query→Public fallback) → ResolveUserAsync
   │            ├─ stored UserId valid → use
   │            ├─ unique username match → use
   │            ├─ exactly 1 user → use
   │            └─ else → RequiresUserSelection (UI list) ; keep key
   ├─ UserPassword: EmbyPasswordAuthenticator → POST Users/AuthenticateByName
   │            └─ use returned User + AccessToken
   └─ AccessToken: EmbyKnownTokenAuthenticator → validate via user lookup
   ▼
Persist ServerId/Name/Version + UserId/Name (settings.json), secret (DPAPI secrets.dat)
   ▼
WebSocketManager.Start() → /embywebsocket ; ImageCache ; pages load → OnConnectedAsync
```

## 4. Error classification (launcher `AuthIssue` / `ConnectionStatus`)

| Cause | Current classification (source) | Required behavior |
| --- | --- | --- |
| Wrong password / invalid API key / expired token (401 on auth) | `InvalidCredentials` | Keep profile/secret store unchanged until user edits; show auth failure |
| Missing user context after valid server-level credential | `AuthenticationRequired` / RequiresUserSelection | Do not invalidate credential; let user choose |
| DNS failure, timeout, refused, TLS | `ServerUnreachable` / `ConnectionError` | Distinct from auth; allow retry/offline |
| 403 on an operation | currently `ConnectionError` (MapStatus) | Permission denied message; connection remains |
| WebSocket 401/AccessDenied | `WebSocketManager.AccessDenied` event not subscribed (gap) | Treat as session expiry → `AuthenticationRequired` |

## Implementation Blueprint for Emby External Launcher

- **Preserve** official authenticators and `ConnectionManager` per-profile isolation; never
  write custom auth headers for REST calls that generated services cover.
- **Phase 1 changes:**
  - `EmbyApiClient.ResolveUserAsync`: separate "user lookup failed transiently" from "no matching
    user": on transient exception keep the authenticated client, return a result that triggers
    retry/user selection rather than throwing and causing credential wipe.
  - `ConnectionManager.OnApiUnauthorized` + new subscription to `WebSocketManager.AccessDenied`:
    set `AuthenticationRequired`, stop/pause WS reconnect, raise `StateChanged` on UI thread,
    preserve profile/secret; reconnect attempt requires re-auth (or token verify).
  - `MapStatus`: map `Forbidden` to a permission-specific issue/status message (not generic).
  - `WebSocketManager.StopAsync` full teardown + backoff/heartbeat; ensure 401 stops reconnect.
- **Tests:** protocol stub covering 200/401/403/404/500/timeout/refused/malformed; unit matrix
  for user resolution; WS AccessDenied test; live read-only saved-profile test; DPAPI/secret
  exclusion tests; no password/token in logs.
- **Acceptance:** login/restore/reconnect scenarios in `Migration/Acceptance-Tests.md` pass.
