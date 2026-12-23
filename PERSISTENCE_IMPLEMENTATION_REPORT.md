# Persistence, Security & Data Integrity Implementation Report

**Project:** `D:\Project\EMBY External Launcher`  
**Implementation date:** 2026-12-21  
**Baseline audit:** `PERSISTENCE_AUDIT_REPORT.md`

## 1. Original audit findings

The implementation baseline was the persistence audit, which identified:

- Plaintext `VlcHttpPassword` and `Remote.Pin` in settings/backups, plus a shipped remote PIN default and all-interface binding.
- `SettingsManager.Save()` swallowing failures and a backup rotation that could overwrite a good `.bak` with a corrupt primary.
- Inconsistent remember-credentials behavior, forced profile remember, credential copying on duplicate profiles, shared DeviceIds and profile delete/verify races.
- Best-effort playback progress/stop reporting, stop marked before acknowledgment, fire-and-forget disposal and shutdown loss.
- Misleading personalization save/reset UI.
- No config schema migration chain, no database schema/outbox and no updater/rollback foundation.
- Plaintext logs with pattern-only redaction and no rotation; tokens in subtitle URLs.
- Unscoped artwork caches and temp preview cleanup gaps.
- Emby user state correctly centered on the server, but without retry/offline reconciliation.

## 2. Root causes addressed

- Persistence was previously an implicit collection of flat files (`%APPDATA%`, `%LOCALAPPDATA%`, exe-side logs) with no versioned data root.
- Sensitive launcher values lived in the settings DTO and were serialized like ordinary preferences.
- Save APIs returned `void`, so callers could not behave honestly on failure.
- Profile/credential operations were multi-step, non-atomic and shared mutable profile objects.
- Playback state existed only in memory and report flags were set before server results.
- Settings migrations were ad hoc string checks with no schema boundary.

## 3. New storage architecture

Implemented a centralized, versioned storage layout via `StorageLocation` and `StorageLocationResolver`:

- Development workspace: `<project root>\data\`.
- Writable portable installation: `<installation>\data\`.
- Protected installation directory (e.g. Program Files): `%LOCALAPPDATA%\EMBY External Launcher\data\`.
- Explicit override for isolated tests/operations: `EMBY_LAUNCHER_DATA_DIR`.

Layout:

```text
data/
  config/settings.json
  config/remote_sessions.json
  backups/settings.json.bak
  backups/settings.json.bak.2
  backups/settings.pre-v1-*.json
  credentials/secrets.dat
  credentials/remote-tls.pfx.dat
  database/launcher.db
  recovery/persistence-state.json
  cache/artwork/<account-scope-hash>/
  cache/metadata/
  cache/temporary/
  logs/launcher.log (+ rotated launcher.log.1...)
  storage-format.json
