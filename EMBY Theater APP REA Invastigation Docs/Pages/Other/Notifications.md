# Other — Notifications

Evidence: `[SRC-WEB]` import map (`toast` → `modules/toast/toast.js`, `notifications` settings
page, `NotificationsServiceApi`/`UserNotificationInfo` in `[SRC-API]`), `settings/notifications.js`
(full), `apphost.js` (`soundeffects` feature), `apiclient.js` (`ensureWebSocket`,
`Notifications` endpoints not extracted in JS), `[SRC-ELEC]` `main.js` (`alert` dialog helper),
`[SRC-WIN]` no notifications; current launcher `MainViewModel.ShowToast`, `NotificationPreferences`
and settings toggles (`Progess.md` A.9), `ContextMenuBehavior` not related.

## 1. Notification types in the reference

### 1.1 In-app toasts and messages
- Web module `modules/toast/toast.js` (listed in import map) shows transient toast/snackbars
  (theme.css has `.toast-large` rule with white text and `.toast`-like surfaces). Used for
  feedback like "Added to favorites", "Marked played", save confirmations, network messages.
- `modules/common/dialogs/alert.js` for blocking alert text; `confirm.js` for confirmations;
  both are promise-based dialogs (`alert(options)`, `confirm(options)` — confirm returns
  resolved/rejected promise; used with custom title/text/confirm button/primary action).
- **Sound effects** for navigation/actions exist in the web app via `soundEffectsManager` /
  `soundEffectsPlayer` modules and app setting `LabelSoundEffects` (`settings/appgeneral.html`);
  `apphost.supports('soundeffects')` listed in `apphost.js`.

### 1.2 Server-side user notifications (Emby Server feature)
- The hosted web settings page `/settings/notifications.html` manages **server notification
  services** for the user (see [Settings → Notifications](../Settings/Notifications.md)):
  configured notification services (`Notifications/Services/Configured`), available services
  (`Notifications/Services`), defaults (`Notifications/Services/Defaults`), event types
  (`getNotificationTypes`). The server sends notifications (email/webhook/etc. via server
  plugins) according to this configuration.
- Official C# client exposes `NotificationsServiceApi.cs` (5 KB) and models
  `UserNotificationInfo`, `NotificationTypeInfo`, `NotificationCategoryInfo`; used for admin/
  notification management, not device toasts.
- WebSocket/event channel: server pushes user notifications/session events over the API client's
  event system (`events.on(apiClient, "message", ...)` seen in `createApiKey` handler);
  message payloads include `MessageType` and `Data` (e.g., `"ApiKeyCreated"`). Toast/notification
  presentation of such messages is client UI behavior (`[INFERRED]` from message events).
- No OS-level desktop toast integration was verified in the Electron shell; Electron's
  `alert()` (`dialog.showMessageBox`) is used only for process-launch errors in `main.js`'s
  `startProcess` catch.

## 2. Current launcher notifications (baseline)

- `NotificationPreferences` (`Models/Settings.cs:220-226`): `ConnectionNotifications`,
  `PlaybackNotifications`, `ServerStatusNotifications` (true), `DesktopNotifications` (false;
  persisted but not consumed per `Progess.md` B).
- `MainViewModel.ShowToast(string message)` shows in-app toasts; called from connection
  lifecycle and various commands (per `Progess.md` A.9 "notification toasts"); duration/appearance
  defined in `MainWindow.xaml`/`MainViewModel` (inspect if changing).
- Settings `Notifications` section (`SettingsViewModel`, `SettingsView.xaml`) binds the local
  toggles; per `Progess.md` B, `DesktopNotifications` is unused.
- No server notification management, no desktop/tray notifications, no sound effects, no alert
  modal dialog system (errors mostly inline text/toasts).

## 3. Gaps vs reference

| Capability | Reference | Launcher |
| --- | --- | --- |
| In-app toast feedback | Web `toast` module | Exists (`ShowToast`) |
| Local pref toggles | App settings + server notification page (different purposes) | Local toggles exist, partly wired |
| Desktop OS notifications | Not verified in reference | `DesktopNotifications` persisted but unused (decide: implement or remove/hide) |
| Server notification service configuration | Yes (web settings page + Notifications API) | Not implemented (defer, see Settings/Notifications blueprint) |
| Alert/confirm dialogs | Promise-based `alert`/`confirm` | No custom dialog system; use for destructive actions (delete profile, clear cache, confirm exit) |
| Sound effects | Optional web feature | Not needed for native launcher |
| Server-pushed message events | WebSocket/api events; `message` event | `WebSocketManager` handles typed commands; general messages/notifications not surfaced (`[UNVERIFIED]` current) |

## Implementation Blueprint for Emby External Launcher

- **Centralize toast policy:** route all `ShowToast` calls through notification preference
  filters:
  - `ConnectionNotifications` gates connection/auth status toasts (connected, disconnected,
    auth required, unreachable) — but never suppress *critical* errors that block the user?
    Decide: suppress routine success/info toasts, always show blocking errors as inline banner.
  - `PlaybackNotifications` gates playback start/stop/error toasts (e.g., "Playback started",
    "Playback failed", "Session not reported") — avoid noisy start toasts by default? Keep
    only errors/meaningful events unless currently showing start toasts; check current callers.
  - `ServerStatusNotifications` gates admin/server status messages (e.g., WebSocket AccessDenied,
    token expired, task started/stopped) where surfaced.
  - `DesktopNotifications`: either (a) implement tray icon (`System.Windows.Forms.NotifyIcon` or
    custom tray host) and show balloon/toast for the same events when enabled, or (b) remove the
    setting from the UI until implemented, documenting in `Progress.md`. Do not leave a dead
    toggle.
- **Confirmation/alert dialogs:** add a small `DialogService` in the App project using a styled
  WPF modal window (consistent with **Dialog styles** in `04-Design-System.md`) with
  `ConfirmAsync(title, message, confirmText, cancelText)` and `AlertAsync`; use for destructive
  actions: delete saved profile, delete user/library (admin), clear image cache, confirm exit
  (`GeneralSettings.ConfirmBeforeExit`), remove avatar, clear saved track selections.
- **Server notifications:** defer; if implemented, read-only list of configured notification
  services with delete/edit (needs generated `NotificationsServiceApi` verification and
  disposable-user tests). Keep clearly separate from local toast prefs.
- **Message events:** inspect `WebSocketManager.HandleMessage` for message types; surface
  `message` events relevant to user (e.g., server messages) via toast/notification center if
  types are documented; do not guess server message formats.
- **Acceptance tests:** toggle each local pref and verify corresponding toast suppressed/shown;
  critical errors still visible; confirmation required for destructive actions; no dead
  `DesktopNotifications` control; no secrets in toast text; toast queue doesn't overlap/
  block UI.
