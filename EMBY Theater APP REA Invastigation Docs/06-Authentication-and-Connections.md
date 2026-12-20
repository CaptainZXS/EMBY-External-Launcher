# 06 — Authentication and Connections

This document describes how Emby Theater (Electron shell + hosted web client) discovers servers,
signs in, remembers sessions, maintains realtime events, and how that maps to Emby External
Launcher's existing connection subsystem. Evidence tags as in `00-Research-Overview.md`.

## 1. Server discovery (`[SRC-ELEC]` + `[SRC-WEB]`)

1. **LAN broadcast (Electron native bridge).**
   - Frontend module `serverdiscovery/serverdiscovery.js` (AMD) calls
     `POST electronserverdiscovery://findservers?timeout=<ms>` via XHR.
   - `main.js` `registerServerdiscovery()` dispatches `findservers` to
     `serverdiscovery-native.js` `findServers(timeoutMs, callback)`.
   - Native code creates a UDP4 socket, binds an ephemeral port, enables broadcast, sends
     `"who is EmbyServer?"` to `255.255.255.255:7359`, collects JSON replies (expected shape
     `{ Name, Id, Address, EndpointAddress? }`), sets `EndpointAddress` from the UDP packet
     source address, and returns the JSON array when the timeout expires. `[SRC-ELEC]`
   - Windows host also ships a `NetworkManager.cs` (local IP enumeration etc.) but no UDP
     discovery in the C# code (`TheaterServer` only handles its HTTP paths). `[SRC-WIN]`
   - Launcher comparison: `Planned Features/Progess.md` marks "Emby Connect sign-in", "offline
     caching" etc. as future; no UDP discovery currently exists in `EmbyLauncher.Core` (source
     grep found no `7359`/`UdpClient`). This is a gap.

2. **Manual address.** Startup route `#!/startup/manualserver.html` (`startup/manualserver.js`)
   lets the user enter a server URL; `connectionmanager.js` validates/normalizes addresses
   (`addApiClient`, `normalizeAddress`, `serverAddress` requires `http` prefix in `apiclient.js`)
   and `findServers()` in `connectionmanager.js` combines found servers with saved credentials.
   The local server `http://localhost:8096` was auto-selected during `[RUNTIME]` (sign-in route
   for the local server appeared without manual entry).

3. **Saved servers.** `credentials.js` stores a JSON document under application storage key
   **`servercredentials3`** containing `{ Servers: [...] }` where each server record includes
   `Id`, `Name`, `ManualAddress`, `LocalAddress`, `RemoteAddress`, `AccessToken`, `UserId`,
   `Users`, `ExchangeToken`, `DateLastAccessed`, `IsLocalServer`, `ManualAddressOnly`,
   `ConnectServerId`, `LastConnectionMode`, `WakeOnLanInfos` (verified by
   `Credentials.prototype.addOrUpdateServer`). It is stored via `servicelocator.appStorage`
   (see `Backend/Caching-and-Storage.md`) `[SRC-WEB]`. Tokens are persisted in this local storage
   record by the web client — a security-relevant behavior; the launcher keeps its own secrets
   in DPAPI `secrets.dat` instead.

4. **Wake-on-LAN.** Saved-server records may include `WakeOnLanInfos` (MAC/address/port). The
   Electron bridge `wakeonlan.js` → `electronwakeonlan://wakeserver?macaddress=..&address=..&port=..`
   sends a UDP magic packet (`wakeonlan-native.js`). `connectionmanager.js` exposes wake helpers
   (grep `wakeOnLan` in connectionmanager/apiclient). `[SRC-ELEC]` `[SRC-WEB]`

## 2. Authentication flows (`[SRC-WEB]`)

### 2.1 Username/password (manual login)

- Route `#!/startup/manuallogin.html?serverId=<id>&user=<username>` — observed in `[RUNTIME]`,
  heading "Sign in to <server name>", fields `Username` (prefilled), `Password`, buttons
  `Sign In`, `Cancel`, links `Forgot Password?`, `Change Server`, note: "After signing in, you
  can use the app settings to configure the startup behavior to remember login, sign in as a
  specific user, or always show the login screen."