```

The selected root/metadata mode is recorded in a LocalAppData locator keyed by installation base path. Restarts reuse the same store rather than silently creating an empty one. A failed writable-portable probe falls back to LocalAppData and records the reason for diagnostics.

Legacy roaming files (`settings.json`, `.bak`, `secrets.dat`, `remote_sessions.json`) are copied into the structured layout without deleting originals. Legacy artwork cache is deliberately not copied or deleted; the new account-scoped cache repopulates on demand.

## 4. Actual data directory

- **Development active directory:** `D:\Project\EMBY External Launcher\data\`.
- Verified by a real Debug launch: storage log reports `mode=Development, root=D:\Project\EMBY External Launcher\data, layout=v2`; legacy roaming data migrated and existing saved account restored.
- Verified isolated runtime mode via `EMBY_LAUNCHER_DATA_DIR` at `C:\Users\DELL\AppData\Local\Temp\opencode\emby-runtime-smoke-clean` with the expected structured layout, no legacy import, and clean exit code 0.
- Build output under `artifacts\debug` remained separate; republishing the Debug app did not change or delete the data files (hash and file-count checks passed).

## 5. Encryption implementation

- Added `CredentialProtectionService` using Windows DPAPI `CurrentUser` scope with a versioned magic-tagged envelope (`E2EL-CRED-V2`), while still reading legacy raw-DPAPI `secrets.dat` for migration.
- All profile Emby credentials, Emby Connect tokens and launcher secrets are stored in `credentials/secrets.dat`.
- `VlcHttpPassword` and `Remote.Pin` are `[JsonIgnore]` runtime values loaded from DPAPI; they are never serialized to `settings.json` or backups.
- Per-install remote TLS certificate PFX is also DPAPI protected in `credentials/remote-tls.pfx.dat`.
- Failed decryption sets an explicit failure status, preserves the encrypted file untouched, prevents overwrite with an empty store and exposes a diagnostics recovery action that archives the unreadable file instead of deleting it.

## 6. Credential migration

- Settings schema migration reads legacy JSON fields for `Players.VlcHttpPassword` and `Remote.Pin` before rewriting the file.
- Legacy VLC password is encrypted into DPAPI and cleared from JSON.
- Legacy PINs are never carried forward as authentication credentials; a fresh per-install 8-digit PIN is generated, encrypted and shown on the Remote page for explicit pairing.
- Profile credential records for remember-off profiles are removed during migration/load; global remember-off removes profile and Connect secrets.
- Existing `secrets.dat` records are migrated read-compatible; a legacy VLC password was verified end-to-end in regression tests and in the real development data migration.

## 7. Settings and backup reliability

- `SettingsManager.Save()` now returns `SettingsSaveResult` (`Success`, `Error`, `BackupUpdated`, `SecretsUpdated`, path/time), and no longer reports success on failure.
- Serialized JSON is validated before write; a temp file is written with `WriteThrough` and flushed, validated again, then atomically swapped into place.
- Backups are promoted only from a valid parsed primary; a rolling second backup is preserved. Corrupt primary is preserved as `settings.json.corrupt-*` and never promoted over a good backup.
- Unsupported newer schema is preserved as `settings.json.unsupported-*`; save is blocked instead of overwriting it.
- Missing primary recovers from the newest valid backup; corrupt primary + corrupt backup starts in memory defaults but blocks writes and preserves originals.
- Migration creates a pre-migration backup before writing the new schema.
- Atomic file/write and secret-store writes restore in-memory state on failure.
- UI consumers check save results: explicit settings save, auto-saving settings, remote key bindings, PiP, external-player settings, remote volume/shuffle/repeat, sidebar, player detection and window layout; failures surface error status/toast and do not claim success.

## 8. Account lifecycle improvements

- `BuildPendingProfile` no longer forces `RememberCredentials = true`; the wizard sign-in step exposes a remember checkbox, and Emby Connect already has one.
- Credential save is gated by both global and profile remember; turning either off removes existing profile/Connect secrets.
- Profile duplication creates a fresh GUID DeviceId, does not copy credentials, sets remember false and requires sign-in.
- New profiles default to unique GUID-based DeviceIds; migration normalizes duplicate DeviceIds.
- Delete paths await disconnect with secret cleanup and roll back deletion if credential cleanup fails; `SettingsManager.RemoveProfile` stores secrets separately with orphan cleanup on load.
- Verification uses a pending clone, does not persist or activate a profile until verification/auth succeeds, and only commits on success.
- Wizard/legacy connect uses pending copies; failed sign-in does not persist edited/new profile state.
- Account switch rollback restores the prior default/active profile when reconnect fails.
- Per-user/per-server preference scopes are captured/applied on connect, user selection and switch; a persisted last-active scope key prevents first-login leakage across restarts.

## 9. Playback reporting improvements

- Added SQLite `PersistenceDatabase` (schema v1, WAL, busy timeout, interrupted `SENDING` recovery) and transactional `PlaybackReportQueue`.
- Reports are queued before sending:
  - Start, progress (pause/resume/seek/volume/track), and stop.
  - Progress upserts per session; stop supersedes queued progress.
  - Duplicate reports are deduplicated by profile/session/kind.
- States: `Pending`, `Sending`, `Acknowledged`, `RetryRequired`, `PermanentFailure`, `Superseded`.
- Stop is acknowledged only after Emby accepts the call; failed stop remains queued. `StopReportAcknowledged` reflects real success.
- Background retry loop with capped exponential backoff; queue rows persist across restart.
- Startup/reconnect replays pending reports for the active profile with ordering (start → progress → stop) and context checks.
- Recovered progress/stop reports are checked against current server `UserData.PlaybackPositionTicks`; stale reports that would regress newer server positions are marked `Superseded`.
- Shutdown now persists pending stop first, attempts final report with a bounded wait (5s stop + 2s flush), and leaves unacknowledged rows for replay.
- External player exit captures the final observed player position before reporting stop; periodic polls continue during playback.
- Queue contains no authentication tokens.

## 10. Continue Watching synchronization

- Emby remains authoritative: Home reads server-provided sections on supported servers and Resume/Latest/Next Up in fallback paths.
- After playback ends (`Stopped`/`Completed`/`Failed`), Home is force-refreshed on the UI thread so server-updated Continue Watching/resume data is shown.
- Home is force-refreshed on reconnect and account switch (`OnConnectedAsync`), and catalog views invalidate by server/user key.
- Real Emby verification: restored existing saved profile against the local Emby 4.10.3.0 server; log confirmed successful authentication, WebSocket start, and `Home: Loaded 5 server home section(s)`.
- Live playback reporting and live Continue Watching mutation were not exercised against the real server during this run; deterministic stub tests cover start/progress/stop, failure, retry, acknowledgment and duplicate prevention.

## 11. Personalization persistence

- Global preferences: General, Display, Keyboard, Remote, PiP, Performance, Players, window layout and notifications remain locally persisted.
- Per-Emby-user: HomeScreen, PlaybackPreferences and SubtitlePreferences are stored in `UserPreferences[server|user]`.
- Per-server: PathMappings are stored in `ServerPreferences[server]`.
- Scope activation captures the previous account/server values and applies the target values; reload restores scopes and last active scope.
- Save status/reporting updated across settings proxies, remote bindings, players, PiP, player views, catalog view mode/player toggles, remote volume and window closing.
- Added WindowSettings persistence for maximized/normal state and normal bounds; "Start maximized (fullscreen)" is exposed in General.
- Existing settings UI bindings and visual design were preserved; only status/failure handling, new remember/LAN/start-maximized controls and diagnostics persistence card were added.

## 12. Cache isolation and cleanup

- `ImageCache` now writes under `data/cache/artwork/<hash(server|user)>`, not the legacy shared LocalAppData folder.
- Artwork files are validated by image signature before reuse; corrupt/partial files are deleted.
- Downloads write flushed temp files, validate them, then move atomically; abandoned temp files older than one hour are removed by eviction.
- Cache cap applies across all account scopes; account/server switch clears old artwork scopes through `ImageCacheMaintenance.Clear`.
- Live preview temp frames remain under `%TEMP%\emby-launcher-preview` with best-effort cleanup; they are transient and contain no credentials.
- Diagnostics reports total cache size.

## 13. Log security

- Added `SensitiveDataSanitizer` used by `AppLogger` and queue error storage:
  - Authorization/X-Emby-Authorization headers, Bearer/Basic values, Emby `Token="..."`, `X-Emby-Token`, `X-Pairing-Pin`, query parameters (`api_key`, tokens, PIN, passwords), key/value secret forms and JSON secret fields.
- Redaction happens before both UI ring buffer and disk writes.
- Logs rotate at 5 MB and retain up to 5 files with safe lock-guarded writes and size limits; diagnostic write failure is tracked as `LastWriteError`.
- Tokens remain in unavoidable Emby player/media URLs for external players (protocol requirement), but URLs and exception text are sanitized before logging and no token appears in the runtime log verification (`WebSocket: ...api_key=<redacted>`).
- Title/player errors and diagnostics remain free of decrypted credentials.

## 14. Schema versioning and migrations

- **Configuration schema:** `AppSettings.Version` now actively managed, current `v2`. `SettingsManager` validates version, migrates v1 → v2, records pre-migration backup and migration timestamp, and refuses to overwrite unsupported newer versions. Config, application and database versions are distinct.
- **Database schema:** SQLite `PRAGMA user_version` managed by `PersistenceDatabase` (current v1) with transactional migration scaffolding and unsupported-version refusal; interrupted `Sending` rows are reset to retry on initialization.
- **Update foundation:** persistent data is independent of `artifacts\debug`/`artifacts\release`; rebuilding/re-publishing preserves it. No installer/updater/distribution pipeline was added because the existing project had none and the task asked not to introduce an unnecessary one; versioned config/DB migration and docs provide the compatibility foundation.

## 15. Files and classes modified / added

**Core added**

- `src/EmbyLauncher.Core/Services/StorageLocation.cs` — resolver, structured layout, locator, legacy migration.
- `src/EmbyLauncher.Core/Services/CredentialProtectionService.cs` — versioned DPAPI envelope/load/save.
- `src/EmbyLauncher.Core/Services/PersistenceModels.cs` — results, pending report, diagnostics/state DTOs.
- `src/EmbyLauncher.Core/Services/PersistenceStateStore.cs` — atomic recovery state.
- `src/EmbyLauncher.Core/Services/PersistenceDatabase.cs` — SQLite schema/migrations and `PlaybackReportQueue`.
- `src/EmbyLauncher.Core/Services/AtomicFile.cs` — flushed atomic replacement helper.
- `src/EmbyLauncher.Core/Services/SensitiveDataSanitizer.cs` — centralized redaction.
- `src/EmbyLauncher.Core/Remote/RemoteTlsCertificateStore.cs` — DPAPI-protected self-signed TLS cert.

**Core modified**

- `Models/Settings.cs` — schema v2, WindowSettings, scoped preferences, DPAPI-backed runtime secret properties, safe remote defaults, unique DeviceIds, extra CredentialBundle fields.
- `Services/SettingsManager.cs` — result-based reliable save, backup rotation/validation, schema/secret migration, credential policy, profile lifecycle, preference scopes, diagnostics, recovery.
- `Services/AppLogger.cs` — sanitizer, rotation, size limits, write-failure status.
- `Services/ConnectionManager.cs` — remember/purge lifecycle, pending profile safety, scope/cache/sync hooks, pending playback flush, secret failure handling.
- `Services/PlaybackSessionManager.cs` — durable queue reporting, acknowledgment state, retry loop, replay/conflict checks, safe dispose.
- `Services/PlaybackManager.cs` — bounded flush helper, final external position capture, save-result check.
- `Services/ImageCache.cs` — scope isolation, validation, temp cleanup, global eviction, maintenance helpers.
- `Remote/RemoteModels.cs`, `Remote/RemoteNetwork.cs`, `Remote/EmbyRemoteServer.cs`, `Remote/RemoteDiscoveryResponder.cs`, `Remote/RemotePlayerSettingsService.cs` — secure defaults, TLS listener, PIN auth gate, discovery metadata, save failure handling.
- `EmbyLauncher.Core.csproj` — added `Microsoft.Data.Sqlite` 8.0.11.

**App modified**

- `App.xaml.cs` — storage resolver/logger path, legacy migration, startup remember-off cleanup, shutdown flush/queue reporting.
- `MainWindow.xaml.cs`, `ViewModels/SettingsViewModels.cs`, `Views/SettingsView.xaml` — window layout, remember/global controls, honest persistence status, reset consistency.
- `ViewModels/RemoteViewModel.cs`, `Views/RemoteView.xaml` — LAN opt-in TLS, generated PIN options, protected certificate, save checks.
- `ViewModels/SetupViewModel.cs`, `Views/SetupView.xaml`, `ViewModels/UsersSettingsViewModel.cs` — remember selection, pending copies/verify commit, awaited delete/cleanup, switch rollback.
- `ViewModels/RemoteBindingSettingsViewModel.cs`, `Services/PictureInPictureService.cs`, `ViewModels/PlayerViewModels.cs`, `ViewModels/CatalogViewModels.cs`, `Services/Remote/EmbyRemotePlaybackController.cs`, `ViewModels/AppViewModels.cs` — save-result checking, player volume/shuffle/repeat failures, Continue Watching refresh, diagnostics, cache factory scoping.
- `Views/PlayersView.xaml(.cs)` — VLC password masked with PasswordBox.
- `Views/DiagnosticsView.xaml` + `DiagnosticsViewModel` — persistence/storage diagnostics and credential recovery action.

**Tests/docs**

- `tests/EmbyLauncher.Tests/PersistenceRegressionTests.cs` (new) and `Program.cs` updates (duplicate-profile expectation corrected, StubEmbyServer playback failure toggle, regression suite invocation).
- `README.md`, `.gitignore` — storage/security/migration docs and ignored `data/`.
- `PERSISTENCE_IMPLEMENTATION_REPORT.md` — this report.

Pre-existing uncommitted/untracked project changes were preserved and not reverted.

## 16. Automated test results

Final test run:

```text
dotnet build EmbyExternalLauncher.slnx -c Debug
Build succeeded. 0 Warning(s), 0 Error(s).

