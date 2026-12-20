# Server Administration — Reference and Launcher Audit

Evidence: `[SRC-WEB]` route table (`routes.txt`), `navdrawercontent.js` `getAdminMenuItems`,
`dashboard/*`, `users/*`, `librarysetup/*`, `network/*`, `transcoding/*`, `server/database/*`,
`server/sync/*`, `scheduledtasks/*`, `logs/*`, `devices/*`, `plugins/*`, `apikeys/*`,
`embypremiere/*`, `metadatamanager/*` (files downloaded under
`live-evidence/.../modules/`; only selected labels/routes inspected);
`[SRC-API]` generated services (`SystemServiceApi`, `UserServiceApi`,
`LibraryStructureServiceApi`, `LibraryServiceApi`, `ScheduledTaskServiceApi`,
`ConfigurationServiceApi`, `ActivityLogServiceApi`, `LiveTvServiceApi`, `SyncServiceApi`,
`DeviceServiceApi`, `PackageServiceApi`, `SessionsServiceApi` auth keys etc.);
current launcher `src/EmbyLauncher.Core/Services/ServerAdministrationService.cs`,
`ViewModels/SettingsViewModels.cs` (`Load*Async` methods), `Views/SettingsView.xaml`,
`Progess.md` A.10, B, D.2, D.3, D.5; `Planned Implementation.md` §10.

## 1. Admin surfaces in the reference (hosted web client)

