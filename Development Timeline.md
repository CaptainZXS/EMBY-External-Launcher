# Development Timeline — Emby External Launcher

Permanent implementation tracking record. Reference behavior: `EMBY Theater APP REA Invastigation Docs/`
(read-only). Actual implementation truth: `src/` + `Planned Features/Progess.md` (section I has the
full detailed record of the 2026-12-20 connection task).

Status values: `NOT INVESTIGATED`, `PENDING`, `IN PROGRESS`, `PARTIALLY COMPLETE`, `IMPLEMENTED`,
`VERIFIED`, `BLOCKED`, `NOT REQUIRED`.

## A. Project Development Overview

- Current stage: real Emby connection / login / API / metadata / library repair completed
  (2026-12-20); remaining items below.
- Last development update: 2026-12-20.
- Latest successful Debug build: `dotnet build EmbyExternalLauncher.slnx -c Debug` — 0 warnings,
  0 errors (2026-12-20).
- Latest test status: default `148 passed, 0 failed`; `EMBY_TEST_SAVED_PROFILE=1` `166 passed, 0 failed`;
  with `EMBY_TEST_LIVE_CONNECT=1` `167 passed, 0 failed`.
- Debug executable: `artifacts\debug\EmbyLauncher.App.exe` (built by `Start Emby Client DEV.bat`).
- Baseline note: `AGENTS.md` was not present in the repository root; working rules are in
  `Planned Features/Instruction.md` and were followed together with the master instructions.

## B. Implementation Status Dashboard

| Feature / Area | Backend Status | Frontend Status | Reference Comparison | Testing | Overall Status |
|---|---|---|---|---|---|
| Emby Connect account sign-in | VERIFIED (stub) / live endpoint probe | VERIFIED (view model + layout smoke) | Matches documented connect.emby.media flow; live casing fallback added | Stub tests + live invalid-credential probe; real-account live sign-in not performed | IMPLEMENTED |
| Emby Connect linked servers & direct exchange | VERIFIED (stub) / live route probe | VERIFIED (smoke) | Matches `service/servers?userId=` + server `GET /Connect/Exchange` | Stub full flow + live 401 route probe | IMPLEMENTED |
| Manual server connection | VERIFIED | VERIFIED (smoke) | Host/port/URL/base path/HTTPS + private LAN HTTP policy | Stub + live saved profile + live app launch | VERIFIED |
| LAN server discovery (UDP 7359) | VERIFIED (loopback UDP stub) | VERIFIED (smoke/layout) | Documented `"who is EmbyServer?"` broadcast probe | UDP stub payload/parse/timeout tests; real LAN device reply not observed | IMPLEMENTED |
| Server identification / verification | VERIFIED | VERIFIED | Rejects non-Emby before credentials | HTML non-Emby stub + live Emby | VERIFIED |
| Authentication (password / key / token / Connect exchange) | VERIFIED | VERIFIED | Official authenticators + generated exchange API | Stub + live API key + live Connect route probe | VERIFIED |
| Token/session management & persistence | VERIFIED | VERIFIED | DPAPI bundle + reserved Connect session key; atomic writes | Tests + settings.json token scan | VERIFIED |
| API communication | VERIFIED | VERIFIED | Official generated services, per-profile client, pooled cloud HttpClient | Stub + live | VERIFIED |
| Metadata/artwork | VERIFIED (existing) | VERIFIED (existing) | Real server metadata, tag-keyed image cache | Live smoke | VERIFIED |
| Library retrieval/navigation | VERIFIED (existing) | VERIFIED (existing) | Views/items/seasons/episodes/music/search/paging | Stub + live | VERIFIED |
| Homepage server sections | VERIFIED | VERIFIED (live app log) | `HomeSections` + `Sections/{id}/Items`, Next Up, Latest (Emby ≥ 4.10.0.4) | Stub + live server (5 sections loaded in app run) | VERIFIED |
| Connection error handling & cancellation | VERIFIED | VERIFIED | Distinct TLS/DNS/timeout/refused/not-Emby/not-linked/forbidden | Stub + HTML stub + cancellation test | VERIFIED |
| Emby Connect sign-up / PIN linking | NOT INVESTIGATED | NOT INVESTIGATED | Out of scope for this task | Not tested | NOT REQUIRED (this task) |