- `apiClient.authenticateUserByName(name, password)` → `POST Users/authenticatebyname` with
  body `{ "Username": name, "Pw": password }` (JSON). Response is an authentication result
  (`User`, `AccessToken`, `ServerId`, `SessionInfo`) — verified by method implementation in
  `apiclient.js` (calls `saveUserInCache(instance, result.User, true)` then triggers
  `instance.onAuthenticated` hook).
- `connectionmanager.js` `onAuthenticated` stores server credentials (access token, user id,
  server name/id/addresses) in the `servercredentials3` record and connects the API client to
  the new server. `onConnectUserSignIn` is used for Emby Connect.

### 2.2 User selection / public users

- `getPublicUsers()` → `GET users/public`; `getPublicUsersQueryResult(query)` fetches it and
  applies client-side `StartIndex`/`Limit`, setting user properties (`setUsersProperties`).
  Startup selects a server and lists users from this public endpoint. The runtime observed
  route `manuallogin.html?...&user=<local user>` — the username was prefilled from the public user list
  for the local server. `[RUNTIME]` `[SRC-WEB]`
- `getCurrentUser()` → `getUser(currentUserId)`. `getUser(id, enableCache)` uses `Users/{id}`.

### 2.3 Emby Connect

- Startup routes `/startup/connectlogin.html`, `/startup/connectsignup.html` exist.
- `connectionmanager.js` uses Emby Connect service base `https://connect.emby.media/service/`
  (`getConnectUrl(handler)`): user lookup `user?id=...` with headers `X-Application`,
  `X-Connect-User-Token` (seen in `ensureConnectUser` excerpt), PIN exchange route
  `pin/authenticate` (`exchangePin`, `pin`), etc.
- App host advertises `connectsignup` feature (`apphost.js`). The official C# snapshot includes
  `ConnectServiceApi` (`ConnectServiceApi.cs`), but the current Emby External Launcher does
  not use it (`Planned Features/Planned Implementation.md` §14 lists Emby Connect as future).
- No connect flow was executed in this research.

### 2.4 API key / token auth (official C# client in current launcher)

The reference web client does not show an API-key sign-in screen; API keys are a server admin
feature (`/apikeys` route, `createApiKey()` → `POST Auth/Keys`; `GET Auth/Keys`, delete
`POST Auth/Keys/{key}/Delete` via `SessionsServiceApi`). The current launcher supports API keys
and saved tokens directly through the official C# authenticators:

- `EmbyApiKeyAuthenticator` sends `X-Emby-Token: <api key>` (`Client/Authentication/EmbyApiKeyAuthenticator.cs`).
- `EmbyPasswordAuthenticator` calls `POST /Users/AuthenticateByName` via generated
  `UserServiceApi.PostUsersAuthenticatebyname` (`Client/Authentication/EmbyPasswordAuthenticator.cs`).
- `EmbyKnownTokenAuthenticator` restores a saved access token (`X-Emby-Token`).
- Current launcher identity rule (`README.md`, `Progess.md` A.3, `Services/EmbyApiClient.cs`
  `ResolveUserAsync`): stored user id → exact username match → only user on server → UI selection;
  never assume the first user of several. This is a launcher-specific improvement over simply
  relying on the web client's public-user list.

## 3. Request authentication details

### Web client (`apiclient.js`) `[SRC-WEB]`

- `setAuthorizationInfoIntoRequest(request, includeAccessToken)` builds a query string from:
  `X-Emby-Client` = app name, `X-Emby-Device-Name`, `X-Emby-Device-Id`, `X-Emby-Client-Version`,
  `X-Emby-Token` = access token (unless excluded), `X-Emby-Language` = current locale. These are
  appended to the request URL (not set as HTTP headers in this path).