Discovered through the settings drawer's admin group (only when `user.Policy.IsAdministrator &&
showServerSettings()`) and route table. Full route list:

| Area | Routes | Controllers | Notes |
| --- | --- | --- | --- |
| Dashboard | `/dashboard`, `/dashboard.html` | `dashboard/dashboard.js` | server info, activity, active sessions summary (layout not read) |
| Server General settings | `/dashboard/settings` | `dashboard/settings.js` | server configuration editing (fields in form not inspected) |
| Release notes | `/dashboard/releasenotes.html` | `dashboard/releasenotes.js` | server release notes (`GetSystemReleasenotes`) |
| Activity log | `/serveractivity` | `dashboard/serveractivity.js` | `GetSystemActivitylogEntries` |
| Users | `/users`, `/users/user`, `/users/new` | `users/users.js`, `users/user.js`, `users/usernew.js` | user create/edit/permissions/password/library access (forms not inspected line-by-line) |
| Library setup | `/librarysetup` | `librarysetup/librarysetup.js` | virtual folders, paths, scans (`LibraryStructureServiceApi`, `LibraryServiceApi`) |
| Live TV setup | `/livetvsetup`, `/livetvsetup/guideprovider.html`, `/livetvsetup/livetvtuner.html` | `livetvsetup/*` | tuners, guide providers, channel mappings (see `../Live-TV/README.md`) |
| Network | `/network` | `network/network.js` | server network configuration |
| Transcoding | `/transcoding` | `transcoding/transcoding.js` | transcoding settings, hardware acceleration etc. |
| Database | `/database` | `server/database/database.js` | metadata/cache paths, vacuum etc. |
| Conversions / Downloads | `/conversions`, `/serverdownloads` | `server/sync/sync.js` | Sync/convert jobs and downloaded media (`SyncServiceApi`) |
| Scheduled Tasks | `/scheduledtasks`, `/scheduledtask` | `scheduledtasks/scheduledtasks.js`, `scheduledtask.js` | list, run/stop, triggers (`ScheduledTaskServiceApi`) |
| Logs | `/logs`, `/log` | `logs/logs.js`, `logs/log.js` | server log files and contents (`SystemServiceApi.GetSystemLogsQuery`, `GetSystemLogsByNameLines`) |
| Devices | `/devices`, `/devices/device.html`, `/devices/cameraupload.html` | `devices/*` | device list/options/delete, camera upload (`DeviceServiceApi`) |
| Plugins | `/plugins`, `/plugins/install` | `plugins/plugins.js`, `plugins/addpluginpage.js` | installed/available plugins, install/uninstall (`PackageServiceApi`) — gated by `supports("serversetup")`? |
| API Keys | `/apikeys` | `apikeys/apikeys.js` | list/create/delete API keys (`Auth/Keys`, `SessionsServiceApi`) |
| Emby Premiere | `/embypremiere` | `embypremiere/embypremiere.js` | activation/status page |
| Metadata Manager | `/metadatamanager` | `metadatamanager/metadatamanager.js` | metadata manager UI (admin, non-TV drawer) |
| Plugin configuration pages | `/configurationpage`, plugin routes | plugin-provided | `getConfigurationPages`, plugin settings |
| Server setup wizard | `/wizard/wizard*.html` | `wizard/*` | first-run server wizard (not a client feature) |

Header/route flags: admin routes have `roles:"admin"` or are only linked in admin menu; many
use `settingsTheme`, `headerTabs`, `helpUrl` support articles.

## 2. Current launcher server administration (baseline)

`ServerAdministrationService.cs` wraps generated APIs. Verified methods (from source inspection):

| Launcher method | Generated API used | Status (per `Progess.md`/source) |
| --- | --- | --- |
| `GetDashboardAsync` | `SystemServiceApi` (`GetSystemInfo`, ...), etc. | read-only live verified; bypasses `ExecuteAsync` (B) |
| `GetSessionsAsync` | raw `/Sessions` via RestClient in `EmbyApiClient` (official snapshot lacks listing) | launcher extension |
| `GetUsersAsync`, `CreateUserAsync`, `DeleteUserAsync`, `SetUserAdministratorAsync`, `SaveUserNameAsync` | `UserServiceApi` (`GetUsersQuery`, `PostUsersNew`, `PostUsersByIdDelete`, `PostUsersByIdPolicy`, `PostUsersById`) | code complete; mutations untested (D.5) |
| `GetLibrariesAsync`, `AddLibraryAsync`, `RemoveLibraryAsync(name, refresh)`, `RefreshLibraryAsync`, `GetLibraryOptionsAsync` | `LibraryStructureServiceApi`, `LibraryServiceApi` | code; mutations untested; `refresh` unused (B) |
| `GetTasksAsync`, `StartTaskAsync`, `StopTaskAsync` | `ScheduledTaskServiceApi` | code; mutations untested |
| `GetLogFilesAsync`, `GetLogLinesAsync` | `SystemServiceApi` | live read-only verified; lines redacted |
| `GetConfigurationAsync`, `SaveServerNameAsync` | `ConfigurationServiceApi` | read live; only server name write |
| `GetLiveTvInfoAsync`, `GetTunerHostsAsync` | `LiveTvServiceApi` | read-only verified |
| `GetSyncJobsAsync` | `SyncServiceApi` | read-only live verified |
| `GetActivityLogAsync` | `ActivityLogServiceApi` | read-only live verified |
| `GetActiveUserAsync`, `GetUserImageUrl`, `GetItemImageUrl` | `UserServiceApi` / URL builders | used by settings/profile |
| `ApiResult<T>`/`ApiResultBase`/`ExecuteAsync` | maps 401/403 to permission errors, logs | some methods bypass; cancellation tokens ignored in places (B) |

Launcher Settings sections map: Dashboard, General, Users, Emby Premiere, Library, Live TV,
Network, Transcoding, Database, Conversions, Scheduled Tasks, Logs (21-section count includes
local/user ones). Placeholder/honest limitations: Premiere status not exposed (D.2); editing
network/transcoding/database blocked by read-only official snapshot (D.3); PremiereStatus
permanent placeholder (B); `LoadConversionsAsync` read-only sync jobs; `RequireUser()` dead (B).

## 3. Gaps and constraints

- **Missing admin surfaces** in launcher vs reference: API Keys, Devices, Plugins, Metadata
  Manager, server release notes, full user editing (library access, policy details), library
  paths editor, Live TV setup, Notifications management, active session control.
- **Official client snapshot limitation:** generated services for network/transcoding/database
  mostly expose read/RestRequest methods; `Progess.md` D.3 says mutation requires upstream API
  support or documented raw endpoints. Do not invent endpoints. Any raw endpoint added must be
  documented and tested.
- **Testing gap:** no automated mutation tests against a disposable server (D.5); must not run
  mutations on the user's real server.
- **Quality issues** listed in `Progess.md` B: inconsistent `ExecuteAsync` usage, ignored
  cancellation, dead code, placeholder Premiere field, unused `refresh` param.

## Implementation Blueprint for Emby External Launcher

- **Keep admin inside Settings → Emby Server Settings**, gated by `Connection.IsAdministrator`;
  non-admins should not see admin actions (or see read-only with clear permission text).
- **Phase 0 refactors in `ServerAdministrationService`:**
  - make every call go through `ExecuteAsync(Func<Task<RestResponse<object>>> call, ...)` (or a
    generic overload) so 401/403 mapping, cancellation checks and redacted logging are uniform;
  - remove dead `RequireUser()` or call it; remove unused `refresh` parameter or implement
    refresh-after-remove;
  - remove `PremiereStatus` field or always populate honest message (no placeholder);
  - pass `CancellationToken` into `ExecuteAsync`/all service calls where the generated method is
    async (generated RestSharp calls don't accept token; wrap with `ct.ThrowIfCancellationRequested`
    before/after and don't block UI).
- **Add tests (stub + disposable server):**
  - stub protocol tests for each mutation path/verb/body shape (URL-encoded form vs JSON per
    generated API);
  - disposable Emby server test script (documented in `Acceptance-Tests.md`) to verify create/
    delete user, rename, admin toggle, add/remove library, start/stop task, save server name,
    and clean up after itself;
  - never run mutations against the user's local server in automated default runs.
- **Optional admin features (only when verified):**
  - **API Keys page:** `SessionsServiceApi` `GetAuthKeys` (inspect model), `PostAuthKeys`,
    `PostAuthKeysByKeyDelete`/`DeleteAuthKeysByKey`; show key names/created info; creating returns
    a key value once — never log it. Test on disposable server.
  - **Devices page:** `DeviceServiceApi` `GetDevices`, `DeleteDevices`, `GetDevicesInfo`.
  - **Release notes / activity log detail:** `GetSystemReleasenotes`.
  - **Users detail:** extend existing create/delete/admin/rename with password reset
    (`PostUsersByIdPassword`) and policy edits only if product requires; verify bodies.
- **Do not** add dead forms for network/transcoding/database edits; keep read-only display with
  a short note ("read-only in the current Emby API client snapshot"). If raw endpoints are later
  verified against a live test server, implement them as documented exceptions.
- **Acceptance:** admin group hidden for non-admin; read-only sections load via live checks;
  mutations pass disposable-server tests; 401/403 messages clear; cancellation works; no secrets
  in logs; all existing test counts remain passing.
