# Connections — Server Discovery

Evidence: `[SRC-ELEC]` `serverdiscovery/serverdiscovery-native.js`,
`serverdiscovery/serverdiscovery.js`, `main.js` (`registerServerdiscovery`,
`electronapphost`/`electronserverdiscovery`), `apphost.js`; `[SRC-WEB]` startup route
`/startup/selectserver.html` (`startup/selectserver.js`), `/startup/manualserver.html`
(`startup/manualserver.js`), `connectionmanager.js` `findServers()`; `[RUNTIME]` the local
Emby Server at `localhost:8096` was selected automatically and produced a sign-in route
(`#!/startup/manuallogin.html?serverId=...&user=...`), though whether discovery came from UDP
or another auto-detect path was not traced live.

## 1. LAN discovery protocol (Electron native bridge)

| Aspect | Verified detail |
| --- | --- |
| Frontend call | AMD `serverdiscovery` (`serverdiscovery/serverdiscovery.js`): `POST electronserverdiscovery://findservers?timeout=<ms>` via XHR; resolves parsed JSON array or rejects on parse/empty/error. |
| Main process dispatch | `main.js` `registerServerdiscovery()` registers string protocol `electronserverdiscovery`; path `findservers` takes `timeout` from query string (`request.url.split('=')[1]`) and calls `serverdiscovery.findServers(timeoutMs, callback)`. |
| Transport | Node `dgram.createSocket({type:'udp4', reuseAddr:true})`; binds ephemeral port; on `listening` sets broadcast and sends Buffer `"who is EmbyServer?"` to `255.255.255.255:7359`; receives messages; timer `timeoutMs` expires → returns JSON array and closes socket. |
| Reply parsing | `JSON.parse(message.toString())`; expects a server object (comment: `Name, Id, Address, EndpointAddress (optional)`); sets `server.EndpointAddress = info.address` (UDP source IP/host) and pushes. Duplicates are not filtered by the native module (caller/connection manager de-dupes `[INFERRED]`). |
| Error handling | Invalid JSON ignored with log; socket creation/bind/send errors still call back with whatever servers collected (empty array on bind failure). |
| Logging | Logs received message raw and parsed JSON to stdout (`console.log`) — no secrets in discovery protocol. |

Server-side protocol (UDP port 7359, request string `"who is EmbyServer?"`, JSON reply) is
documented Emby LAN discovery behavior; the reply fields were verified only from the client
comments/usage. `[SRC-ELEC]` `[SRC-WEB]` (client), server responder `[UNVERIFIED]` (not in
clones; local server likely implements it).

## 2. Saved servers and manual entry

- **Saved servers:** `credentials.js` `servercredentials3` record list (`{ Servers: [...] }`)
  with `Id`, `Name`, `ManualAddress`, `LocalAddress`, `RemoteAddress`, `AccessToken`, `UserId`,
  `Users`, `ExchangeToken`, `DateLastAccessed`, `IsLocalServer`, `ManualAddressOnly`,
  `ConnectServerId`, `LastConnectionMode`, `WakeOnLanInfos` (verified by
  `addOrUpdateServer`). `connectionmanager.js` `findServers()` merges UDP-reachable servers with
  saved credentials and address info (function partially inspected; merging logic `[INFERRED]`).
- **Manual URL:** route `/startup/manualserver.html`; `apiclient.js` `serverAddress(val)`
  requires URLs to start with `http` (throws `"Invalid url"` otherwise); `connectionmanager.js`
  `normalizeAddress` normalizes scheme/host; `apiclient.js` knows Emby legacy prefixes `/emby`
  and `/mediabrowser` as well as server-root deployments (base URL handling in `getUrl`).
  Public server info `GET System/Info/Public` verifies the address and yields server `Id`,
  `Name`, `Version` (used to de-dupe/name).
- **Wake-on-LAN:** `connectionmanager.js` `findServers()`/WOL helpers use server `WakeOnLanInfos`
  (MAC/address/port); Electron bridge `electronwakeonlan://wakeserver?macaddress=...&address=...
  &port=...` sends magic packet (6×0xFF + 16×MAC) via UDP. `[SRC-ELEC]` `wakeonlan-native.js`
  `createMagicPacket` verified.
- **Auto-detection observed:** the local server `http://localhost:8096` was picked up by the
  running reference shell without manual entry; sign-in heading showed the server's public name.
  Exact path (UDP broadcast reply / localhost default) not traced → `[INFERRED]`.

## 3. Current launcher (baseline) and gap

- No LAN discovery exists in `EmbyLauncher.Core` (no UDP code / port 7359 found). Setup requires
  the user to type a server URL (or pick a saved profile) in `SetupView`; URL validation is in
  `EmbyApiClient.NormalizeUrl/TryValidateUrl` (scheme/host checks, optional path prefix).
- Saved profiles exist in `SettingsManager` (`AppSettings.Profiles`), see
  [Connection-Persistence](Connection-Persistence.md).

## Implementation Blueprint for Emby External Launcher

- **New service `ServerDiscoveryService` (`src/EmbyLauncher.Core/Services/ServerDiscoveryService.cs`):**
  - `Task<IReadOnlyList<DiscoveredServer>> DiscoverAsync(TimeSpan timeout, CancellationToken ct)`;
    UDP4 socket bound to ephemeral port, `EnableBroadcast = true`, send `"who is EmbyServer?"`
    (UTF-8 bytes) to `255.255.255.255:7359` (allow override/broadcast address for tests and
    multi-NIC; optionally also send to each local subnet broadcast address), collect replies
    until timeout/cancel; parse JSON `{Name, Id, Address, EndpointAddress?}`; set
    `EndpointAddress` to UDP source address (replace `Address` host with source IP while keeping
    port as returned, matching native code intent); de-duplicate by `Id`, prefer reachable
    address; tolerate malformed JSON; log summary (no secrets).
  - `record DiscoveredServer(string Name, string Id, string? Address, string? EndpointAddress)`.
- **`EmbyApiClient`:** helper `ProbeServerAsync(url)` using `GET /System/Info/Public` (already
  `GetPublicSystemInfoAsync` via generated `SystemServiceApi.GetSystemInfoPublic`) to confirm
  the server and obtain `Id`/`Name`/`Version` before adding a profile.
- **`SetupViewModel`/`SetupView`:** add "Find servers on network" button and a results list
  (`ObservableCollection<DiscoveredServer>`) with name, address, version (after probe); clicking
  a result fills the URL field / opens sign-in; keep manual URL entry always available; show
  "No servers found" after timeout; cancel discovery on view leave; disable button while
  scanning. Add "Wake server" only if server info returns WOL data (optional future).
- **Testability:** make broadcast endpoint/port injectable (`ServerDiscoveryService` constructor
  options) so a test binds a local UDP listener on a known port/loopback, asserts the exact
  probe payload, replies with a JSON server, and asserts parsing/timeout/cancel/de-dup.
- **Acceptance tests:** unit tests with local UDP stub; timeout returns empty list without
  throwing; malformed replies ignored; broadcast disabled/firewall failure handled gracefully
  with error message; discovered server can be added as profile and connected.