- `fetchhelper.js`: uses `fetch(request.url, { method, headers: {accept:"application/json", ...},
  credentials:"same-origin", body })`. Form-like data uses `application/x-www-form-urlencoded`;
  JSON requests set `Content-Type: text/plain` plus `reqformat=json` query parameter.
- WebSocket: `new WebSocket(url)` where URL is `ws(s)://<server>/embywebsocket?api_key=<token>&deviceId=<deviceId>&X-Emby-Language=<locale>`;
  if server path ends with `/emby`, socket path is resolved via `getUrl("embywebsocket")`.
  Incoming messages are parsed and events dispatched (see `Backend/WebSocket-and-Events.md`).
- Image/stream URLs carry `api_key` or the auth query values (that is how `<img>` and `<video>`
  requests authenticate). Media URLs can be composed with server-provided `DirectStreamUrl` /
  `TranscodingUrl` that already contain credentials.
- `ensureWebSocket()` is called by `reportPlaybackStart`: starting playback opens the WebSocket
  so the server can send remote control `Play`/`Playstate` commands.

### Official C# client / launcher `[SRC-API]`

- Authenticators add `X-Emby-Authorization` (MediaBrowser scheme token/client/device/version) or
  `X-Emby-Token` depending on authenticator; verified in
  `src/Emby.ApiClient/Client/Authentication/EmbyAuthInfo.cs`,
  `EmbyApiKeyAuthenticator.cs`, `EmbyKnownTokenAuthenticator.cs`, `EmbyPasswordAuthenticator.cs`.
- The launcher's `EmbyApiClient` holds the current token for URL composition
  (`TokenForUrl`) and appends `api_key` in media/image URLs; logs redact it.

## 4. Server identity and session lifecycle

