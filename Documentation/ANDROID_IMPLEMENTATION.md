# Android Implementation Contract — Emby Remote Control

**Project:** Emby External Launcher (Windows Desktop, .NET 8 / WPF)  
**Receiver:** Desktop (Windows) — hosts the remote service and receives authenticated Android input.  
**Controller:** Android — discovers, pairs, and sends commands.  
**Protocol reference:** `Documentation/remote-protocol.json` (machine-readable schema and examples)  
**Status:** Matches the real implemented desktop protocol exactly. No hypothetical endpoints.

---

## 1. Architecture

| Role | Responsibility |
|------|----------------|
| **Desktop (Receiver)** | Hosts an in-process TCP HTTP + WebSocket service (default port 8765), pairs Android controllers, authenticates input, translates whitelisted commands into desktop playback/system actions, and serves a low-resolution live preview. |
| **Android (Controller)** | Discovers the desktop on the LAN (UDP probe or QR scan), pairs (PIN or Emby account), connects over WebSocket, sends keyboard/mouse/trackpad/playback commands, and renders playback state returned by the receiver. |

**Direction:** Android discovers and pairs; the desktop hosts and receives. The desktop never initiates connections to Android.

**No desktop-side controller functionality:** The desktop is purely a receiver. There is no desktop-side "remote controller" that sends commands to Android. Duplicate services (e.g. a separate Node receiver EXE) are removed; the single in-process `EmbyRemoteServer` handles everything.

---

## 2. Network Addresses & Ports

- **Default port:** `8765` (configurable in `RemoteSettings.Port`).
- **Default bind:** `127.0.0.1` (loopback only). LAN access is an explicit opt-in (`RemoteSettings.LanAccessEnabled`), which binds `0.0.0.0` and **requires TLS**.
- **WebSocket:** `ws://<address>:<port>/ws` (or `wss://` when TLS is enabled), RFC 6455 over the same TCP listener.
- **UDP discovery:** The same port `8765` answers UDP probes. Android broadcasts `"who is EmbyLauncherRemote?"` on the LAN; the desktop replies with non-secret service metadata.

---

## 3. LAN Discovery (Automatic)

Android broadcasts the discovery probe on the local network:

- **Probe payload (UTF-8):** `who is EmbyLauncherRemote?`
- **Sent to:** UDP port `8765`, broadcast/any interface.
- **Reply (JSON):** non-secret service metadata only — no credentials, no tokens.

Example reply:

```json
{
  "service": "emby-launcher-remote",
  "version": "1.0.0",
  "id": "<stable per-install instance id>",
  "name": "<Windows machine name>",
  "port": 8765,
  "protocol": 2,
  "tls": false,
  "auth": ["emby","token","pin"]
}
```

Android parses `id`, `name`, `port`, `tls`, and `auth`, then builds the WebSocket URL `ws://<discovered-ip>:<port>/ws` (or `wss://` when `tls` is true).

**Discovery payload does not include the LAN IP** — Android learns the IP from the UDP reply's sender endpoint, then constructs the connection URL itself. This avoids hardcoded addresses.

---

## 4. QR Code Pairing

The QR code encodes the structured `/api/pairing-info` JSON (not a decorative or bare-address code). It always reflects the active receiver configuration.

**Endpoint:** `GET /api/pairing-info` (no authentication — it contains no credentials; useful only for local discovery).

Example payload:

```json
{
  "protocol": 2,
  "service": "emby-launcher-remote",
  "version": "1.0.0",
  "id": "a1b2c3d4e5f6...",
  "name": "DESKTOP-PC",
  "address": "192.168.1.42",
  "port": 8765,
  "scheme": "http",
  "url": "http://192.168.1.42:8765",
  "tls": false,
  "certificateFingerprint": null,
  "authModes": ["emby","token","pin"],
  "pairing": {
    "pin": "48291734",
    "pinRegenerable": true,
    "instructions": "Scan this code with the Emby Remote Android app, or enter the address and PIN manually."
  },
  "lanAddresses": ["192.168.1.42"]
}
```

Android should:
1. Scan the QR and parse the JSON.
2. Use `url` (or `address:port` + `scheme`) as the WebSocket address.
3. Show `pairing.pin` to the user for manual fallback.
4. When `tls` is true, record `certificateFingerprint` for TOFU certificate verification.

