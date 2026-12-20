# Other — Error Handling

Evidence: `[SRC-WEB]` `modules/common/inputmanager.js`, `apiclient.js` (`authenticateUserByName`,
`getPlaybackInfo*`, `uneensureWebSocket` error paths partially), `playbackmanager.js`
(`onPlaybackError`, `triggerTranscodingFallback`, `canTriggerTranscodingFallback`),
`modules/common/dialogs/{alert,confirm}.js` usage in `settings/profile.js`/`subtitles.js`,
`themes/dark/theme.css` (`.errorBanner`, `.warningBanner`, `.errorColor`, `.warningColor`),
`settings/notifications.js` partial; `[SRC-ELEC]` `main.js` (`alert(text)` message box; process
launch errors logged via `startProcess` catch; `loadStartInfo` etc.), `shell.js`
(`getProcessClosePromise` rejects on error); `[SRC-WIN]` `SimpleLogManager`,
`UnhandledExceptionWriter`, `Program.CurrentDomain_UnhandledException` (logs + exit);
current launcher `AppLogger`, `AuthIssue` classification, `ConnectionStatus`, per-view `ErrorText`,
`Progess.md` B/F.

## 1. Reference error-handling mechanisms

| Layer | Mechanism | Evidence |
| --- | --- | --- |
| App-level unhandled errors (WinForms host) | `AppDomain.CurrentDomain.UnhandledException` logs via `UnhandledExceptionWriter` and exits with HRESULT | `[SRC-WIN]` `Program.cs:501-511` |
| Electron main process | `alert(text)` → `dialog.showMessageBox(mainWindow, {message: text, buttons:['ok']})`; `startProcess` catches launch errors and alerts "Error launching process"; errors logged to console; `loadStartInfo` callbacks tolerate missing dirs | `[SRC-ELEC]` `main.js` |
| Electron child process (external player) | `shell.exec` promise's `.promise` resolves/rejects when child closes; `onChildProcessClosed(pid, error)` triggers `events.trigger(shell,'closed',[pid,error])`; rejection visible to caller | `[SRC-ELEC]` `shell.js`, `main.js` `startProcess` |
| Web app API errors | Promise rejections from `fetch`/`apiClient.ajax`; callers `.catch`/error callbacks; 401 triggers `Unauthorized` event handling in official C# client and web connection manager session invalidation (`[INFERRED]` for web); error banners `.errorBanner` background `#cc3232`, text white; `.warningBanner` orange | `[SRC-WEB]` CSS, `apiclient.js`; `[INFERRED]` for some call sites |
| User-facing inline errors | Form validation messages, `fieldDescription` help text, `alert` dialogs for file errors (`FileNotFound`, `FileReadError`), toast/snackbar messages | `settings/profile.js`; CSS `.errorColor` `#ea3841` |
| Playback errors | `onPlaybackError(e, errorInfo)` in playback manager; `onPlaybackErrorFromPlayer` sets `errorCode`; attempts `triggerTranscodingFallback` when possible (`getTranscodingFallbackOptions`, `canTriggerTranscodingFallback`); shows message in OSD (`[INFERRED]` presentation); mpv `MPV_ERROR` events presumably trigger error path (`[INFERRED]`, exact libmpv error mapping in native binding not read) | `playbackmanager.js` excerpts |
| Server/API unavailable | API client toggles `connected` on network change; connection manager tries other addresses; UI shows offline/connection state; sign-in/startup screens show server unreachable vs auth error (distinction `[INFERRED]` from flow) | `apiclient.js` `onNetworkChanged`; `connectionmanager.js` |
| Logs | WinForms logs to files; Electron console; web app `console.*` (seen in main; runtime console errors would show in Electron stderr when `ELECTRON_ENABLE_LOGGING=1`) | `[SRC-WIN]`, `[SRC-ELEC]`, `[RUNTIME]` logs |

## 2. Current launcher error handling (baseline)

- **Services:**
  - `EmbyApiClient.Classify(Exception)` → `AuthIssue` categories; `FriendlyError` messages; `Unauthorized`
    event on 401 (`UnauthorizedException`), `EnsureUser` throws if unauthenticated/no user.
  - `ConnectionManager` maps `AuthIssue` to `ConnectionStatus` (`InvalidCredentials`,
    `ServerUnreachable`, `AuthenticationRequired`, `ConnectionError`) and status messages;
    preserves secrets on failed attempts; `MapStatus` maps `Forbidden` to generic `ConnectionError`
    (B).
  - `PlaybackManager` raises `Message` and engine `Error` events; `PlaybackSessionManager`
    logs/report failures; `WebSocketManager` detects 401 (`AccessDenied`).
  - `AppLogger` writes redacted log lines under `artifacts\debug\logs\launcher.log` (Debug) with
    legacy locations (see `Progess.md` E.6/artifacts); redaction regex currently requires 20+
    alphanumeric characters (B) and VLC password is plaintext (B).
