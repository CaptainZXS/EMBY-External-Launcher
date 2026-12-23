# Persistence Audit Report — EMBY External Launcher

**Project:** `D:\Project\EMBY External Launcher`  
**Audit date:** 2026-12-21  
**Audit type:** Audit-only; static source review plus read-only runtime metadata inventory.  
**Changes made:** Only this report was created. No application, test, build, runtime, or configuration files were modified.

## Scope, method, and verification labels

- Reviewed source under `src/`, tests under `tests/`, build scripts, project files, and documentation.
- Inspected runtime storage **metadata only** (file names, counts, sizes, timestamps). No secret values, tokens, passwords, or configuration contents are reproduced here.
- Did not run the test suite, launch a live Emby server session, pair a remote client, mutate stored data, or exercise backup/recovery paths.
- **Static-verified:** directly supported by source code. Runtime behavior for that path remains unverified.
- **Metadata-verified:** file location/count/size observed read-only. Contents were not relied upon.
- **Unverified:** not exercised at runtime (including DPAPI encrypt/decrypt, crash recovery, network failures, and remote authentication).

### Classification scale

| Class | Label | Meaning in this report |
|---:|---|---|
| 1 | Fully implemented and verified | Runtime behavior exercised and confirmed. Not assigned: tests were not executed. |
| 2 | Implemented but not verified | Code path exists; runtime behavior not exercised. |
| 3 | Partially implemented | Some required behavior exists; material gaps remain. |
| 4 | Implemented but unreliable | Feature exists but failure handling, integrity, or security makes outcomes untrustworthy. |
| 5 | In-memory only | No durable local persistence. |
| 6 | Server-provided but not properly integrated | Emby provides the data, but the launcher does not integrate it properly. Not assigned: server user-state reads are integrated; reliability gaps are tracked separately. |
| 7 | Not implemented | No corresponding persistence/update capability found. |
| 8 | Not applicable | Not applicable to this architecture. Not assigned. |

---

## A. Executive Summary

EMBY External Launcher has a real persistence architecture, not an in-memory-only model. It stores local settings and server profiles in roaming JSON, Emby credentials and the Emby Connect session in a Windows DPAPI-backed secret file, remote-control sessions in a separate JSON file, artwork in a local image cache, and logs on disk. Emby user state—resume positions, favorites, played state, Next Up, and home sections—is correctly oriented around the Emby server as the source of truth; the launcher reads it through Emby APIs and reports playback through playstate endpoints.

The main problems are not the absence of persistence, but **trustworthiness and separation of secrets**:

1. **Critical secret and remote-control exposure:** the VLC HTTP password and remote pairing PIN are serialized in plaintext in `settings.json` and therefore in `.bak` copies. The remote server's default configuration binds to all interfaces with a hard-coded default PIN, accepts legacy PIN authentication over a non-TLS TCP/HTTP listener, and persists the PIN in plaintext. This contradicts the README's claim that secrets stay in DPAPI and `settings.json` never contains secrets. **This is a code-default risk; actual runtime values were not disclosed or relied on.**
2. **Unobservable settings failures:** `SettingsManager.Save()` catches write failures and returns `void`; multiple UI paths then report success unconditionally. Profiles, preferences, and key bindings can appear saved while only memory changed.
3. **Weak backup and concurrency safety:** the save path copies the existing primary file into `.bak` without verifying it is valid. After primary corruption, the next save can replace a good backup with corrupt bytes. Locking is in-process only, with no single-instance or cross-process storage lock.
4. **Credential-retention policy is inconsistent:** profile `RememberCredentials` is forced true during pending-profile construction, global off only skips restore rather than clearing stored secrets, and Connect "remember=false" does not remove an older saved session.
5. **Profile lifecycle can corrupt identity or race teardown:** duplicate profiles share the same Emby `DeviceId` and receive a copy of credentials despite a comment saying a new DeviceId is created; delete paths can fire-and-forget disconnect before removing the profile; verification persists a profile before success is known.
6. **Playback reporting is best-effort:** progress failures are only logged, stop is marked reported before the API call succeeds, dispose fires stop reporting without awaiting, and shutdown waits at most three seconds. A crash or network failure can lose the final watched position. The server remains authoritative, but the launcher has no durable pending-report queue to reconcile.
7. **No versioned update or migration boundary:** `AppSettings.Version` exists but is not used by `SettingsManager`; migrations are ad hoc. There is no installer, updater, versioned deployment, or rollback pipeline; only a development publish script and project publish directories exist.
8. **Privacy and retention gaps:** API tokens can be embedded in subtitle URLs, log redaction is regex-based and incomplete, logs are plaintext with no rotation, and artwork caches are not scoped or purged on account/server switch.

**Overall classification distribution:** no area qualifies for class 1 without execution; most are class 2–4, the home/catalog metadata cache is class 5 (in-memory only), and installer/updater/versioned deployment is class 7 (not implemented).

**Strengths worth preserving:** atomic temp-file plus move writes for settings and the image cache; corrupt-primary preservation before backup fallback; a fail-closed DPAPI secret-load path; per-profile DPAPI secret keys; hashed remote session tokens; fixed-time PIN comparison and basic remote rate limiting; and server-authoritative Emby user state rather than a competing local watch-history store.

---

## B. Actual Storage Architecture

### B.1 Durable and derived storage map