**PIN regeneration:** The desktop can regenerate the 8-digit PIN at any time (desktop → Settings → Regenerate PIN). The new PIN is persisted to the DPAPI-protected credential store; previous remote sessions are invalidated on next save. The QR and `/api/pairing-info` always return the current PIN.

---

## 5. TLS / Certificate Verification

When LAN access is enabled, the desktop uses TLS 1.2/1.3 with a self-signed X.509 certificate:

- **Subject:** `CN=EMBY External Launcher Remote`
- **Key:** RSA 2048
- **Validity:** 2 years
- **SAN:** `localhost` + all local LAN IPv4 addresses
- **Storage:** PFX protected with Windows DPAPI (CurrentUser) at `credentials/remote-tls.pfx.dat` — never plaintext on disk.

**Android verification (TOFU):** On first TLS connect, Android fetches `/api/pairing-info`, reads `certificateFingerprint` (SHA-256, colon-separated hex), displays it to the user, and requires explicit acceptance before trusting the connection. Subsequent connects compare the presented certificate against the remembered fingerprint.

---

## 6. Authentication & Pairing Handshake

Three auth modes (advertised in `/api/pairing-info` `authModes` and the WebSocket `hello`):

| Mode | How Android authenticates | When allowed |
|------|--------------------------|--------------|
| **emby** | `POST /api/auth` with `{username, password, serverUrl?, deviceName}` or WS `auth {username, password, ...}` | Always; validates against the configured Emby server |
| **pin** | `X-Pairing-Pin` header or WS `auth {pin}` | Loopback only, or TLS, or explicit `AllowInsecureLan` opt-in |
| **token** | `Authorization: Bearer <token>` or WS `auth {token}` | Reconnect/persistence; token issued after a successful emby/pin auth |

**Emby account flow (recommended):**
1. Android sends Emby username + password (optionally the selected `serverUrl`).
2. Desktop validates via the official `EmbyApiClient.AuthenticatePasswordAsync` against the configured Emby server.
3. Desktop requires the authenticated account to match the launcher's active Emby user/server where known (otherwise `FORBIDDEN_USER`).
4. On success, desktop issues an opaque 32-byte base64url remote session token and returns the delegated Emby session (`serverUrl` + `accessToken`) so Android can browse the library securely.
5. Only the SHA-256 hash of the token is persisted (30-day expiry); the bearer token and password are never logged or stored plaintext.

**Brute-force protection:** Max 10 auth failures per remote address per 5-minute window; beyond that, HTTP `429 RATE_LIMITED`. WebSocket auth has a 6-second timeout before the server closes the connection.

**Session lifecycle:**
- Connect → WebSocket → read `hello` → send `auth` → read `ready` (contains `token`, `commands`, `playback`, `target`).
- Persist `token` in EncryptedSharedPreferences/Keystore for reconnect.
- Reconnect: send `auth {token}`. On `AUTH_EXPIRED`, re-authenticate via PIN or Emby credentials.
- Logout: `POST /api/logout` or WS `logout {token}` revokes the session.

---

## 7. WebSocket Protocol

Connect to `ws://<address>:<port>/ws` (or `wss://`). After the HTTP upgrade, the server sends `hello`. The client must authenticate before sending any other message.

### Client → Server messages

```json
{ "type": "auth", "username": "alice", "password": "secret", "deviceName": "Pixel 7" }
{ "type": "auth", "pin": "48291734", "deviceName": "Pixel 7" }
{ "type": "auth", "token": "<opaque-session-token>" }
{ "type": "status" }
{ "type": "ping" }
{ "type": "bindings" }
{ "type": "command", "id": "cmd-1", "command": "play.toggle" }
{ "type": "mouse", "id": "mv1", "action": "move", "dx": 12, "dy": -4 }
{ "type": "mouse", "id": "mw1", "action": "wheel", "delta": -120 }
{ "type": "playerSettings", "id": "ps1" }
{ "type": "setPlayerSettings", "id": "ps2", "settings": { "enabled": true, "preferredPlayer": "PotPlayer" } }
{ "type": "playItem", "id": "pi1", "itemId": "library-1", "queueItemIds": ["library-0","library-1"] }
{ "type": "logout", "token": "<token>" }
```

### Server → Client messages