## C. Issue Register

| Issue ID | Area | Expected reference behavior | Previous behavior | Change | Priority | Impl. Status | Verification |
|---|---|---|---|---|---|---|---|
| CONN-001 | Emby Connect sign-in | `POST connect.emby.media/service/user/authenticate` form `nameOrEmail`/`rawpw`, header `X-Application` | Not implemented | `EmbyConnectService.SignInAsync` (+ live case fallback `user/Authenticate`) | High | IMPLEMENTED | Stub + live invalid-credential probe; real account not tested |
| CONN-002 | Emby Connect servers/exchange | `GET service/servers?userId=` + server `GET /Connect/Exchange` → `LocalUserId` + `AccessToken` | Not implemented | `EmbyConnectService.GetServersAsync`; `EmbyApiClient.AuthenticateConnectExchangeAsync` using generated `ConnectServiceApi` | High | IMPLEMENTED | Stub full flow + live route probe |
| CONN-003 | Connect persistence | Connect tokens stored securely; exchange key retained | Not implemented | DPAPI bundle fields + reserved session entry | High | IMPLEMENTED | Stub restore + token scan |
| CONN-004 | Address parsing | Bare host, host:port, URL, :443/:8920 https, path prefix | `host:port` double-port bug | `ServerAddress` + `SetupViewModel.EffectiveUrl` | High | VERIFIED | Unit + view-model checks |
| CONN-005 | Preflight before credentials | Probe `System/Info/Public`, reject non-Emby | Password sent before probe | Anonymous preflight in all auth methods + `ConnectionManager` | High | VERIFIED | HTML stub (0 auth posts) + live |
| CONN-006 | LAN discovery | UDP 7359 `"who is EmbyServer?"` | Not implemented | `ServerDiscoveryService` + Setup UI list | Medium | IMPLEMENTED | Loopback UDP stub; real LAN reply not observed |
| CONN-007 | Error classification | TLS/DNS/timeout/refused/not-Emby/forbidden distinct | Generic/partial | `NetworkErrors`, new `AuthIssue`/`ConnectionStatus` values, UI labels | High | VERIFIED | Tests + live |
| CONN-008 | Cancellation + stage text | Cancel attempts, show real stage | No cancel | CTS-based Cancel command + stage messages | Medium | VERIFIED | Cancellation test + code |
| CONN-009 | Connect restore/reconnect | Restore saved session; re-exchange expired local token | Not implemented | `RestoreAsync` connect fallback + `ReconnectViaStoredConnectAsync` | High | IMPLEMENTED | Stub restore/re-exchange tests |
| CONN-010 | Duplicate connect shortcut | Validate supplied secret | Returned success for any secret | Probe/active verify with secret match | Medium | VERIFIED | Stub wrong/right secret tests |
| CONN-011 | WebSocket AccessDenied | Session expiry from WS 401 | Not subscribed | `OnWebSocketAccessDenied` → `OnApiUnauthorized` (established session only) | Medium | VERIFIED | Code + stub WS 400 no false expiry |
| HOME-001 | Server home sections | `Users/{id}/HomeSections` + `/Sections/{id}/Items`, Next Up, Latest | Fixed five local sections | `DashboardViewModel` server sections + fallback; new API wrappers | High | VERIFIED | Stub + live server/app run |
| UI-001 | Connection UI | Emby Connect panel, server picker, discovery, cancel, stage | Manual-only editor | `SetupView.xaml(.cs)` + `SetupViewModel` | High | VERIFIED (smoke) | WPF layout smoke + view-model checks; no manual GUI click |
| TEST-001 | Tests | Stub protocol tests for new flows | Legacy auth stub only | +44 checks (stubs + live sections + live connect probe) | High | VERIFIED | 148 default / 166 saved / 167 saved+liveconnect |

## D. Completed Development History

#### Development Entry — 2026-12-20 — Real Emby Connection, Login, API, Metadata & Library Repair

**Issue IDs:** CONN-001…CONN-011, HOME-001, UI-001, TEST-001

**User Request:** Rebuild/fix real Emby server connection, login, API communication, metadata
retrieval and library system; support Emby Connect and manual IP/port connection; make the app a
genuine Emby client.

