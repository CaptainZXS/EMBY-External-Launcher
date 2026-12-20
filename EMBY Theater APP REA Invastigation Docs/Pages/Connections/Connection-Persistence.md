# Connections — Connection Persistence

Evidence: `[SRC-WEB]` `modules/emby-apiclient/credentials.js` (read in full; key `servercredentials3`),
`connectionmanager.js` (server record management, `apiclientcreated`), `appSettings` usage;
`[SRC-ELEC]` `main.js` (`userDataPath` arg, `windowstate.json`, `app.setPath('userData', ...)`),
`loadStartInfo`; `[SRC-WIN]` `App/DeviceId.cs` (`data/device.txt`), `ApplicationPaths`;
`[SRC-RUNTIME]` `userdata/` directory listing showed Chromium `Local Storage`, `Service Worker`,
`Cache`, `Cookies`, `Preferences`, `databases`, `GPUCache`, etc. under Electron userData; current
launcher `SettingsManager` (`settings.json`, DPAPI `secrets.dat`).

## 1. Where the reference stores what

| Data | Where | Details |
| --- | --- | --- |
| Server credentials + tokens | Web app storage key `servercredentials3` (via `servicelocator.appStorage` → browser local storage / IndexedDB in Electron userData) | JSON `{ Servers: [ { Id, Name, ManualAddress, LocalAddress, RemoteAddress, AccessToken, UserId, Users, ExchangeToken, DateLastAccessed, IsLocalServer, ManualAddressOnly, ConnectServerId, LastConnectionMode, WakeOnLanInfos } ] }`; plaintext in the profile (not DPAPI); `Credentials.prototype.credentials(data)` persists and emits `credentialsupdated`; `clear()` removes key. `[SRC-WEB]` `credentials.js` |
| Emby Connect session | Web storage / connection manager (`ConnectUserId`, `ConnectAccessToken` fields referenced in connectionmanager; exact storage key not extracted → `[UNVERIFIED]`) | `[SRC-WEB]` connectionmanager.js excerpt |
| App/device settings | Web `appSettings` (localStorage per app/user) | includes `mpv-*`, `cec-hdmiport`, `lastappinfopresent5` promo cache, TV home/focus settings, UI prefs; exact backend storage key naming `[UNVERIFIED]` |
| User display preferences (theme/show display/etc.) | Emby Server per-user settings (`usersettings/{userId}` on ≥ 4.9.0.23; legacy DisplayPreferences) | server side, follows user across clients |
| Electron browser data | `<userData>/` (passed by Windows host as `<program data>/data/electron`) | Chromium `Local Storage`, `Service Worker`, `Cache`, `Cookies`, `databases`, `Preferences`, etc. (observed directory entries in `userdata/`); contains the web app's stored tokens above |
| Window geometry/state | `<userData>/windowstate.json` (`x,y,width,height,state`) | written on window close (`onWindowClose`, uses previousBounds when fullscreen); read at startup for BrowserWindow bounds/state; fullscreen forced on Raspberry Pi (`detect-rpi`) |
| Electron plugins/scripts list | computed at runtime from `plugins/*.js`, `scripts/*` | injected in `appStartInfo` |
| Server-side sync state / device | server `Devices`, `Sessions`, etc. | from `POST Sessions/Capabilities`; device id passed as `os.hostname()` in `appStartInfo` `[SRC-ELEC]`, while WinForms `DeviceId` is a GUID in `data/device.txt` `[SRC-WIN]` (inconsistent identity across layers) |
| App log files | WinForms `SimpleLogManager` under `<ProgramData>/logs/theater-*.log`; Electron stdout/stderr | `[SRC-WIN]` Program.cs |
| Autorun | `BaseApplicationConfiguration.RunAtStartup` saved in config XML via `TheaterServer` `runatstartup-*` + shortcut copy in Startup folder | `[SRC-WIN]` `ApplicationHost.ConfigureAutoRunAtStartup` |

## 2. Current launcher persistence (baseline; `README.md`, `settings.cs`, `SettingsManager`)

