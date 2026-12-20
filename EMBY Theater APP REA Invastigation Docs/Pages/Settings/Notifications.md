# Settings — Notifications (User Preference)

Route: `/settings/notifications.html` → `settings/notifications.js` (6,738 bytes; fully read) with
template `contentPath:"/list/list.html"` (rendered as list view), title `Notifications`,
category Playback, `settingsType:"user"`, `order:1001`, icon `&#xe7f4;`, `featureId:"notifications"`,
`minServerVersion:"4.8.0.20"`, `searchButton:"!tv"`. Evidence: `[SRC-WEB]` `settings/notifications.js`
(full), route object in `app.js`, `modules/notificationeditor/notificationeditor.js` (referenced),
`usernotificationcontroller.js` (referenced), JS API endpoints in `notifications.js`,
`[SRC-API]` `NotificationsServiceApi.cs` (5 KB), `Model/UserNotificationInfo.cs` (11.5 KB),
`NotificationTypeInfo.cs`, `NotificationCategoryInfo.cs`, `NotificationsNotificationLevel.cs`.

## 1. What the page is

This is **server-side user notification configuration**: adding and editing notification services
(email/push/webhooks/etc. provided by Emby Server plugins) that notify the user about server
events (new media, playback, etc.). It is **not** a desktop toast toggle. The launcher's local
`NotificationPreferences` (connection/playback/server status/desktop toasts) are a different,
client-local feature.

## 2. Behavior (verified from `settings/notifications.js`)

- `UserNotificationsView` extends the generic `list/list.js` list controller:
  - `enableAlphaNumericShortcuts=false`, `enableTotalRecordCountDisplay=false`,
    `hasOtherViewButtons=true`, `supportsViewSettings=false`.
  - Adds explanatory text `NotificationsDescription` and an **Add Notification** button
    (`btnAddItem`, icon `&#xe145;` "add") into `.itemsViewSettingsContainer`; item container gets
    `readOnlyContent`; `itemsContainer.setAttribute("data-monitor","UserNotifications")`.
  - `getItemTypes()` → `["UserNotification"]`; `getSettingsKey()` → `"usernotifications"`;
    `getUserId()` → `params.userId || currentUserId`.
  - `getItems(query, signal)`:
    1. `GET Notifications/Services/Configured?UserId={userId}` → configured services;
    2. `apiClient.getNotificationTypes({userId})` — endpoint built by JS method
       `getNotificationTypes` (relative URL not extracted → `[UNVERIFIED]`; C#
       `NotificationsServiceApi` has related typed methods);
    3. `normalizeItems`: each item gets `Type="UserNotification"`, `ServerId`, and
       `EventNames` = comma-joined names of `allEventTypes` entries that contain the item's
       `EventIds` (`allEventTypes[].Events[].Id` matched against `EventIds`); returns
       `{ Items, TotalRecordCount: items.length }`.
  - List rendering options: fields `["ServiceName","FriendlyName","EventNames"]`
    (list view; `enableDefaultIcon=true`, `deleteButton=true`, `moreButton=false`,
    `largeHeading=true`, `buttonCommands=["edit","delete"]`, `draggable=false`,
    `draggableXActions=true`, action `layoutmanager.tv ? "menu" : "edit"`); view setting default
    image type `"list"`.
  - `showNewItemDialog` (Add Notification click):
    1. `GET Notifications/Services?UserId={userId}` → available notification service plugins;
    2. show action sheet (`modules/actionsheet/actionsheet.js`) with `services` mapped to
       `{ Id, Name, Icon: service.Icon || "notifications" }`, title `AddNotification`, optional
       bottom text for administrators linking to the Plugin Catalog (`PluginCatalog` route)
       when `currentUser.Policy.IsAdministrator && appHost.supports("serversetup")`;
    3. on selection, `addEntryWithService(instance, service)`:
       - `GET Notifications/Services/Defaults?UserId={userId}&NotifierKey={service.Id}` → default
         `entry`;
       - `entry.SetupModuleUrl` resolved through `pluginManager.getConfigurationResourceUrl(url)`
         and required as the entry form editor (`setFormValues` or `new EntryFormEditor({apiClient})`);
       - `new notificationeditor.default().show({entry, apiClient, eventTypes: allEventTypes,
         entryFormEditor, userId})` — the editor dialog saves the notification service
         configuration (endpoints for save/delete not extracted here → `[UNVERIFIED]`; C#
         `NotificationsServiceApi` likely wraps them; JS notification controller is
         `usernotificationcontroller.js`).
  - Delete/edit actions are handled by the generic list view/controller using
    `buttonCommands:["edit","delete"]` and the notification editor/controller.