| Concern | Reference behavior | Launcher behavior (current) |
| --- | --- | --- |
| Server identity | `getPublicSystemInfo()` `GET System/Info/Public`; `serverId()` used to key API clients (`getApiClient(serverId)`) | `ConnectionManager` per-profile `EmbyApiClient`, `ServerId`/`ServerName`/`ServerVersion` persisted in `ServerProfile` |
| Multi-server | `connectionmanager.js` keeps API clients by server id; `apphost.supports('multiserver')` advertised; settings drawer has "Change Server"/"Change User"; web client supports multiple saved servers | `ConnectionManager` has one active profile at a time with per-profile client reused/rebound; multiple saved profiles in `settings.json` |
| Session start | API client calls `onAuthenticated`; `reportPlaybackStart` ensures WebSocket; sessions register capabilities (C# `SessionsServiceApi.PostSessionsCapabilities(Full)`) | Launcher uses official client auth; `WebSocketManager` connects after connect; playback session reporting handled by `PlaybackSessionManager` |
| Logout | `apiClient.logout()` → `POST Sessions/Logout`; clears auth info, closes WebSocket | `ConnectionManager.DisconnectAsync(revokeToken, clearSecrets)`; optional revoke; `ConnectionManager` teardown before connecting elsewhere |
| Remote logout / 401 | API returns 401 → `Unauthorized` event in official client; WebSocket closed/denied | Launcher raises `Unauthorized` and maps auth issues to `ConnectionStatus`; `WebSocketManager` detects 401 (`IsUnauthorized`) — `Progess.md` B notes `ConnectionManager` does not yet subscribe `AccessDenied` |
| Token expiry / offline | `connectionmanager.js` falls back between `LocalAddress`/`RemoteAddress`/`ManualAddress` via `onNetworkChanged` and retries address list | Launcher distinguishes `InvalidCredentials` vs `ServerUnreachable` and `ReconnectAsync`; background REST revalidation remains planned (`Progess.md` B/C) |
| "Remember login" | Startup settings (`welcome_settings`, app settings) configure remembered user/token; stored in `servercredentials3` | `ServerProfile.RememberCredentials`; `SettingsManager` DPAPI store |

## 5. Startup connection flow as a state machine

```
No credentials
  splash → welcome → welcome_settings (TV mode toggle if displaymode supported)
        → selectserver ──(LAN UDP 7359 / saved servers / manual)──▶ manualserver (manual URL)
              └─ choose server ─▶ public users list ─▶ manuallogin (username prefilled)
                     ├─ Sign In  ──POST /Users/authenticatebyname──▶ token + user  ─▶ /home
                     ├─ Cancel / Change Server ─▶ selectserver
                     ├─ Forgot Password? ─▶ /startup/forgotpassword.html
                     └─ Emby Connect link ─▶ connectlogin / connectsignup
Saved token for server
  start → probe server (LocalAddress / RemoteAddress / ManualAddress) → reuse token → /home
Token rejected (401)
  → clear/replace credentials for that server → manual login or server select
Server unreachable
  → keep credentials; try other addresses / WakeOnLan; show connection error (not "wrong password")
```

`[SRC-WEB]` for routes, `[RUNTIME]` for the observed welcome → local server → manual login path.
The exact decision logic in `connectionmanager.js` was inspected by symbol search only
(`findServers`, `getConnectUrl`, `ensureConnectUser`, `onAuthenticated`) — labeled `[INFERRED]`
where flow details exceed the excerpt.

## 6. Security observations (do not copy)

- The hosted web client stores tokens in local storage/`servercredentials3` and puts them in
  query strings for media and even many API calls (`X-Emby-Token` appended by
  `setAuthorizationInfoIntoRequest`). It also passes `api_key` to WebSocket. Any URL logging must
  be treated as credential exposure.
- Emby Connect uses `https://connect.emby.media/service/`; treat connect tokens as secrets.
- Electron shell disables web security and loads remote code. The launcher must not adopt this.

## 7. Implementation Blueprint for Emby External Launcher

- **Keep the official-client auth path** (`EmbyApiKeyAuthenticator`, `EmbyPasswordAuthenticator`,
  `EmbyKnownTokenAuthenticator`) and the identity resolution order in `EmbyApiClient.ResolveUserAsync`.
- **Add LAN discovery service** in `EmbyLauncher.Core` (e.g., `ServerDiscoveryService`):
  UDP broadcast `"who is EmbyServer?"` to port 7359 with a timeout (default per call, e.g. 2–3 s),
  parse responses into `{Name, Id, Address, EndpointAddress}`; de-duplicate by `Id`/address;
  surface in `SetupViewModel` as "Find servers on network" with manual URL still available.
  Tests must use a local UDP listener stub to verify packet format and timeout behavior.
- **Add realtime auth failure handling:** subscribe to `WebSocketManager.AccessDenied` in
  `ConnectionManager` and clear the profile's token state / show re-auth like a REST 401
  (already listed in `Planned Features/Planned Implementation.md` §4).
- **Preserve per-profile secrets in DPAPI**; never adopt the web client's `localStorage`
  plaintext-token model. Ensure `VlcHttpPassword` moves into `secrets.dat` (see `Progess.md` A.12/security).
- **Do not implement Emby Connect yet** unless explicitly approved; it is listed as future in
  `Planned Implementation.md` §14. If implemented, use `ConnectServiceApi` from the vendored client
  and a dedicated secret store entry for Connect tokens.
- **Startup UX parity:** `SetupViewModel` should show (a) network discovery results, (b) saved
  profiles with verification state, (c) auth method choice (API key / username+password /
  saved token), (d) user selection when a server-level credential doesn't identify one user,
  (e) clear distinction of unreachable vs invalid credentials. Much of this already exists
  (`SetupView`, `SetupViewModel`); add discovery and align messages with `Pages/Startup/*`.
- **Acceptance tests:** UDP discovery packet/timeout; failed password vs offline classification
  (protocol stub + live read-only); saved-profile restore; multi-user selection; WebSocket
  `AccessDenied` → UI state; no secret in logs/URLs copied to clipboard.