**Research Documents Consulted:**
- `README.md`, `00-Research-Overview.md`
- `06-Authentication-and-Connections.md`, `Backend/Authentication-Flow.md`
- `Backend/API-Endpoint-Inventory.md`, `Backend/Library-Data-Flow.md`, `Backend/Metadata-and-Artwork.md`, `Backend/Caching-and-Storage.md`
- `Pages/Connections/Server-Discovery.md`, `Server-Connection.md`, `User-Authentication.md`, `Connection-Persistence.md`
- Live evidence: `connectionmanager.js` (`loginToConnect`, `getConnectUrl`, `handleConnectServersResponse`, `addAuthenticationInfoFromConnect`, `normalizeAddress`), `apiclient.js` (`getHomeScreenSections`, `getHomeScreenSectionItems`)

**Original Problem:** Manual-only connection; no Emby Connect sign-in/server discovery/exchange;
no LAN discovery; credentials could be sent to a non-Emby endpoint; double-port URL composition
bug; incomplete TLS/DNS/not-Emby error classification; password verification passed password as
token; duplicate-connect ignored secret; failed logins raised session-expired; WS AccessDenied
unwired; homepage ignored server `HomeSections`; no cancellation/stage text; no Connect persistence.

**Implementation (summary; full detail in `Planned Features/Progess.md` §I):**
- New: `Services/EmbyConnectService.cs`, `Services/ServerAddress.cs`, `Services/ServerDiscoveryService.cs`, `Services/NetworkErrors.cs`, `Models/ConnectModels.cs`.
- Modified: `Services/EmbyApiClient.cs`, `Services/ConnectionManager.cs`, `Services/AuthenticationResults.cs`, `Services/SettingsManager.cs`, `Services/WebSocketManager.cs` (unchanged API, re-used), `Models/Settings.cs`, `ViewModels/AppViewModels.cs`, `Views/SetupView.xaml(.cs)`, `ViewModels/CatalogViewModels.cs`, `App.xaml.cs` (startup logs), `tests/EmbyLauncher.Tests/Program.cs`, `README.md`, `Planned Features/Progess.md`, `Planned Features/Planned Implementation.md` (two checkboxes), this file.
- Not modified: `EMBY Theater APP REA Invastigation Docs/` (read-only), `src/Emby.ApiClient` (vendored official client untouched), LibVLC playback implementation.

**Backend Changes:**
- Emby Connect cloud client (`user/authenticate`, `user?id=`, `servers?userId=`) with `X-Application`, pooled `HttpClient`, secret-free logs; documented request shapes.
- Server exchange via generated `ConnectServiceApi.GetConnectExchange` with exchange-key authenticator (`X-Emby-Token` + Emby authorization/client/device headers) → local access token → `EmbyKnownTokenAuthenticator`.
- Anonymous `System/Info/Public` preflight in all auth methods; cached 30 s; non-Emby rejection; new issues `NotEmbyServer`, `TlsError`, `ServerNotLinked`; new statuses `NotEmbyServer`, `TlsError`, `NotAuthorized`.
- `ConnectionManager`: Connect sign-in/restore/servers/probe/connect, discovery, connect-bound restore with token re-exchange, duplicate-connect secret validation, WS AccessDenied wiring, UI-thread state events, cancellation, stage messages.
- DPAPI credential bundle extended with Connect tokens; global reserved Connect session entry; atomic settings/secrets writes.
- Home API: `GetHomeSectionsAsync`, `GetHomeSectionItemsAsync`, `GetNextUpAsync`, `GetLatestItemsViaLatestAsync`; `GetLatestItemsAsync` now uses `/Items/Latest`.

**Frontend Changes:**
- `SetupView`: Emby Connect / Manual server modes, Emby Connect sign-in & saved-session restore, linked server list with reachability + Connect, refresh/sign-out, manual host/port/HTTPS/base path/username/password/API key/token, LAN discovery list with Use, live stage text, Cancel button; corrected password/Connect secret sync.
- `SetupViewModel`: all corresponding commands/properties, cancellation CTS, saved Connect account restore, fixed `EffectiveUrl` composition, private-LAN HTTP policy.
- `DashboardViewModel`: server-provided home sections on Emby ≥ 4.10.0.4 with per-section parallel load and legacy fallback; hero selection from server sections.