```json
{ "type": "hello", "service":"emby-launcher-remote","version":"1.0.0","pinRequired":false,"tls":false,"authModes":["emby","token","pin"] }
{ "type": "ready", "authMode":"emby", "token":"...", "expiresAt":"...", "user":{...}, "server":{...}, "emby":{...}, "commands":{...}, "target":{...}, "playback":{...} }
{ "type": "error", "code":"AUTH_REQUIRED|AUTH_FAILED|AUTH_EXPIRED|RATE_LIMITED|BAD_REQUEST|UNKNOWN_COMMAND|QUEUE_BUSY|SERVER_SHUTDOWN|DEVICE_DISCONNECTED", "message":"..." }
{ "type": "pong", "time": <unix ms> }
{ "type": "bindings", "commands": {...} }      // pushed when key bindings change
{ "type": "result", "id":"cmd-1","ok":true,"command":"play.toggle","label":"Play / Pause","shortcut":"Space",... }
{ "type": "mouseResult", "id":"mv1","ok":true,"action":"move" }
{ "type": "status", "target":{...}, "playback":{...} }  // periodic unsolicited on playback change
```

### Rate limiting (server-enforced)
- General messages: 45 tokens, refill 30/s.
- Mouse messages: separate bucket, 240 tokens, refill 180/s.
- Exceeding → `RATE_LIMITED` error.

---

## 8. Command Whitelist (Input Translation)

Android sends **stable logical command IDs only** — never raw key codes, text, URLs, shell commands, or paths. Uppercase aliases (e.g. `PLAY_PAUSE`, `NEXT_CHAPTER`) resolve to canonical IDs. The desktop resolves each ID against the user's saved Windows key bindings and injects them via `SendInput` into the foreground application; when the launcher is the foreground media player, transport commands drive the in-app player directly.

| Category | Command IDs |
|----------|-------------|
| Navigation | `nav.back`, `nav.backAlt`, `nav.forward`, `nav.home`, `nav.scrollUp`, `nav.scrollDown`, `nav.end` |
| Playback | `play.toggle`, `play.toggleAlt`, `play.selected`, `play.stop`, `play.previous`, `play.next`, `play.rewind`, `play.fastForward`, `play.skipBackward`, `play.skipForward`, `play.rewindArrow`, `play.fastForwardArrow` |
| Chapters | `chapter.previous`, `chapter.next` |
| Audio | `volume.up`, `volume.down`, `volume.mute`, `volume.muteAlt`, `play.audio`, `play.subtitle` |
| Display | `play.fullscreen` |

**Mouse/trackpad actions:** `move`, `leftClick`, `rightClick`, `doubleClick`, `middleClick`, `leftDown`, `leftUp`, `rightDown`, `rightUp`, `wheel`. These are injected into the foreground window via native Windows mouse input; held buttons are released on disconnect/server stop.

**Duplicate/stale handling:** The server serializes commands (max 30 queued), ignores duplicate `auth` after authentication, and releases held mouse inputs on WebSocket disconnect.

---

## 9. Message Schemas & Examples

### Pairing info (QR)
```json
GET /api/pairing-info
→ { "ok": true, "pairing": { "protocol":2, "service":"emby-launcher-remote", "version":"1.0.0", "id":"...", "name":"DESKTOP-PC", "address":"192.168.1.42", "port":8765, "scheme":"http", "url":"http://192.168.1.42:8765", "tls":false, "certificateFingerprint":null, "authModes":["emby","token","pin"], "pairing":{"pin":"48291734","pinRegenerable":true}, "lanAddresses":["192.168.1.42"] } }
```

### Discovery reply
```json
UDP reply: { "service":"emby-launcher-remote","version":"1.0.0","id":"...","name":"DESKTOP-PC","port":8765,"protocol":2,"tls":false,"auth":["emby","token","pin"] }
```

### Emby auth
```json
POST /api/auth
{ "username":"alice","password":"secret","deviceName":"Pixel 7" }
→ 200 { "ok":true,"token":"<opaque>","expiresAt":"...","authMode":"emby","user":{"id":"...","name":"alice"},"server":{"id":"..."},"emby":{"serverUrl":"http://...","accessToken":"<emby-token>","userId":"...","serverId":"..."},"commands":{...},"target":{...},"playback":{...} }
```

### WebSocket command
```json
→ { "type":"command","id":"cmd-1","command":"play.toggle" }
← { "type":"result","id":"cmd-1","ok":true,"command":"play.toggle","label":"Play / Pause","shortcut":"Space","target":{"detected":true,"title":"Emby External Launcher","process":"EmbyLauncher.App.exe"},"playback":{"hasMedia":true,"isPlaying":true,"title":"Movie","positionSeconds":120.5} }
```