## 3. API endpoints seen in JS / C#

| Purpose | Endpoint (from JS `getUrl`) | Notes |
| --- | --- | --- |
| Configured services for user | `GET Notifications/Services/Configured?UserId={userId}` | verified in `notifications.js` |
| Available services | `GET Notifications/Services?UserId={userId}` | verified in `notifications.js` |
| Service defaults | `GET Notifications/Services/Defaults?UserId={userId}&NotifierKey={service.Id}` | verified in `notifications.js` |
| Notification event types | `apiClient.getNotificationTypes({userId})` | JS method name verified; literal URL not extracted |
| Add/edit/delete configured service | via notification editor/controller | JS files not read; C# `NotificationsServiceApi.cs` methods (inspect generated file for typed calls) |
| Admin plugin catalog | `/plugins` route (`PluginCatalog` route name) | UI link only |

## 4. Current launcher (baseline)

`NotificationPreferences` (`Models/Settings.cs:220-226`) — all local booleans:
`ConnectionNotifications`, `PlaybackNotifications`, `ServerStatusNotifications` (default true),
`DesktopNotifications` (default false). These gate launcher toasts (`MainViewModel.ShowToast`
per `Progess.md` A.9 "notification toasts"); `DesktopNotifications` is persisted but not consumed
(`Progess.md` B). There is **no server notification configuration** in the launcher. The server
admin group doesn't include a Notifications page.

## Implementation Blueprint for Emby External Launcher

- **Clarify UI naming:** launcher's "Notifications" section is local notification preferences;
  in `SettingsView.xaml` label it "Notification Preferences (this app)" and list the local
  toggles with help text; rename if needed but keep settings key/backward compatibility.
- **Local toggles (Phase 8):**
  - Wire `ConnectionNotifications` to connection state toast events (connected, disconnected,
    auth required, unreachable) — respect per-type toggle.
  - Wire `PlaybackNotifications` to playback start/stop/errors/toasts from `PlaybackManager`.
  - Wire `ServerStatusNotifications` to server session/task events if/when a notification
    channel exists; currently map to admin/status toasts (e.g., WebSocket AccessDenied,
    server info refresh failures) — if no producer exists, keep setting but document honestly;
    don't leave invisible.
  - Wire `DesktopNotifications` using a tray/NotifyIcon balloon or Windows toast if the app adds
    a tray icon (out of scope now); until then either hide the control or mark "requires system
    tray support" so it isn't a dead setting. Preferred: hide until implemented.
- **Server notifications (optional Phase 8 extension, needs verification):** if product wants
  parity with the reference page, add `GetConfiguredNotificationsAsync(userId)` →
  `GET Notifications/Services/Configured`, `GetNotificationServicesAsync(userId)` →
  `GET Notifications/Services`, `GetNotificationDefaultsAsync(userId, key)`, editor for
  name/events/enabled, and delete/edit using generated `NotificationsServiceApi` methods (inspect
  exact method names/endpoints; add live read-only probe first). This is a large surface with
  plugin-provided setup modules (web-only); a native launcher can only support services with
  simple field forms. Recommend marking server notification service configuration as **deferred**
  unless required; document in `Progress.md`.
- **Never** call unverified mutation endpoints; test with disposable user only.
- **Acceptance tests:** local toggles suppress/show corresponding toasts (unit tests around
  `ShowToast` gating); hidden dead controls removed; if server config added: list configured
  services with event names, delete asks confirmation, add flow uses defaults, 403 for
  non-permitted users shown cleanly.