**Tests Performed:**
- `dotnet build EmbyExternalLauncher.slnx -c Debug`: succeeded, 0 warnings, 0 errors.
- Default suite: `RESULT: 148 passed, 0 failed`.
- `EMBY_TEST_SAVED_PROFILE=1`: `RESULT: 166 passed, 0 failed`; live local server 4.10.3.0 read-only checks pass, including `Live server home sections load` (5 sections: `My Media [userviews]`, `Continue Watching [resume]`, `Continue Listening [resumeaudio]`, `On Now [onnow]`, `Latest Movies [latestmedia]`), `Live home section items load for 'My Media'`, `Live Next Up loads`.
- `EMBY_TEST_SAVED_PROFILE=1 EMBY_TEST_LIVE_CONNECT=1`: `RESULT: 167 passed, 0 failed`; live cloud endpoint invalid-credential probe passes (`InvalidCredential`).
- Live probes: local `GET /System/Info/Public` HTTP 200 (4.10.3.0); local `GET /Connect/Exchange?ConnectUserId=bogus` HTTP 401 (route exists); live `POST https://connect.emby.media/service/User/Authenticate` (invalid credentials) HTTP 400; lowercase `user/authenticate` live returns 404 (case fallback implemented).
- Debug publish + `Start Emby Client DEV.bat`: rebuilt `artifacts\debug\EmbyLauncher.App.exe`, launched, log shows window shown → `Test OK: DESKTOP-HC6OTTK 4.10.3.0` → `Authenticated with an API key as 'DELL'` → `Connected to DELL as DELL` → `Home: Loaded 5 server home section(s).` → exit code 0 / "Application closed normally".

**Executable Artifact:** `artifacts\debug\EmbyLauncher.App.exe` — verified built and launched.

**Development Launcher:** `Start Emby Client DEV.bat` — inspected (unchanged), verified it published the latest Debug build and launched the executable; process closed normally with exit code 0.

**Real-account live Emby Connect sign-in:** NOT PERFORMED (no Emby Connect account credentials available). Full flow verified only against labeled local protocol stubs; live cloud endpoint request shape/reachability verified with invalid credentials; live server Connect/Exchange route verified to exist (401 with bogus key).

**Design Decision Recorded:** Live Emby Connect service returned HTTP 404 for documented
`POST /service/user/authenticate` and HTTP 400 for `POST /service/user/Authenticate` on
2026-12-20. The client tries the documented lowercase path first and retries the PascalCase
action segment once on 404, so it works with both the original and current deployment.

**Final Status:** IMPLEMENTED / VERIFIED (stub + live local server + live app launch); real-account
Emby Connect sign-in unverified (see remaining issues).

## E. Known Remaining Work

- Real Emby Connect account sign-in end-to-end (sign in → account servers → exchange → media) was not
  tested live; requires user-supplied account credentials. Protocol stub + live endpoint/route
  probes passed.
- Real LAN device discovery reply was not observed against a physical phone/tablet/other PC; the
  UDP protocol is verified with a loopback stub and sends broadcasts on all active IPv4 interfaces.
- Manual GUI clicking of new Emby Connect/discovery controls not performed; WPF layout smoke tests
  and view-model checks pass, and the live app launch connected and loaded real server home sections.
- Pre-existing backlog items outside this task (playback polish, settings live-apply, server admin
  mutation tests, etc.) remain tracked in `Planned Features/Progess.md` sections B/C/D.
- Environment note: first LibVLC engine creation after a fresh publish took ~15 s in this environment
  (native DLL scanning); warm launches create engines in <1 s and complete normally.

## F. Blocked and Unverified Work

| Item | Reason | Workaround | Next action |
|---|---|---|---|
| Real Emby Connect account end-to-end test | No Emby Connect credentials in development environment | Local cloud+Emby protocol stub tests; live invalid-credential endpoint probe | User signs in once with their Emby Connect account on a network-enabled machine |
| Real LAN discovery from another device | No second Emby Server device responding during test | Loopback UDP stub verifies payload/parse/timeout | Run "Find servers" on a LAN with an Android/other Emby Server |