### WebSocket mouse
```json
→ { "type":"mouse","id":"mv1","action":"move","dx":12,"dy":-4 }
← { "type":"mouseResult","id":"mv1","ok":true,"action":"move" }
```

---

## 10. Kotlin-Compatible Data Models

```kotlin
data class RemotePairingInfo(
    val protocol: Int,
    val service: String,
    val version: String,
    val id: String,
    val name: String,
    val address: String,
    val port: Int,
    val scheme: String,
    val url: String,
    val tls: Boolean,
    val certificateFingerprint: String?,
    val authModes: List<String>,
    val pairing: RemotePairing,
    val lanAddresses: List<String>
)
data class RemotePairing(val pin: String, val pinRegenerable: Boolean, val instructions: String)

data class RemoteDiscovery(
    val service: String, val version: String, val id: String, val name: String,
    val port: Int, val protocol: Int, val tls: Boolean, val auth: List<String>
)

data class RemoteAuthRequest(
    val username: String?, val password: String?, val serverUrl: String?,
    val client: String?, val deviceName: String?, val pin: String?, val token: String?
)

data class RemoteCommand(val id: String, val command: String)
data class RemoteCommandResult(
    val id: String, val ok: Boolean, val command: String, val label: String,
    val shortcut: String, val target: RemoteTarget, val playback: RemotePlayback,
    val code: String?, val message: String?
)

data class RemoteMouse(val id: String, val action: String, val dx: Int, val dy: Int, val delta: Int)
enum class RemoteMouseAction {
    MOVE, LEFT_CLICK, RIGHT_CLICK, DOUBLE_CLICK, MIDDLE_CLICK,
    LEFT_DOWN, LEFT_UP, RIGHT_DOWN, RIGHT_UP, WHEEL
}

data class RemotePlayback(
    val hasMedia: Boolean, val isPlaying: Boolean, val isPaused: Boolean, val isAudio: Boolean,
    val canSeek: Boolean, val positionTicks: Long, val durationTicks: Long,
    val positionSeconds: Double, val durationSeconds: Double, val volume: Int, val isMuted: Boolean,
    val itemId: String?, val title: String, val subtitle: String, val mediaType: String?,
    val playbackState: String
)
data class RemoteTarget(
    val detected: Boolean, val title: String, val process: String,
    val minimized: Boolean, val focused: Boolean
)
```

Use Gson/Moshi with `serializeNulls = false`; all nullable fields above are genuinely optional on the wire.

---

## 11. Session Management, Reconnection & Error Handling

**Connect sequence:**
1. Discover via UDP probe or scan QR pairing-info.
2. Open WebSocket `ws://<address>:<port>/ws` (`wss://` when TLS; verify fingerprint first).
3. Read `hello`. Note `authModes` and `pinRequired`.
4. Send `auth {pin}` or `auth {username, password}`.
5. On `ready`, persist the opaque `token` (EncryptedSharedPreferences/Keystore) for reconnect; cache `commands` shortcuts and initial `playback`/`target`.
6. Send `command` / `mouse` / `playItem` as needed; respect local rate limits mirroring the server.

**Reconnect:**
- Resume with `auth {token}`.
- On `AUTH_EXPIRED`: clear the stale token, offer re-pair via saved PIN or re-login via Emby credentials.
- On network interruption: close the WebSocket, wait with backoff, reconnect, re-authenticate. The server releases held mouse inputs on disconnect, so no stuck buttons persist.

**Stale sessions:** The server prunes expired (>30-day) tokens on each validation and at startup. Disconnected WebSockets are removed from the client registry.

**Error handling (Android must handle all):**
| Code | HTTP | Meaning | Android action |
|------|------|---------|----------------|
| `AUTH_REQUIRED` | 401 | No valid session | Show sign-in/pair screen |
| `AUTH_FAILED` | 401 | Bad PIN/credentials | Show error, allow retry |
| `AUTH_EXPIRED` | 401 | Token expired | Clear token, re-authenticate |
| `RATE_LIMITED` | 429 | Too many attempts/commands | Back off and retry later |
| `BAD_REQUEST` | 400 | Malformed/invalid command | Fix client request |
| `UNKNOWN_COMMAND` | 400 | Command id not in whitelist | Remove/ignore the button |
| `QUEUE_BUSY` | 429 | Too many concurrent commands | Slow down |
| `SERVER_SHUTDOWN` | — | Receiver stopping | Show "receiver offline" |
| `DEVICE_DISCONNECTED` | — | Receiver force-disconnected | Show "disconnected by PC" |