dotnet run --project tests\EmbyLauncher.Tests\EmbyLauncher.Tests.csproj -c Debug --no-build
RESULT: 370 passed, 0 failed
```

Coverage added/verified includes:

- Storage resolver: dev/portable/installed fallback, persisted locator, explicit override.
- Legacy migration: settings/backup/secrets/sessions copied without deleting originals.
- DPAPI: encrypted launcher secrets, no plaintext in JSON/secret file, reload, corrupt-store preservation/status, profile/global remember purge, remember-off credential rejection.
- Settings recovery: save lock failure, corrupt primary not promoted, corrupt primary recovery from backup, corrupt both blocks writes, missing primary backup recovery, unsupported schema preservation, pre-migration backup.
- Versioning: v1→v2 migration and scoped preferences across switches/restart.
- Playback: SQLite schema init, start/progress upsert/order, retry backoff, stop pending vs acknowledged, progress suppression on stop, interrupted sending reset, dedupe, actual `PlaybackSessionManager` failed start/stop then recovery flush with stop not acknowledged before success and single stop request after retry.
- Logging: structured redaction, disk file no-secret check, rotation/retention limits.
- Remote: safe defaults, refused non-TLS LAN bind, successful HTTPS TLS health request with DPAPI certificate, no PIN serialized.
- Window layout persistence and account-scoped artwork cache cleanup.
- Existing 326 regressions continue to pass, including WPF view smoke tests, profile/account, remote protocol, playback with stub server, Connect tests.

## 17. Real Emby verification results

- Debug app published to `artifacts\debug\EmbyLauncher.App.exe` and launched successfully (UI process responsive, clean close).
- Isolated clean-data launch verified structured data creation, new DPAPI credential envelope, no plaintext secret properties, SQLite DB creation, clean exit code 0, second launch/restart, and preservation across a Debug republish.
- Development launch with project-root data verified legacy migration and active Emby connectivity:
  - Connected to existing local Emby Server 4.10.3.0 using restored stored access token.
  - WebSocket started (token query redacted in log).
  - `Home: Loaded 5 server home section(s)` confirmed real server-managed home/Continue Watching data retrieval path.
  - Clean exit code 0; remote listener started loopback-only with TLS.
- **Not verified on real server:** live media playback start/progress/stop and resulting real Continue Watching position mutation. Those paths were verified against deterministic protocol stubs. No claim of live playback verification is made.
- **Remote LAN client verification:** desktop TLS listener verified with HTTPS test; existing Android WebView client was not rebuilt or live-paired in this run.

## 18. Remaining limitations

- **Android LAN TLS compatibility:** the desktop remote listener defaults to loopback. Enabling LAN access requires TLS with a self-signed certificate generated on the PC. The existing Android client source still constructs cleartext `ws://`/`http://` URLs and does not trust the self-signed PC certificate; LAN access therefore requires a matching Android client update (TLS trust/pinning and `wss://`), while loopback/local compatibility remains. This is documented in README.
- **Self-signed TLS:** LAN clients must trust the generated local certificate; no public CA/ACME flow is implemented (inappropriate for a local-only listener).
- **VLC launch argument:** VLC's local HTTP interface requires the password as a launch argument; the password is encrypted at rest and masked in UI, but a process inspecting this user's own process command line could still see it. This is an upstream VLC limitation; it is never logged or placed in JSON.
- **Legacy artwork cache:** existing `%LOCALAPPDATA%\Emby External Launcher\ImageCache` is left untouched as old derived cache; new scoped cache starts empty, so artwork downloads again on first use.
- **DPAPI CurrentUser:** credentials intentionally cannot be migrated to another Windows user or machine; the recovery flow requires signing in again.
- **No installer/updater:** only the storage/config/DB compatibility foundation was added per scope; no installer, signing or auto-update pipeline exists yet.
- **Live Emby mutation:** real-server playback reporting and Continue Watching mutation were not exercised in this verification run; stub tests cover those behaviors deterministically.