- **ViewModels/Views:** `ErrorText` properties and inline messages; `SettingsViewModel.Report(ApiResult, success)`;
  `MainViewModel.ShowToast`; `SetupViewModel` verification history (`VerificationEntryViewModel`);
  no retry buttons / error states are cleared on reload (`Progess.md` F.6); details load is
  fire-and-forget (B); 2 test assertions were hardcoded true hiding real error checks (B).
- **Fatal errors:** WPF `DispatcherUnhandledException`/`AppDomain.UnhandledException` handlers
  registered in `App.xaml.cs` (per `Progess.md` A.2 "registers exception handlers") — verify they
  log and show a friendly dialog rather than silently dying.
- **Test diagnostics:** test host exceptions abort run without RESULT line in some cases (B).

## 3. Error taxonomy and UX requirements (target behavior)

| Category | Examples | UX |
| --- | --- | --- |
| Input/validation | Invalid URL scheme, empty username, bad gesture, invalid page size | Inline field message, prevent submit, no toast spam |
| Authentication | Wrong password/key, expired token, remote logout (WS 401) | `InvalidCredentials`/`AuthenticationRequired`; message with next step (Verify credentials / Reconnect / re-enter password); keep profile; never claim offline is auth failure |
| Authorization | 403 admin action, restricted feature | Friendly "not permitted / requires administrator" message; action buttons disabled where known (non-admin) |
| Network/offline | DNS failure, timeout, refused connection, TLS error | Offline banner/toast; keep cached content visible; Retry/Reconnect; exponential background retry; don't show raw stack traces |
| Not found | Deleted item/user (404) | Clear inline "Item no longer available" + navigate back; remove stale cache entry |
| Server 5xx / unexpected response | malformed JSON, 500 | Log details (redacted), show friendly "Server error" with detail/diagnostics copy action; preserve state |
| Playback | Engine failure, unsupported format, stream 404/transcode fail | Player error overlay with message + Retry/Stop/Back; attempt one transcode fallback; report stop with position; log |
| Persistence | Settings save failure, DPAPI failure | Visible non-blocking warning + log; do not corrupt old file; keep in-memory state |
| Image/artwork | Download failure | Keep placeholder; no user-facing error (log debug) |
| Unexpected/unhandled | NullReference etc. | Global handler logs redacted details, shows "Something went wrong" dialog with copy diagnostics, keeps app alive if safe; exits gracefully otherwise |
| WebSocket | disconnect, 401, malformed message | Reconnect with backoff; ignore/log malformed frames; 401 → re-auth state |

## Implementation Blueprint for Emby External Launcher

- **Services (`Core/Services`):**
  - Add/centralize an `ErrorPresenter`/`UserMessage` helper in App: map `AuthIssue` and
    exception categories to `{Title, Message, CanRetry, Severe}`; views bind `ErrorText` plus
    `HasError`, `RetryCommand`; avoid raw exception text in UI; put sanitized detail in
    Diagnostics only.
  - `ConnectionManager`: fix `MapStatus(Forbidden)` → permission-specific status/message or
    handle at operation level; marshal `StateChanged` to UI thread.
  - `PlaybackManager`/`PlaybackSessionManager`: surface all failures via one event; ensure stop
    report attempted even on error; log context (item id, method, source) without tokens.
  - `AppLogger`: widen redaction (tokens shorter than 20 chars, `api_key=`, `X-Emby-Token`,
    `X-Emby-Authorization`, passwords in query/args, `VlcHttpPassword`); ensure every log call
    passing URLs goes through redaction; add test scanning generated log lines with secret
    markers.
  - `WebSocketManager`: handle `AccessDenied` (already event) → `ConnectionManager`; guard
    message parsing with try/catch; cap frame size; reconnect backoff (Phase 1).
  - `SettingsManager`/`secrets.dat`: atomic writes, failure events, no wipe on decrypt failure
    (Phase 0).
- **ViewModels/Views:** replace `ErrorText` assignments with a helper that sets category and
  retry command; ensure all pages implement loading/empty/error/retry (Home, Libraries, Details,
  Search, Settings sections, Players, Diagnostics); clear stale errors on new attempt; keep
  previous content on refresh failure. Add `RetryCommand` buttons.
- **Global exception handling:** in `App.xaml.cs` handle `DispatcherUnhandledException`
  (`e.Handled = true` only for recoverable UI exceptions, log, show alert dialog); log
  unhandled domain/task exceptions; never include secrets.
- **Diagnostics:** `DiagnosticsView` shows redacted log; add "Copy diagnostics" (already via
  context menu) and error summary; no secrets.
- **Testing:** extend protocol stub for 400/401/403/404/500/timeout/malformed JSON; unit tests
  for `Classify`, retry/backoff, log redaction, error→UI mapping; UI smoke test for Retry
  commands; remove always-true test assertions (`Progess.md` B) and add outer exception guard
  so one failure still prints RESULT.
- **Acceptance:** error matrix above behaves as specified; no unhandled exception kills the app
  without a logged friendly dialog; no secret appears in logs/dialogs/copy payloads; offline
  never reported as invalid credentials; playback errors report stop once and allow retry/back.