| Store | Path | Writer / format | Observed metadata at audit time |
|---|---|---|---|
| Roaming settings | `%APPDATA%\Emby External Launcher\settings.json` | `SettingsManager.Save()`; UTF-8 JSON of `AppSettings` | Present in roaming folder; 4 files / 11,538 bytes total across settings, backup, secret, and session files |
| Settings backup | `%APPDATA%\Emby External Launcher\settings.json.bak` | Previous primary copied before write | Present |
| Corrupt-primary copies | `%APPDATA%\Emby External Launcher\settings.json.corrupt-yyyyMMdd-HHmmss` | Created when primary parse/load fails | None observed at inspection time |
| DPAPI secret store | `%APPDATA%\Emby External Launcher\secrets.dat` | DPAPI `CurrentUser` protection; per-profile bundles plus reserved `__embyconnect__` entry | Present; contents not inspected |
| Remote sessions | `%APPDATA%\Emby External Launcher\remote_sessions.json` | `RemoteSessionStore`; JSON containing hashed session tokens | Present; contents not inspected |
| Artwork cache | `%LOCALAPPDATA%\Emby External Launcher\ImageCache` | `ImageCache`; image files with atomic temp writes | 1,237 files / 62,711,616 bytes |
| Release/installed logs | `%LOCALAPPDATA%\Emby External Launcher\logs\launcher.log` | `AppLogger`; plaintext append | 1 file / 110 bytes observed |
| Debug/portable logs | `logs\launcher.log` beside the executable when debug/portable | `AppLogger`; plaintext append | `artifacts\debug\logs`: 2 files / 182,044 bytes; `artifacts\release\logs`: 1 file / 31,186 bytes |
| Live-preview temp frames | `%TEMP%\emby-launcher-preview` | `LiveVideoPreviewService`; transient `frame-*.png` | Empty at inspection time |
| Build outputs | `artifacts\debug\`, `artifacts\release\` | `Start Emby Client DEV.bat` and app `.csproj` `PublishDir` | Present; not launched during audit |

No installer, updater, packaging project, or versioned migration pipeline was found in the audited repository layout.

### B.2 Read/write behavior

- **Settings (`SettingsManager`):** load reads primary, preserves a corrupt primary as a timestamped copy, then tries `.bak`; if both fail, defaults remain in memory and save is inhibited for that load condition (`_settingsLoadFailed`). Save copies the existing primary to `.bak`, serializes in memory to a temp file, and moves it over the primary. Save never reports failure to callers; it logs and returns. Locking is a private in-process object lock. See `SettingsManager.cs:46-173`.
- **Secrets (`SettingsManager`):** loaded decrypted through DPAPI with fixed application entropy. If reading/decrypting the whole store fails, the manager sets a read-failure flag and refuses to overwrite all secrets, protecting against wiping an unreadable store. Individual secret writes do not report failure upward. See `SettingsManager.cs:28`, `:290-410`.
- **Profiles and credentials (`ConnectionManager`):** profiles are mutable objects inside `AppSettings`; changes are saved with `SettingsManager`. Emby credentials are saved into the profile's DPAPI bundle under policy gates. Restore chooses active/default/first profile, tries stored credentials, direct endpoint recovery, and Connect exchange fallback; failed restore keeps the profile and reports an authentication issue. See `ConnectionManager.cs:756-901`, `:1322-1385`.
- **Remote sessions (`RemoteSessionStore`):** tokens are random 256-bit values whose SHA-256 hashes are persisted; loaded sessions are validated against hashes, expired entries are skipped, and write path uses temp file plus move. No cross-process lock is present. See `RemoteSessionStore.cs:37-162`.
- **Playback reporting:** session state lives in memory in `PlaybackSessionManager`/`PlaybackManager`; reports go directly to Emby APIs. Failures are logged, not queued. See `PlaybackSessionManager.cs:56-395`, `PlaybackManager.cs:300-511`.
- **Image cache and logs:** no central lifecycle coordinator. `ImageCache` writes atomically and evicts best-effort; `AppLogger` appends per entry and swallows write errors. Neither is cleared on Emby account/server switch. See `ImageCache.cs:33-262`, `AppLogger.cs:44-174`.

### B.3 Source-of-truth map

| Data | Emby server vs local authority | Local durable copy | Sync model |
|---|---|---|---|
| Server profiles, URLs, local names | Local | `settings.json` | User-managed; server identity checked during restore |
| Emby credentials and Connect session | Local secret storage, gated by local preferences | `secrets.dat` (DPAPI) | Used on startup restore |
| Resume positions, Continue Watching, Next Up, favorites, played state | **Emby server** | None; transient in-memory views/cache only | Read via Emby APIs; writes via API calls |
| Playback start/progress/stop | **Emby server** | None durable | Best-effort HTTP reporting from memory |
| General/display/home/playback/subtitle/keyboard/PiP preferences | Local | `settings.json` | Immediate or explicit local save |
| Remote-control sessions | Local remote service | `remote_sessions.json` | Hashed tokens, 30-day lifetime |
| Remote PIN and VLC HTTP password | Local secret in principle; currently in JSON | `settings.json` and backups | Plaintext—finding F-STORE-1 |
| Artwork thumbnails | Derived cache from Emby media | `ImageCache` | Download/evict; not authoritative |
| Diagnostics | Local | Log files | Append-only plaintext |

---

## C. Persistence Inventory

| # | Persistence area | Backing store | Source of truth | Class | Evidence status | Core finding |
|---:|---|---|---|---|---|---|
| 1 | Settings JSON, backup, recovery | Roaming `settings.json` / `.bak` | Local | **4 — Implemented but unreliable** | Static + metadata | Writes hide failures; backup can be overwritten by corrupt primary; no cross-process lock (F-STORE-2) |
| 2 | Settings schema and migrations | `AppSettings` JSON | Local | **3 — Partially implemented** | Static | `Version` field exists but is unused; only ad hoc migrations; no rollback gate (F-BUILD-1) |
| 3 | Emby credentials and DPAPI secret store | `secrets.dat` | Local secure store | **2 — Implemented but not verified** | Static + metadata | Per-profile DPAPI bundles and fail-closed load exist; DPAPI round-trip not executed (F-ACCT-1) |
| 4 | Remember-credentials policy | `AppSettings`, profiles, `secrets.dat` | Local policy gating server login | **3 — Partially implemented** | Static | Global/profile flags inconsistent; forced true; unchecking does not reliably erase secrets (F-ACCT-1) |
| 5 | Server/account profile CRUD | `settings.json`, `secrets.dat`, Emby server | Local profiles; server identity | **4 — Implemented but unreliable** | Static | Duplicate shares DeviceId and credentials; delete/verify ordering races (F-ACCT-2, F-ACCT-3) |
| 6 | Emby Connect session | `secrets.dat` reserved entry | Local session cache; Emby Connect identity | **3 — Partially implemented** | Static | Saved/restored, but remember-off and invalid-token clearing are incomplete |
| 7 | Emby user state (Resume, Latest, favorites, played, Next Up, sections) | Emby APIs | **Emby server** | **2 — Implemented but not verified** | Static | Correct server authority; no runtime verification or offline/retry queue (F-EMBY-2) |
| 8 | Playback start/progress/stop reporting | In-memory session managers; Emby playstate APIs | **Emby server** | **4 — Implemented but unreliable** | Static | Failure flags set before success; no retry or durable pending report (F-PLAY-1, F-PLAY-2) |
| 9 | Home/catalog metadata cache | In-memory TTL cache | **Emby server** | **5 — In-memory only** | Static | No persisted metadata; intentional TTL/in-flight dedupe, lost on restart (F-EMBY-2) |
| 10 | Local personalization persistence | `settings.json` | Local | **4 — Implemented but unreliable** | Static | Blind save success messages; reset coverage and local-vs-server labeling inconsistent (F-PREF-1, F-PREF-2) |
| 11 | Remote-control auth and sessions | `settings.json` remote settings; `remote_sessions.json` | Local remote service | **4 — Implemented but unreliable** | Static + metadata | Plaintext PIN, default bind/all-interface and default PIN risk, legacy PIN auth over non-TLS listener; hashed sessions are a strength (F-STORE-1) |
| 12 | Artwork image cache | LocalAppData `ImageCache` | Derived from Emby media | **3 — Partially implemented** | Static + metadata | Persisted and atomic, but unscoped across accounts/servers and eviction is best-effort (F-STORE-4) |
| 13 | Logs and diagnostics | LocalAppData/exe-side logs | Local diagnostics | **3 — Partially implemented** | Static + metadata | Plaintext, pattern-only redaction, no rotation, failed writes swallowed (F-STORE-3) |
| 14 | Build and publish | `Start Emby Client DEV.bat`, `.csproj` | Local build outputs | **2 — Implemented but not verified** | Static + artifact metadata | Debug publish path exists; not executed during audit; no test gate (F-BUILD-2) |
| 15 | Installer / updater / versioned deployment | None found | Local release artifacts | **7 — Not implemented** | Static | No installer, updater, rollback, or versioned config migration pipeline (F-BUILD-1) |

---

## D. Emby Integration Findings

**What is aligned:** current-user watch state is read from Emby's `Users/{userId}/Items/Resume` and `Latest` endpoints, and favorites/played commands call the server before updating the tile. Home prefers server sections when supported and falls back to legacy API queries. The launcher does not maintain a competing local watch-history database. See `EmbyApiClient.cs:828-944`, `:1057-1074`; `CatalogViewModels.cs:438-451`, `:540-660`.

### F-EMBY-1 — MEDIUM — Emby token embedded in subtitle URLs, while log redaction is pattern-only

- **Current behavior:** subtitle stream URLs are built with the access token in an `api_key` query parameter (`EmbyApiClient.cs:1214-1225`). The logger applies regex redaction for selected key/token patterns before writing plaintext logs (`AppLogger.cs:160-174`).
- **Why insufficient:** URLs are commonly exposed to players, exception messages, proxies, and diagnostic output; regex redaction is not a guarantee, especially for encoded or unanticipated forms. A token in a URL can bypass redaction that only knows specific patterns.
- **Evidence:** `src/EmbyLauncher.Core/Services/EmbyApiClient.cs:1214-1225` (`GetSubtitleUrl`); `src/EmbyLauncher.Core/Services/AppLogger.cs:107-139`, `:160-174`; `src/EmbyLauncher.Core/Services/EmbyApiClient.cs:1223` token query construction.
- **Expected behavior:** use header-based authentication for API calls where possible; for player/media URLs that require query credentials, keep their lifetime short and ensure every boundary redacts query strings. Logging should redact at the sink, not rely solely on caller-side regex patterns.
- **Source of truth:** Emby server for authentication; local process for log privacy. Neither requires storing the token in application logs.
- **Implementation needed:** replace query-token usage where the player/protocol permits; centralize URL/token sanitization; add tests that attempt to log raw headers, URLs, and exception text and assert no token reaches disk. Document any unavoidable player URL exposure.
- **Verification:** Static-verified; runtime logging behavior unverified.

### F-EMBY-2 — MEDIUM — Server-authoritative user state has no durable retry or offline reconciliation path

- **Current behavior:** resume/latest/home/next-up/favorite/played state is fetched from Emby. Favorite and played commands await the server call and then update the tile; home data is cached only in memory for `Performance.HomeCacheSeconds` (default 30 seconds) with in-flight request deduplication. Catalog views are invalidated when the `ServerId|UserId` key changes. See `CatalogViewModels.cs:438-500`, `:1227-1249`; `EmbyApiClient.cs:828-944`, `:1057-1074`.
- **Why insufficient:** transient API failures have no retry/outbox in these user-state paths, and in-memory caching provides no last-known state after restart. The server remains correct, but the launcher cannot reliably complete a user action or reconcile it later. Playback reporting has a related, more serious problem covered in F-PLAY-1/F-PLAY-2.
- **Evidence:** `CatalogViewModels.cs:438-451` (server call then tile update), `:462-500` (in-memory TTL/dedupe only), `:1227-1249` (in-memory view invalidation); `CatalogViewModels.cs:367-375` (settings-driven cache age); `EmbyApiClient.cs:1057-1074` (server favorite/played commands).
- **Expected behavior:** keep Emby as the only authority for user state. For writes, either await success with clear user-visible failure and safe retry or enqueue idempotent pending operations. If offline browsing is required, persist only a clearly labelled read cache; do not create a competing local truth for favorites/played state.
- **Source of truth:** **Emby server.** Local persistence should be limited to pending-operation metadata and optional derived read cache.
- **Implementation needed:** add failure/retry handling for favorite/played and other user-state writes; show explicit offline/error state; reconcile pending operations on reconnect; scope any cache by server and user; add API-mock tests for timeouts, 401, and server errors.
- **Verification:** Static-verified; live Emby behavior and offline behavior unverified.

---

## E. Playback and Continue Watching Findings

**What is aligned:** playback reporting uses Emby's playstate endpoints for start/progress/stop (`EmbyApiClient.cs:1230-1237`), prefers the server's `PlaySessionId` when available, polls active session state, and reads resume position from server `UserData.PlaybackPositionTicks` when `ResumePlayback` is enabled (`PlaybackManager.cs:135-166`, `:441-463`; `PlaybackSessionManager.cs:56-119`). Progress reporting respects `SyncProgress`, paused state, the configured interval (default 10 seconds), and a minimum delta; locate/stop sends the remembered position when `RememberPosition` is enabled (`PlaybackSessionManager.cs:279-342`). This is the right source-of-truth direction.

### F-PLAY-1 — HIGH — Playback reporting marks work complete before the server confirms it and never retries failures

- **Current behavior:** progress updates set report timestamps/position before calling the API and only log failures. Stop reporting sets `_stopReported = true` before sending the stop request; if the request fails, it logs the failure and clears session state anyway. `Dispose` fires stop reporting fire-and-forget using `CancellationToken.None`. `PlaybackManager.StopAsync` snapshots the final position and reports stop before stopping/disposing the engine. See `PlaybackSessionManager.cs:302-368`, `:388-395`; `PlaybackManager.cs:300-356`, `:465-511`.
- **Why insufficient:** a network timeout, expired session, or server outage at the final moment loses the final resume position or leaves the Emby session appearing active. Because the local flag says the operation was already reported, in-session retry is suppressed. The server is authoritative, but the client has no durable way to deliver the last known position.
- **Evidence:** `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs:250-261` (idempotent stop state), `:302-342` (progress timestamp/position update before API and failure logging), `:344-368` (`_stopReported` set before stop call; state cleared regardless), `:388-395` (dispose fire-and-forget); `src/EmbyLauncher.Core/Services/PlaybackManager.cs:300-356`, `:465-511` (external stopped push/stop ordering); `App.xaml.cs:270-303` (shutdown wait limits).
- **Expected behavior:** treat start/progress/stop reporting as a state machine with explicit pending/sent/failed states. Mark stop reported only after server acknowledgement. Persist pending stop/progress records sufficient to reconcile after restart/reconnect; retry with backoff and idempotent server identifiers. Never discard the final position merely because one request failed.
- **Source of truth:** **Emby server** for watched state and resume position; local durable outbox for delivery metadata until acknowledged.
- **Implementation needed:** add an outbox or pending-session journal; create report IDs/session state; update flags after success; persist final position before local engine disposal; retry while connected and on next startup; reconcile with server user data; add failure-injection tests for timeout, 401, 500, cancellation, and restart.
- **Verification:** Static-verified; live playstate and failure behavior unverified.

### F-PLAY-2 — HIGH — Shutdown, crash, and external-player exits can lose final playback state

- **Current behavior:** `OnExit` prepares PiP shutdown, waits at most three seconds for remote-server shutdown, waits at most three seconds for playback stop, and then disposes engines and connection (`App.xaml.cs:270-303`). Unhandled exceptions are logged by global handlers (`App.xaml.cs:251-268`), and process termination/crash bypasses normal shutdown. External player launch/exit paths push stopped state fire-and-forget and rely on polling (`PlaybackManager.cs:300-356`, `:441-463`). No durable pending-report record exists.
- **Why insufficient:** a crash, forced kill, OS shutdown, or a slow/offline server can prevent the final stop report or position snapshot from reaching Emby. Because the only copy of the active session and pending report is in memory, restarting has nothing to reconcile. The three-second shutdown bound improves responsiveness but does not preserve data.
- **Evidence:** `src/EmbyLauncher.App/App.xaml.cs:251-268`, `:270-303`; `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs:388-395`; `src/EmbyLauncher.Core/Services/PlaybackManager.cs:300-356`, `:465-511`; `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs:56-119` (session state in memory).
- **Expected behavior:** before exiting or disposing, persist a pending stop/progress record (profile/server/user/item/session/position/timestamp) atomically. Attempt a bounded flush; if it fails or shutdown is abrupt, deliver the pending record on the next launch and reconcile with Emby. Persist checkpoints for external playback while the external player runs.
- **Source of truth:** **Emby server**; the local durable journal is only a transport buffer and must not override newer server state.
- **Implementation needed:** add crash-safe pending playback report storage; integrate with `OnExit` and startup; persist external-player exit/final position when observed; handle stale/replayed reports idempotently; test hard-kill scenarios and slow-server shutdown.
- **Verification:** Static-verified; crash/shutdown behavior unverified.

---

## F. Account Persistence Findings

**What is aligned:** profiles are persisted in roaming JSON and restored without deleting the profile when authentication fails (`ConnectionManager.cs:756-901`; `App.xaml.cs:225-248`). Emby Connect sessions and profile credential bundles are handled through DPAPI (`SettingsManager.cs:290-410`), and remote sessions are hashed rather than stored raw. Those are sound foundations.

### F-ACCT-1 — HIGH — "Remember credentials" policy is inconsistent, can be overridden, and does not reliably erase old secrets

- **Current behavior:** global `RememberCredentials` defaults to true (`Settings.cs:140`) and profile `RememberCredentials` defaults to true (`Settings.cs:84`). `BuildPendingProfile` forces `profile.RememberCredentials = true` (`SetupViewModel.cs:1100-1116`, specifically `:1114`). When global remember is false, startup skips restore and asks for re-authentication but does not scrub previously stored secrets (`App.xaml.cs:203-223`). Connect sign-in only saves a session when both the local remember flag and global flag are true (`ConnectionManager.cs:127-134`), but a false remember value does not clear an older saved session. Connect server save is similarly gated but not erase-on-false (`ConnectionManager.cs:385-417`). Disconnect clears secrets only when `clearSecrets` is true (`ConnectionManager.cs:1322-1348`).
- **Why insufficient:** a user's decision not to remember credentials can leave previous DPAPI secrets on disk, and a profile-level "do not remember" choice can be overwritten to true during setup. On a shared Windows account, this violates the expected retention policy and makes "remember" unreliable as a privacy control.
- **Evidence:** `src/EmbyLauncher.Core/Models/Settings.cs:84`, `:140`; `src/EmbyLauncher.App/ViewModels/SetupViewModel.cs:1100-1116`; `src/EmbyLauncher.App/ViewModels/SetupViewModel.cs:104`, `:1732-1788`; `src/EmbyLauncher.Core/Services/ConnectionManager.cs:127-151`, `:158-178`, `:199-204`, `:385-420`, `:630-652`, `:1322-1348`; `src/EmbyLauncher.Core/Services/SettingsManager.cs:311-367`; `src/EmbyLauncher.App/App.xaml.cs:203-223`.
- **Expected behavior:** one documented policy: global and profile remember settings are honored consistently; when either is disabled, remove associated stored tokens/passwords and Connect session immediately after confirmation, or never store them in the first place. Startup should be able to report that old secrets were found and cleared. Profile defaults should not silently override an explicit user choice.
- **Source of truth:** **local retention policy** controlling access to Emby/Connect credentials; Emby server remains authority for account identity and authorization.
- **Implementation needed:** centralize `CredentialPolicy`/retention decisions; remove forced `RememberCredentials = true`; clear both profile bundle fields and Connect entries on opt-out/sign-out; stop saving when not allowed; add tests for toggling global/profile remember on/off, failed restore, Connect remember-off, and shared-machine cleanup.
- **Verification:** Static-verified; DPAPI cleanup and runtime remember behavior unverified.

### F-ACCT-2 — HIGH — Duplicate profiles share Emby DeviceId and copy credentials

- **Current behavior:** `DuplicateProfile` copies the source profile, sets `DeviceId = source.DeviceId`, and copies the source credential bundle under the new profile ID; the adjacent comment claims a new DeviceId is generated, but the assignment contradicts it. The copy becomes active and is saved. See `SettingsManager.cs:214-255`, especially `:237`, `:246-250`.
- **Why insufficient:** Emby uses `DeviceId` as device identity for sessions and authentication. Two profiles that appear as different servers/accounts on the UI can look like the same client device to Emby, causing session collisions, device-list confusion, or unexpected revocation behavior. Copying credentials also expands secret exposure beyond what duplication should require.
- **Evidence:** `src/EmbyLauncher.Core/Services/SettingsManager.cs:214-255` (`DeviceId = source.DeviceId` at `:237`, comment at `:246-247`, bundle copy at `:248-250`); `src/EmbyLauncher.Core/Models/Settings.cs:81` for default DeviceId construction.
- **Expected behavior:** duplication creates a fresh stable DeviceId and does not copy credentials, tokens, or the Connect session by default. Copy only non-secret local preferences. Require explicit re-authentication for the duplicate profile.
- **Source of truth:** local profile identity is local; DeviceId is presented to **Emby server** as client identity and must be unique per independent profile/installation.
- **Implementation needed:** generate a new DeviceId on duplicate; explicitly empty credential fields for the copy; copy only safe preference fields; add migration/tests asserting DeviceId differs and no credentials exist after duplication.
- **Verification:** Static-verified; server-side effects unverified.

### F-ACCT-3 — HIGH — Profile delete/verify operations have ordering races and leave partial state

- **Current behavior:** `SetupViewModel.DeleteProfile` fire-and-forgets `DisconnectAsync` and immediately calls profile removal (`SetupViewModel.cs:1473-1526`, especially `:1516-1519`). `VerifyAsync` calls `AddOrUpdateProfile` before the verification/auth result is known (`SetupViewModel.cs:1528-1566`, especially `:1537-1539`). `UsersSettingsViewModel.RemoveAsync` disconnects without clearing secrets for the active profile, then calls `Settings.RemoveProfile` (`UsersSettingsViewModel.cs:271-298`). `SettingsManager.RemoveProfile` saves profiles first and removes the secret bundle separately; secret removal failure is only logged (`SettingsManager.cs:265-288`). Adding or updating a profile also changes the active profile and saves (`SettingsManager.cs:178-186`, `:188-204`).
- **Why insufficient:** deletion can complete while a disconnect is still running against a removed profile, and secret cleanup can fail or be skipped, leaving orphaned credentials. Verification can make a failed or unverified profile active in `settings.json`, so a failed probe still changes durable state. Concurrent UI actions have no serializing gate around these multi-step mutations.
- **Evidence:** `src/EmbyLauncher.App/ViewModels/SetupViewModel.cs:1473-1526`, `:1528-1566`; `src/EmbyLauncher.App/ViewModels/UsersSettingsViewModel.cs:271-298`; `src/EmbyLauncher.Core/Services/SettingsManager.cs:178-204`, `:214-288`; `src/EmbyLauncher.Core/Services/ConnectionManager.cs:1322-1348`.
- **Expected behavior:** serialize per-profile lifecycle operations. Delete should await disconnect/teardown, clear credentials, and remove the profile with an idempotent cleanup path. Verification should not persist a new/edited profile as active until it succeeds; failures should leave the prior durable state intact or clearly mark a separate pending record. Orphan secret removal should be retried or swept at startup.
- **Source of truth:** local profile/secret store; **Emby server** for authentication result and session identity.
- **Implementation needed:** add a profile-operation lock/semaphore; make disconnect-and-delete a single awaited workflow; clear secrets regardless of active state when deleting; change verification to probe first and commit only on success; add orphan-secret sweep and tests for delete-during-connect, failed verify, and secret-removal failure.
- **Verification:** Static-verified; concurrency and server behavior unverified.

---

## G. Personalization Findings

**What is aligned:** local preferences are modeled in `AppSettings` and exposed through `CanSaveLocally` for General, PlaybackApp, Keyboard, RemoteControls, Display, HomeScreen, PlaybackUser, Subtitles, Profile, and Notifications (`SettingsViewModels.cs:284-288`). Many setters persist immediately, and remote-player path changes validate candidate paths before mutating settings (`RemotePlayerSettingsService.cs:78-172`).

### F-PREF-1 — HIGH — Settings UI reports success without knowing whether persistence succeeded

- **Current behavior:** `SettingsManager.Save()` catches all write exceptions, logs them, and returns `void`; `SettingsSaved` fires only after a successful write. `SettingsViewModels.Save()` always displays `"Saved <time> · local preferences"` regardless of write outcome (`SettingsViewModels.cs:716-722`). Remote key-binding save assigns bindings and calls `Save()` but unconditionally displays that key bindings were saved and applied (`RemoteBindingSettingsViewModel.cs:385-417`). PiP pin mode and remote-player settings call `Settings.Save()` without checking a result (`PictureInPictureService.cs:103-109`; `RemotePlayerSettingsService.cs:155-170`). The same void-save model is used for profile updates and PlaybackManager auto-detected executable persistence (`SettingsManager.cs:178-212`; `PlaybackManager.cs:705-720`).
- **Why insufficient:** disk-full, permission, antivirus, or file-lock failures leave memory ahead of disk while the user is told everything was saved. Preferences, bindings, and profiles can silently disappear after restart, and downstream listeners such as the home dashboard do not receive `SettingsSaved` on failure even though the UI claims success.
- **Evidence:** `src/EmbyLauncher.Core/Services/SettingsManager.cs:125-155`; `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs:716-722`; `src/EmbyLauncher.App/ViewModels/RemoteBindingSettingsViewModel.cs:385-417`; `src/EmbyLauncher.App/Services/PictureInPictureService.cs:103-109`; `src/EmbyLauncher.Core/Remote/RemotePlayerSettingsService.cs:155-170`; `src/EmbyLauncher.Core/Services/PlaybackManager.cs:705-720`.
- **Expected behavior:** persistence APIs return a success/failure result (or throw to a controlled boundary). Every UI path checks it and displays an error, keeps a dirty/unsaved state, and offers retry. Auto-save setters should not claim success independently. Invalid remote-player paths should stay rejected without mutating state, as the validation path already attempts to do.
- **Source of truth:** local `settings.json` for local preferences; the UI's displayed status must reflect that write result. Emby server is unrelated to local preference success.
- **Implementation needed:** change save API to return a structured result; update callers and status binding; rollback or mark unsaved in memory on failure; add failure-injection tests for read-only directory, disk-full simulation, and locked file; verify PiP/key-binding messages only after successful save.
- **Verification:** Static-verified; disk-failure behavior unverified.

### F-PREF-2 — MEDIUM — Reset/auto-save semantics and local-vs-server labeling are inconsistent

- **Current behavior:** `ResetCurrentSection` handles a subset of local sections, while `Profile` is listed as locally saveable but is not handled by the reset switch and falls through to the server-section message (`SettingsViewModels.cs:284-288`, `:724-774`). The reset path overwrites the save status with `"Section reset to defaults."` after calling save (`:773`). Many property setters call `_main.Settings.Save()` immediately (`:356-649`), while a separate explicit Save command exists. `SaveProfileNameAsync` updates the server administration profile name rather than local settings (`:1077-1094`).
- **Why insufficient:** users cannot tell which controls are local vs Emby-administered, whether a change is already durable or staged, or why a local "Profile" section cannot be reset like its neighbors. The unconditional reset status masks save failure and can mislead.
- **Evidence:** `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs:163-165`, `:284-288`, `:356-649`, `:716-774`, `:1077-1094`.
- **Expected behavior:** every local section has consistent reset semantics; server-administered actions are clearly separated and labelled; status reflects actual persistence result and reset completion separately; auto-save sections do not present a misleading manual-save model.
- **Source of truth:** local for local preferences; **Emby server** for server profile-name administration.
- **Implementation needed:** map reset handlers explicitly for every local section; remove or correct fall-through for `Profile`; separate save and reset status fields; document auto-save vs explicit-save sections; add UI/view-model tests.
- **Verification:** Static-verified; UI behavior unverified.

---

## H. Data Synchronization and Storage-Integrity Findings

### F-STORE-1 — CRITICAL — Plaintext launcher secrets and unsafe remote-control defaults

- **Current behavior:** `PlayerSettings.VlcHttpPassword` and `RemoteSettings.Pin` are plain JSON fields (`Settings.cs:117`, `:156-164`), so they are written to `settings.json`, copied to `settings.json.bak`, and preserved in corrupt-primary copies. The remote settings default to binding all interfaces (`BindAddress = "0.0.0.0"`), a fixed port, discovery enabled, and a hard-coded default PIN literal in source (`Settings.cs:160-164`). The remote server passes that PIN into its options (`RemoteViewModel.cs:75`, `:139`), accepts pairing PIN via `x-pairing-pin` header and WebSocket auth (`EmbyRemoteServer.cs:1674-1677`, `:1265-1280`), and starts a plain `TcpListener` without TLS in the audited startup path (`EmbyRemoteServer.cs:96-110`). A rate limit exists after repeated failures (`EmbyRemoteServer.cs:1704-1713`), and session tokens are stored only as SHA-256 hashes (`RemoteSessionStore.cs:46-74`), but those do not fix the PIN/default exposure. The README claims DPAPI-only secrets and that `settings.json` never contains secrets (`README.md:80-82`, `:213-221`).
- **Why insufficient:** anyone who can read the user's roaming profile, backups, or copies can obtain the VLC HTTP password and remote PIN. If remote control is enabled with unchanged defaults, a LAN peer can attempt the known default PIN over cleartext HTTP; the remote server can control playback and volume. Plaintext storage also undermines the documented secret model. Even if the user binds only to a trusted LAN, unencrypted PIN transport and a static default are weak credentials.
- **Evidence:** `src/EmbyLauncher.Core/Models/Settings.cs:99-128`, `:156-173`; `src/EmbyLauncher.Core/Models/Settings.cs:117`, `:160-164`; `src/EmbyLauncher.Core/Services/SettingsManager.cs:125-155`; `src/EmbyLauncher.App/ViewModels/RemoteViewModel.cs:55-80`, `:139`; `src/EmbyLauncher.Core/Remote/EmbyRemoteServer.cs:96-110`, `:1265-1280`, `:1660-1714`, `:1909`; `src/EmbyLauncher.Core/Remote/RemoteSessionStore.cs:37-98`; `README.md:80-82`, `:213-221`.
- **Expected behavior:** no password or PIN is ever serialized into `settings.json`, `.bak`, corrupt copies, or logs. Store launcher secrets in DPAPI or Windows Credential Manager and expose only references. Generate a unique pairing secret per installation, require explicit opt-in before non-loopback binding, and do not accept a hard-coded shipped PIN. Prefer token-based paired sessions with TLS or a loopback-only default; if legacy PIN remains, require a user-set non-default value and display a warning.
- **Source of truth:** local secure secret storage for launcher secrets; local network-security policy for remote access. Emby server is not involved in storing these launcher secrets.
- **Implementation needed:** migrate legacy JSON values into the DPAPI store and blank them from primary/backups; rotate the PIN and VLC password after migration; replace the hard-coded default PIN with per-install generation; default to loopback or require explicit LAN opt-in; add TLS/token pairing or remove legacy plaintext PIN auth; update README; add tests asserting JSON/backups never contain these values and rejecting default PIN bind on non-loopback interfaces.
- **Verification:** Static-verified as a code-path/default risk; actual runtime disclosure was not inspected in this report and was not tested. **Runtime remediation should be prioritized before any LAN use.**

### F-STORE-2 — HIGH — Settings save failure is hidden and backup rotation can overwrite the last good copy

- **Current behavior:** `Save()` copies the current primary bytes into `settings.json.bak` before writing the new primary; it does not parse or validate the source first (`SettingsManager.cs:131-146`). On load, a corrupt primary is preserved as `.corrupt-*`, then `.bak` is tried (`SettingsManager.cs:59-123`). If both are invalid, defaults stay in memory and `_settingsLoadFailed` remains true. Save catches every exception and only logs it; there is no return value; `SettingsSaved` is raised only after successful write (`:125-155`). Temp-file plus move is used (`:161-173`), but `_settingsLock` is in-process only; `RemoteSessionStore` similarly has no cross-process lock.
- **Why insufficient:** after primary corruption, the first subsequent save can copy the corrupt primary over the last known-good `.bak`, destroying the only recovery copy. Because errors are swallowed, callers cannot distinguish persisted state from in-memory state. Two launcher processes can interleave backup/write operations and produce last-writer-wins or mixed-generation state. Atomic replacement protects against a truncated file during one write, but not against bad backup rotation or multi-process writers.
- **Evidence:** `src/EmbyLauncher.Core/Services/SettingsManager.cs:125-173`; `src/EmbyLauncher.Core/Services/SettingsManager.cs:59-123`; `src/EmbyLauncher.Core/Remote/RemoteSessionStore.cs:119-162`; no single-instance or cross-process lock in the audited startup/settings paths.
- **Expected behavior:** only promote a parsed-and-validated primary into `.bak`; retain more than one recovery generation or timestamped validated snapshots; never overwrite a valid backup with unparsable data. Save returns success/failure and surfaces errors. Enforce a single instance or cross-process file lock, and validate/migrate recovered data before writing.
- **Source of truth:** local settings store.
- **Implementation needed:** validate before backup rotation; maintain multiple generations/checksums; return structured save results; add startup recovery report and option to restore backup; add named mutex or lock file across processes; test corrupt primary + save, failed move, two-process writes, and backup fallback.
- **Verification:** Static-verified; failure and concurrency behavior unverified.

### F-STORE-3 — MEDIUM — Logs are plaintext, weakly redacted, unbounded, and can silently stop persisting

- **Current behavior:** logs are placed beside the executable in debug/portable mode or under LocalAppData in release (`AppLogger.cs:44-70`). Each entry is appended with `File.AppendAllText`; write exceptions are swallowed, and the UI keeps only an in-memory ring buffer of up to 2,000 entries (`AppLogger.cs:107-139`). Redaction is limited to regex substitutions for selected patterns (`api_key=`, `X-Emby-Token`, JSON fields such as `Pw`, `Password`, `ApiKey`, `AccessToken`) (`AppLogger.cs:160-174`). No rotation or size cap was found. Metadata inventory observed plaintext log files in LocalAppData and both artifact log directories.
- **Why insufficient:** regex redaction is not an exhaustive secret boundary. Tokens, PINs, session identifiers, server URLs, usernames, and exception payloads can reach disk in forms the regex does not cover, especially when URLs are involved (F-EMBY-1). Swallowed write failures make diagnostics silently unreliable, and unbounded logs waste disk and retain data longer than needed.
- **Evidence:** `src/EmbyLauncher.Core/Services/AppLogger.cs:44-70`, `:107-139`, `:160-174`; `src/EmbyLauncher.Core/Services/EmbyApiClient.cs:1223`; runtime metadata observed log files (contents not inspected).
- **Expected behavior:** sanitize at the logging sink, never log credentials or full authenticated URLs, use structured safe fields, rotate/enforce size caps, and report logger degradation without breaking the app. Provide a clear retention policy and avoid logging secrets even in debug builds.
- **Source of truth:** local diagnostic storage; Emby server only supplies API responses that must be sanitized before logging.
- **Implementation needed:** replace regex-only redaction with typed safe log helpers and URL sanitization; add log rotation/retention; surface write failure once per session; add redaction tests with realistic headers, URLs, JSON, and exception text.
- **Verification:** Static-verified; actual log contents and leak paths were not inspected beyond metadata.

### F-STORE-4 — MEDIUM — Derived caches are not scoped to accounts/servers and cleanup is best-effort

- **Current behavior:** the image cache lives in a shared LocalAppData folder, keyed by item/type/tag/dimensions rather than server or user; eviction runs at most once per minute and deletes oldest files while ignoring I/O errors; there is no clear on profile/server switch (`ImageCache.cs:33-36`, `:53-57`, `:148-168`, `:221-262`). Live preview frames go to a shared `%TEMP%\emby-launcher-preview` directory; cleanup removes `frame-*.png` older than ten minutes on a best-effort path (`LiveVideoPreviewService.cs:55-56`, `:534-546`).
- **Why insufficient:** cached artwork from one Emby server/user can remain accessible after switching accounts, and cross-server cache keys do not explicitly include server identity. Eviction may lag the configured limit when writes outpace the once-per-minute check, and ignored errors can leave stale files indefinitely. Temp preview artifacts can survive a crash until a cleanup path runs.
- **Evidence:** `src/EmbyLauncher.Core/Services/ImageCache.cs:33-36`, `:53-57`, `:148-168`, `:221-262`; `src/EmbyLauncher.App/Services/Remote/LiveVideoPreviewService.cs:55-56`, `:534-546`; metadata observed 1,237 cache files / 62,711,616 bytes and an empty preview folder at inspection time.
- **Expected behavior:** scope cache paths by server/user where privacy isolation is expected; clear or invalidate on sign-out/profile switch if required by policy; enforce a strict LRU/size/TTL cap; sweep old temp frames at startup/shutdown and before serving new previews.
- **Source of truth:** derived data from **Emby server**; the cache is never authoritative and must not leak cross-account UI or retain media indefinitely.
- **Implementation needed:** namespace cache by server/profile/user or add an explicit cache-isolation policy; purge on account switch/sign-out; strengthen eviction and cleanup; add tests for cap enforcement, cleanup errors, and account switch.
- **Verification:** Static + metadata verified; cache content and runtime eviction behavior not inspected.

---

## I. Build and Update Safety

The only build/deployment automation found is the development batch script and project publish settings. `Start Emby Client DEV.bat` refuses to rebuild while the app is running, deletes `artifacts\debug` except `logs`, runs `dotnet publish` in Debug, requires the executable, launches it, and reports its exit code (`Start Emby Client DEV.bat:34-101`). The app project publishes Debug to `artifacts\debug\` and Release to `artifacts\release\` (`EmbyLauncher.App.csproj:47`, `:54`). There is no installer, updater, code-signing/package pipeline, versioned installation, or migration runner in the audited repository layout.

### F-BUILD-1 — HIGH — No schema-version migration or update/rollback safety

- **Current behavior:** `AppSettings.Version` exists with default `"1"` (`Settings.cs:132`), but `SettingsManager` never reads or writes it and has no version-gated migration chain. It performs only specific ad hoc migrations/normalizations, such as language-to-culture and active-profile validation (`SettingsManager.cs:110-122`). Deployment consists of publishing into shared artifact folders; there is no versioned directory, atomic switch, updater, or rollback path.
- **Why insufficient:** a future binary that changes setting shapes has no reliable way to detect old/new schemas, apply ordered migrations, or prevent an older binary from loading a newer file. Because backups are one-generation and overwritten during normal saves, a bad migration or downgrade can strand users with unreadable config. Update failure has no rollback mechanism.
- **Evidence:** `src/EmbyLauncher.Core/Models/Settings.cs:130-141` (`Version` field); `src/EmbyLauncher.Core/Services/SettingsManager.cs:59-123` (no version check/migration chain); `src/EmbyLauncher.App/EmbyLauncher.App.csproj:47`, `:54`; `Start Emby Client DEV.bat:34-101`; no installer/updater project found.
- **Expected behavior:** formal schema version with ordered, tested migrations; write a validated pre-migration backup; refuse or safely degrade unknown newer schemas rather than overwriting them; versioned install directories with atomic switch and rollback; update mechanism only if the product is distributed beyond development.
- **Source of truth:** local application configuration and release artifacts; Emby server data is not part of this local migration boundary.
- **Implementation needed:** introduce schema version/migration service and version fixtures; add forward-compatibility handling and migration tests; design versioned deployment/rollback (installer/MSIX or equivalent) before production distribution; include config backup/restore in rollback.
- **Verification:** Static-verified; no migration/update runtime executed.

### F-BUILD-2 — LOW — Dev build process has no automated test gate and documentation overstates storage safety

- **Current behavior:** the batch script only publishes and launches the app; it does not run `tests\EmbyLauncher.Tests` (test source exists but was not executed during this audit). The README states secrets are DPAPI-only and `settings.json` never contains secrets (`README.md:80-82`, `:213-221`), while F-STORE-1 demonstrates plaintext fields in the JSON model. The script also deletes non-log content under `artifacts\debug` on rebuild, which is acceptable for a dev artifact folder but worth making explicit.
- **Why insufficient:** security and persistence regressions can ship without passing the existing test suite, and documentation gives users/maintainers a false storage-safety guarantee.
- **Evidence:** `Start Emby Client DEV.bat:34-101`; `README.md:30-59`, `:80-82`, `:213-221`; `tests/EmbyLauncher.Tests/Program.cs` (test suite exists; not executed).
- **Expected behavior:** CI/build gate runs persistence, redaction, profile, and remote-auth tests; documentation accurately describes every store and its limits; dev-only destructive behavior is labelled clearly.
- **Source of truth:** local build pipeline and documentation.
- **Implementation needed:** add a test step to CI/build workflow; correct README storage/security claims after remediation; publish a storage/privacy document generated from the actual architecture.
- **Verification:** Static-verified; build script and tests not run.

---

## J. Prioritized Problems and Risks

| Severity | ID | Problem | Why it matters | First action |
|---|---|---|---|---|
| **CRITICAL** | F-STORE-1 | Plaintext VLC password/remote PIN; remote defaults bind all interfaces with hard-coded PIN over non-TLS HTTP | LAN control exposure and local secret disclosure; contradicts documented DPAPI-only model. Rating is based on code defaults/paths; runtime values were not disclosed. | Stop storing/shipping default secrets; migrate to DPAPI; rotate PIN; bind loopback by default; add TLS/token auth |
| **HIGH** | F-STORE-2 | Save failures swallowed; backup rotation can overwrite good `.bak` with corrupt primary; no cross-process lock | Silent loss of settings/profiles; destroys recovery copy; concurrent instances race | Save result API; validate before backup; generational backups; single-instance/cross-process lock |
| **HIGH** | F-PLAY-1 | Stop/progress marked done before server success; failures only logged; stop on dispose fire-and-forget | Lost resume position and stale Emby sessions on network/server errors | Durable report state machine/outbox; mark after acknowledgement; retry/reconcile |
| **HIGH** | F-PLAY-2 | Shutdown/crash/external exit loses final playback state; only 3s shutdown waits; no pending record | Watch progress can be lost after normal exit delays or crashes | Persist pending final report before exit; replay on next launch; checkpoint external playback |
| **HIGH** | F-ACCT-1 | Remember-credentials flags inconsistent; forced true; old secrets not reliably cleared | Privacy control fails on shared PCs; users cannot trust "do not remember" | Centralize retention policy; clear profile and Connect secrets on opt-out; honor profile flag |
| **HIGH** | F-ACCT-2 | Duplicate profile shares DeviceId and copies credentials | Server device/session collisions and unnecessary secret duplication | New DeviceId; no credential copy; explicit re-auth for duplicates |
| **HIGH** | F-ACCT-3 | Delete fire-and-forget disconnect then remove; verify saves before success; cleanup not atomic | Orphaned secrets, failed verification altering active profile, delete/connect races | Serialize profile ops; commit only after success; atomic/idempotent delete+cleanup |
| **HIGH** | F-PREF-1 | UI claims saved while `Save()` swallows errors | Preferences/profiles silently revert after restart | Return failure from save; show errors/dirty state; test write failures |
| **HIGH** | F-BUILD-1 | Schema version unused; no migration chain, updater, or rollback | Future changes can corrupt settings or block downgrade/recovery | Versioned migrations; pre-migration backup; versioned deployment/rollback |
| **MEDIUM** | F-EMBY-1 | Token in subtitle query URL; regex-only log redaction | Credential leakage into player/log artifacts | Header auth where possible; sanitize URLs at sink; redaction tests |
| **MEDIUM** | F-EMBY-2 | No durable retry/offline reconciliation for server user-state writes | Transient failures lose actions or leave stale UI; no offline state | Retry/outbox for user-state writes; explicit error/offline UI; scoped caches |
| **MEDIUM** | F-PREF-2 | Reset coverage and local-vs-server labeling inconsistent; status overwritten | Confusing persistence behavior; false reset success | Explicit reset map; separate statuses; label server-admin actions |
| **MEDIUM** | F-STORE-3 | Plaintext logs, partial redaction, no rotation, swallowed writes | Potential token/PII retention; unreliable diagnostics | Sink-level redaction; rotation/retention; surface write failure |
| **MEDIUM** | F-STORE-4 | Shared image/temp cache not scoped; best-effort eviction/cleanup | Cross-account artwork residuals; disk cap not enforced strictly | Scope/clear by server/user; strict eviction; temp sweep |
| **LOW** | F-BUILD-2 | No test gate in build script; README storage claims inaccurate | Regressions/documented safety may be false | Add test gate to CI/build; correct docs |

---

## K. Recommended Implementation Plan

### K.1 Stop secret exposure and harden remote control (Critical, first)

- Remove `VlcHttpPassword` and `Remote.Pin` from serialized `AppSettings`; load/store encrypted values through DPAPI or Windows Credential Manager and expose only non-secret references in JSON.
- On upgrade, migrate existing plaintext values into the secret store, blank them from primary and backups, and force rotation of the remote PIN and VLC password.
- Replace the hard-coded remote PIN default with per-install generation; require explicit LAN opt-in before binding non-loopback; make loopback the safe default.
- Add TLS or token-only pairing for remote clients; disable/treat legacy plaintext PIN authentication as opt-in compatibility only. Keep fixed-time comparison and rate limiting.
- Update README/security docs and add tests that serialize settings and assert no secret material appears.

### K.2 Make settings persistence observable, atomic, and concurrent-safe

- Change `SettingsManager.Save()` to return a result or throw to a controlled caller boundary; update every caller and UI status to reflect real outcome.
- Validate the primary before promoting it to backup; retain multiple validated generations (e.g., `.bak1`, `.bak2` or timestamped snapshots) and never replace good backups with unparsable data.
- Add a startup recovery report with restore-from-backup option and a visible warning when `SettingsLoadFailed` is true.
- Enforce single-instance behavior or a cross-process lock shared by settings, secrets, and remote-session writes.
- Add failure-injection tests: read-only folder, disk-full simulation, corrupt primary followed by save, two processes, and interrupted temp writes.

### K.3 Unify credential retention and account/profile lifecycle

- Define one retention policy covering global remember, profile remember, Emby Connect, disconnect, sign-out, and delete; remove forced `profile.RememberCredentials = true`.
- When remember is disabled or a profile is deleted, clear profile credentials and Connect sessions immediately after confirmation; sweep orphaned secrets at startup.
- Duplicate profiles with a new DeviceId and no credentials; require explicit re-authentication.
- Serialize profile create/edit/verify/delete/switch operations; commit newly verified profile state only after positive verification; delete waits for disconnect/teardown and completed secret cleanup.
- Preserve the existing good behavior of retaining profiles when restore fails and reporting authentication issues.

### K.4 Make playback reporting durable and reconcilable

- Model start/progress/stop reports as explicit pending/sent/failed state; mark stop sent only after Emby acknowledges it.
- Persist a minimal pending playback report atomically before local disposal/exit; include profile, server, user, item, play session, position, and timestamp.
- On startup/reconnect, replay pending reports idempotently and reconcile with Emby server user data; never let a stale local record override newer server state.
- Persist external-player checkpoints while it runs and on observed exit; treat the server's `UserData.PlaybackPositionTicks` as authoritative for Continue Watching reads.
- Add tests for timeout, 401, 500, offline period, forced restart, and slow shutdown.

### K.5 Clarify sync semantics, personalization UI, and cache/log privacy

- Keep Emby as the sole source of truth for resume/favorites/played/home sections; add retry or explicit failure UI for user-state writes and scope any optional read cache by server and user.
- Fix local settings UI: every local section resets consistently, server-admin actions are clearly labelled, auto-save vs explicit-save behavior is consistent, and success text depends on actual save result.
- Replace query-token subtitle URLs where possible; sanitize URLs and headers at the log sink; add rotation/retention and surface logger write failures.
- Namespace or clear image and preview caches on account/server switch; enforce strict size/TTL eviction and temp sweeps.
- Add focused tests for redaction, account switching, cache cleanup, and server-error handling.

### K.6 Establish settings schema versioning and update/rollback safety

- Use `AppSettings.Version` as an actual schema version; add an ordered migration registry with fixtures for every supported prior version.
- Before migration, create a validated backup; on unknown newer schema, refuse to overwrite and preserve the file for a newer build.
- For production distribution, introduce versioned install directories with atomic switching, updater/installer signing, and rollback that includes compatible configuration handling.
- Keep the dev publish script clearly development-only; do not rely on a mutable artifact directory as the production update mechanism.

### K.7 Verification and acceptance plan

- Run the existing test suite and add new integration-style tests for storage failures, DPAPI round-trip, profile lifecycle, remote PIN/token auth, playback-report recovery, and redaction.
- Acceptance criteria: no plaintext secrets in primary/backup/corrupt JSON or logs; failed save never displays success; corrupt primary never overwrites a valid backup; remember-off leaves no stored secret; duplicate profile has a new DeviceId and no copied credentials; kill/restart during playback yields a reconciled server position or explicitly retryable pending report; remote server does not expose legacy default PIN over non-TLS LAN by default.
- Record verification status per area after tests run and update the classification table; class 1 should only be assigned to areas with executed runtime evidence.

---

## L. Evidence and Source References

### Primary source files

| File | Relevant lines | Used for |
|---|---|---|
| `src/EmbyLauncher.Core/Services/SettingsManager.cs` | `28`, `46-173`, `178-288`, `290-410` | Storage paths, load/backup/corruption handling, atomic write, silent save failures, profile duplication/deletion, DPAPI secrets, Connect session storage |
| `src/EmbyLauncher.Core/Models/Settings.cs` | `53-90`, `99-173`, `130-154`, `156-173`, `200-379` | Profile/DeviceId/remember defaults, plaintext VLC password and remote PIN, global settings, personalization DTOs, AppSettings.Version |
| `src/EmbyLauncher.Core/Services/ConnectionManager.cs` | `127-204`, `385-420`, `514-709`, `756-901`, `1243-1385` | Connect session save/clear, credential gating, Connect server save, restore/recovery, disconnect/reconnect, server refresh/select |
| `src/EmbyLauncher.Core/Services/PlaybackSessionManager.cs` | `56-159`, `161-244`, `250-395` | Session IDs, start/progress/stop reporting, throttling, pre-ack flags, failure handling, dispose behavior |
| `src/EmbyLauncher.Core/Services/PlaybackManager.cs` | `135-166`, `247-356`, `441-511`, `593-720` | Resume, external playback/stop push, stop ordering, remote commands, executable auto-save |
| `src/EmbyLauncher.Core/Services/EmbyApiClient.cs` | `828-944`, `946-967`, `1057-1074`, `1214-1237` | Resume/Latest/home/NextUp/Favorites/played APIs, subtitle token URL, playstate endpoints |
| `src/EmbyLauncher.App/App.xaml.cs` | `41-137`, `200-303` | Startup/restore gating, unhandled exception handlers, shutdown waits, fire-and-forget teardown |
| `src/EmbyLauncher.Core/Services/AppLogger.cs` | `44-70`, `107-139`, `160-174` | Log paths, append/swallow behavior, in-memory ring, regex redaction |
| `src/EmbyLauncher.Core/Services/ImageCache.cs` | `33-36`, `53-57`, `148-168`, `170-217`, `221-262` | Local cache path, naming, atomic writes, best-effort eviction, no switch purge |
| `src/EmbyLauncher.Core/Remote/RemoteSessionStore.cs` | `37-162` | Hashed tokens, 30-day lifetime, load/save behavior, atomic file move, error logging/locking |
| `src/EmbyLauncher.Core/Remote/EmbyRemoteServer.cs` | `96-110`, `341-389`, `1265-1280`, `1660-1714`, `1909` | TCP/HTTP startup, WebSocket/PIN authentication, legacy PIN path, rate limiting, CORS/header handling |
| `src/EmbyLauncher.Core/Remote/RemotePlayerSettingsService.cs` | `78-172` | Path validation, mutation, unchecked settings save |
| `src/EmbyLauncher.App/ViewModels/CatalogViewModels.cs` | `367-375`, `438-500`, `540-660`, `1227-1249`, `2040-2057` | Home cache TTL/in-flight cache, server favorite/played updates, server sections/legacy fallback, view invalidation, external-player toggle save |
| `src/EmbyLauncher.App/ViewModels/SettingsViewModels.cs` | `163-165`, `284-288`, `356-649`, `716-774`, `1077-1094` | Local section list, auto-saving setters, unconditional save/reset status, server profile-name admin |
| `src/EmbyLauncher.App/ViewModels/RemoteBindingSettingsViewModel.cs` | `145-180`, `385-424` | Binding reload/save, duplicate validation, unconditional saved/applied message |
| `src/EmbyLauncher.App/ViewModels/SetupViewModel.cs` | `104`, `1046-1116`, `1473-1566`, `1732-1788`, `1891-1892` | Remember Connect, pending profile construction/forced RememberCredentials, verify/delete/rename/duplicate flows |
| `src/EmbyLauncher.App/ViewModels/UsersSettingsViewModel.cs` | `118`, `205-298` | Switch/remove/re-auth flows, active-profile disconnect without clear, remove sequence |
| `src/EmbyLauncher.App/ViewModels/RemoteViewModel.cs` | `55-80`, `139` | Remote settings wiring, session store path, remote server options, PIN display binding |
| `src/EmbyLauncher.App/Services/PictureInPictureService.cs` | `103-118` | PiP mode persistence and shutdown preparation |
| `src/EmbyLauncher.App/Services/Remote/LiveVideoPreviewService.cs` | `55-56`, `534-546` | Preview temp directory and best-effort old-frame cleanup |
| `Start Emby Client DEV.bat` | `34-101` | Running-app guard, debug artifact cleanup, publish/run flow |
| `src/EmbyLauncher.App/EmbyLauncher.App.csproj` | `47`, `54` | Debug/release publish directories |
| `README.md` | `30-59`, `80-82`, `213-221` | Documented build outputs and DPAPI/secrets claims contradicted by code |

### Tests reviewed statically, not executed

- `tests/EmbyLauncher.Tests/Program.cs` contains checks covering settings backup/corruption, DPAPI credential storage, profile duplicate/delete/default/reconnect/switch flows, Connect token persistence/restore, remote-session persistence/auth, external player/PiP/artwork/sidebar settings, and stubbed/live data paths (for example `:293`, `:379`, `:512`, `:528-567`, `:971-1064`, `:1168` onward, `:2092-2098`, `:2679`).
- **Verification status:** static existence only. The suite was not run; passing behavior is unverified. Some tests may also need expansion to cover the failure, concurrency, and security cases listed above.

### Runtime inventory notes

- Read-only metadata inspection found the roaming settings folder containing `settings.json`, `settings.json.bak`, `secrets.dat`, and `remote_sessions.json` (4 files / 11,538 bytes at inspection), no corrupt copies at that moment.
- Local image cache metadata showed 1,237 files / 62,711,616 bytes; release/debug log metadata and artifact log counts are listed in B.1.
- No file contents beyond source code, no DPAPI decryption, and no actual user credentials/tokens/passwords were used in this report.

### Audit limitations

- This is not a penetration test, runtime test report, or recovery drill. Claims about disk failure, DPAPI behavior, Emby server responses, remote authentication, and crash recovery are based on source analysis and remain **unverified** until exercised.
- The repository contained pre-existing uncommitted/untracked changes; they were left untouched and this report does not attempt to attribute or review those changes separately.
- No implementation changes were made in this audit.