| Data | Where | Details |
| --- | --- | --- |
| App settings, profiles, local preferences | `%APPDATA%\Emby External Launcher\settings.json` | `AppSettings`: `ActiveProfileId`, `Profiles`, `Players`, `PathMappings`, `ProgressIntervalSeconds`, `ReconnectIntervalSeconds`, `HttpTimeoutSeconds`, `RememberCredentials`, `MinimizeToTray`, `Performance`, `General`, `Display`, `HomeScreen`, `Playback`, `Subtitles`, `Notifications`, `Keyboard` |
| Non-secret profile fields | inside `ServerProfile` in `settings.json` | `Name`, `Url`, `AuthMethod`, `Username`, `UserId`, `UserDisplayName`, `ServerId`, `ServerName`, `ServerVersion`, `LibraryCount`, `DeviceId` (default `"E2EL-"+MachineName`), `AllowInsecureHttp`, `IsDefault`, `RememberCredentials`, `PreferredPlayer`, `LastConnected`, `LastAttempt`, `LastStatus`, `LastStatusMessage` |
| Secrets (API key / password / access token) | `%APPDATA%\Emby External Launcher\secrets.dat` (DPAPI `ProtectedData`, `CurrentUser`) | `CredentialBundle` per profile (`ProfileId`, `ApiKey`, `Password`, `AccessToken`); never in settings/logs/clipboard |
| Local-only prefs | in `settings.json` | see `Models/Settings.cs`; some not consumed (`Progess.md` B) |
| Player settings | `PlayerSettings` in `settings.json` | `VlcHttpPassword` currently plaintext in settings (known gap — must move to DPAPI); paths/args/ports/pipe names |
| Logs | `artifacts\debug\logs\launcher.log` (Debug) / release path | redacted by `AppLogger`; `artifacts\debug\logs\build.log` for build |
| Image cache | `%LOCALAPPDATA%\Emby External Launcher\ImageCache` | tag/width keyed files |
| Device identity | per-profile `ServerProfile.DeviceId` | sent to Emby for session/device identification (official client device info) |
| Window placement | not in `settings.json` (verify) | candidate improvement: persist in settings like reference |
| Theme appearance settings | `settings.json` (`General.Theme`, `Display.*`) | applied at startup; live switching gap |

## 3. Security and reliability requirements

- **Reference weakness (do not copy):** `servercredentials3` stores access tokens plaintext in web
  local storage and API requests put tokens in query strings. The launcher's DPAPI store +
  redaction must be preserved.
- **Reference strengths to adopt:** remember-login/startup behavior is configurable in app
  settings (`StartupBehavior`, `RunAtStartup`); server records keep `DateLastAccessed` and
  last-used ordering; window geometry persisted.
- **Reliability fixes already tracked (`Progess.md` B/12):** make `settings.json`/`secrets.dat`
  writes atomic (temp + replace) and lock/serialize; don't wipe all in-memory credentials on a
  single decrypt failure; surface persistence/encryption failures instead of swallowing; move
  `VlcHttpPassword` into DPAPI; widen redaction.
- **Logout semantics:** on `DisconnectAsync(revokeToken, clearSecrets)` optionally call
  `Sessions/Logout` (revoke) and clear token/password for that profile per user choice while
  keeping saved profile metadata; API keys typically remain until replaced/deleted by admin.
- **Migration/versioning:** `AppSettings.Version` currently `"1"`; add migration when schema
  changes (new preferences/properties). Unknown JSON properties should be preserved or ignored
  safely (System.Text.Json default ignores unknown on read; consider tolerant options).
- **User switching:** `UserId`/`UserDisplayName` per profile updated when user selection changes;
  secrets unchanged unless credential changes.

## Implementation Blueprint for Emby External Launcher

- **Keep** `SettingsManager` as single persistence owner: `settings.json` (non-secrets) +
  `secrets.dat` (DPAPI bundles). Do not store secrets in `ServerProfile`.
- **Phase 0 hardening (SettingsManager):**
  - atomic write helper: serialize to temp file in same directory, flush, `File.Move(temp, path,
    overwrite:true)` (or `File.Replace` with backup) for both settings and secrets;
  - per-instance lock/semaphore around load/save; no concurrent writes from UI + background;
  - on save error: log (redacted) and raise a user-visible error event/toast; on decrypt error:
    keep encrypted file intact, report which profile secret failed, do not erase others;
  - move `PlayerSettings.VlcHttpPassword` into `CredentialBundle` (new field or separate DPAPI
    entry) with migration from old plaintext value, and remove it from `settings.json`.
- **Remember/startup behavior:** wire `RememberCredentials` to restore policy (already
  `RestoreAsync`); add a `StartupBehavior` preference only if implementing sign-in-screen-at-startup
  variants; document `DefaultLandingPage` existing behavior.
- **Window placement:** save `MainWindow` bounds + `WindowState` (Normal/Maximized) in
  `settings.json` (new `WindowSettings` or in `DisplaySettings`), restore on startup with
  on-screen validation (multi-monitor changes), fullscreen restore excluded.
- **Profile ordering:** add `LastUsedUtc` (already `LastConnected`/`LastAttempt`) to sort/pick
  restore order like reference `DateLastAccessed`.
- **Secrets hygiene tests:** scan `settings.json`/`launcher.log`/clipboard payloads for test
  secret markers; assert DPAPI round-trip; assert decrypt failure isolation; atomic write test
  (simulate failure mid-write leaves old file valid); VLC password migration test.
- **Acceptance:** saved profiles survive restart; restoring with saved token works without
  secret leaks; clearing secrets removes them from `secrets.dat`; settings JSON remains readable
  and versioned; logout revoke optional works against stub.