---

## 12. Security Requirements

1. **LAN only:** The receiver rejects public/internet addresses; accepts only loopback and private/link-local LAN.
2. **Origin guard:** WebSocket/HTTP `Origin` header must be `appassets.local`, `localhost`, `127.0.0.1`, or `::1`.
3. **TLS for LAN:** Binding to all interfaces (`0.0.0.0`) requires TLS; insecure LAN startup is refused unless `AllowInsecureLan` is explicitly opted in.
4. **PIN brute-force:** Max 10 failures per address per 5 minutes; then `429 RATE_LIMITED`.
5. **No secrets in logs:** Access tokens, passwords, and PINs are never logged; only SHA-256 token hashes are persisted.
6. **Certificate trust (TOFU):** Android displays the SHA-256 fingerprint from `/api/pairing-info` on first connect and requires user acceptance.
7. **No desktop-side controller:** The desktop never sends commands to Android; Android is the sole controller.

---

## 13. Android Implementation Sequence

1. **UDP discovery client:** Broadcast `"who is EmbyLauncherRemote?"` on port 8765; parse the JSON reply (`service`, `id`, `name`, `port`, `tls`, `auth`). Build the WebSocket URL from the reply sender's IP and `port`.
2. **QR scanner:** Scan the pairing QR, parse the `/api/pairing-info` JSON; extract `url`, `address:port`, `scheme`, `tls`, `certificateFingerprint`, `pairing.pin`.
3. **Pairing UI:** Offer (a) scan QR (shows PIN), (b) manual address+port+PIN, (c) Emby username+password against the discovered server.
4. **WebSocket connect:** Open `ws://<address>:<port>/ws` (`wss://` if TLS). On TLS, verify the certificate fingerprint against `/api/pairing-info` before trusting (TOFU).
5. **Auth:** Send `auth`. On `ready`, store the opaque token in EncryptedSharedPreferences/Keystore for reconnect.
6. **Remote UI:** Build the control surface from the `ready` payload — command catalog shortcuts, playback state, target info.
7. **Input:** Send `command`/`mouse` messages; rate-limit locally to match server buckets (45 general / 240 mouse per 30s refill).
8. **Reconnection:** On disconnect or `AUTH_EXPIRED`, clear transient state, offer re-pair via saved PIN or re-login via Emby credentials; release any held touch state.
9. **Credential hygiene:** Never store the Emby password. Store only the opaque remote token and, optionally, the Emby access token returned in the `ready/emby` payload for secure library browsing.

---

## 14. Files

- `Documentation/remote-protocol.json` — Machine-readable protocol schema, endpoints, message schemas, examples, Kotlin models, and security requirements.
- `src/EmbyLauncher.Core/Remote/EmbyRemoteServer.cs` — Desktop receiver: HTTP + WebSocket server, UDP discovery, pairing info endpoint, auth, sessions, command/mouse execution, device disconnect.
- `src/EmbyLauncher.Core/Remote/RemoteCommands.cs` — Command whitelist and aliases.
- `src/EmbyLauncher.Core/Remote/RemoteAuthService.cs` — Emby account authentication.
- `src/EmbyLauncher.Core/Remote/RemoteSessionStore.cs` — Opaque token store (SHA-256 hashes, expiry).
- `src/EmbyLauncher.Core/Remote/RemoteTlsCertificateStore.cs` — DPAPI-protected self-signed TLS certificate.
- `src/EmbyLauncher.Core/Remote/RemoteNetwork.cs` — LAN address/origin guards.
- `src/EmbyLauncher.Core/Remote/RemoteModels.cs` — `RemotePairingInfo`, `RemotePairingInfoPairing` models.
- `src/EmbyLauncher.Core/Services/SettingsManager.cs` — `RegenerateRemotePin()` persistence.
- `src/EmbyLauncher.App/ViewModels/RemoteViewModel.cs` — Desktop Remote UI view model (PIN, QR, devices, disconnect).
- `src/EmbyLauncher.App/Views/RemoteView.xaml` — Premium AMOLED-dark Remote UI.
- `src/EmbyLauncher.Core/Remote/WindowsInputInjector.cs` — Native Windows keyboard/mouse input injection.
