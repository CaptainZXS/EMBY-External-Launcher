# Settings — Advanced (Server Administration, Device, and Plugin/Extension Settings)

This document covers the settings and admin destinations that are not client/user preferences:
Emby Server administration (accessible from the settings drawer for administrators), device
features, mpv/plugin settings, and gated extras. Evidence: `[SRC-WEB]` route table
(`live-evidence/local-emby-web-4.10.3.0/routes.txt`), `navdrawercontent.js`
(`getAdminMenuItems`), `app.js` route objects; `[SRC-API]` generated services; `[SRC-ELEC]`
`plugins/mpvplayer/*`; current launcher `ServerAdministrationService`, `SettingsViewModels.cs`,
`Progess.md` A.10/B/D.

## 1. Server administration routes (hosted web client) — admin only

| Route | Controller | Title / purpose | Endpoint family (C# service) |
| --- | --- | --- | --- |
| `/dashboard`, `/dashboard.html` | `dashboard/dashboard.js` | Dashboard (server info, activity, sessions summary) | `SystemServiceApi` (`GetSystemInfo`), `ActivityLogServiceApi` (`GetSystemActivitylogEntries`) |
| `/dashboard/settings` | `dashboard/settings.js` | General server settings | `ConfigurationServiceApi`, `SystemServiceApi` |
| `/dashboard/releasenotes.html` | `dashboard/releasenotes.js` | `HeaderEmbyServerReleaseNotes` | `GetSystemReleasenotes`/`Versions` |
| `/serveractivity` | `dashboard/serveractivity.js` | Activity log | `ActivityLogServiceApi` |
| `/users`, `/users/user`, `/users/new` | `users/users.js`, `user.js`, `usernew.js` | Users list / edit / create | `UserServiceApi` (`GetUsersQuery`, `PostUsersNew`, `PostUsersById`, `PostUsersByIdDelete`, `PostUsersByIdPolicy`, `PostUsersByIdPassword`, `PostUsersByIdConfiguration`) |
| `/librarysetup` | `librarysetup/librarysetup.js` | Library (virtual folders, paths, scan) | `LibraryStructureServiceApi`, `LibraryServiceApi`, `ItemRefreshServiceApi`, `ConfigurationServiceApi` |
| `/livetvsetup`, `/livetvsetup/guideprovider.html`, `/livetvsetup/livetvtuner.html` | `livetvsetup/*` | Live TV setup (guide providers, tuners) | `LiveTvServiceApi` (very large) |
| `/network` | `network/network.js` | Network settings | `ConfigurationServiceApi` / server config |
| `/transcoding` | `transcoding/transcoding.js` | Transcoding settings | `ConfigurationServiceApi`, `FfmpegOptionsServiceApi`? (`FfmpegOptionsServiceApi.cs` exists), `EncodingInfoServiceApi` |
| `/database` | `server/database/database.js` | Database / metadata cache settings | `ConfigurationServiceApi` / `EnvironmentServiceApi` |
| `/conversions`, `/serverdownloads` | `server/sync/sync.js` | Conversions / Downloads (Sync jobs) | `SyncServiceApi` |
| `/scheduledtasks`, `/scheduledtask` | `scheduledtasks/*` | Scheduled tasks list/detail | `ScheduledTaskServiceApi` |
| `/logs`, `/log`, `/applogs`, `/applog` | `logs/logs.js`, `logs/log.js` | Server logs / client logs | `SystemServiceApi.GetSystemLogsQuery`, `GetSystemLogsByNameLines`; client logs from `appHost` (`appHost.supports("applogger")`) |
| `/devices`, `/devices/device.html`, `/devices/cameraupload.html` | `devices/*` | Devices / camera upload | `DeviceServiceApi` |
| `/plugins`, `/plugins/install` (gated by `serversetup`) | `plugins/*` | Plugin catalog / install | `PackageServiceApi` |
| `/apikeys` | `apikeys/apikeys.js` | API keys list/create/delete | `SessionsServiceApi` (`GetAuthKeys`, `PostAuthKeys`, `PostAuthKeysByKeyDelete`, `DeleteAuthKeysByKey`) |
| `/embypremiere` | `embypremiere/embypremiere.js` | Emby Premiere status/activation | `RegistrationServices` client-side + server (no verified status API in snapshot) |
| `/metadatamanager` | `metadatamanager/metadatamanager.js` | Metadata Manager | `ItemLookupServiceApi`, `LibraryServiceApi`, metadata refresh endpoints |
| `/configurationpage`, plugin routes | plugin-provided | Plugin configuration pages (`getConfigurationPages`) | plugin-specific |
| `/wizard/*` | `wizard/*` | Emby Server first-run setup wizard | server setup only — not a client feature |

Drawer grouping (from `getAdminMenuItems`): Emby Server header → Manage Server, Settings,
Users, Emby Premiere, Library, Live TV, Network, Transcoding, Database, Conversions, Scheduled
Tasks, Logs, plugin pages (`MenuSection:"server"`/`"transcoding"`), Devices → Devices,
Server Downloads, Camera Upload, plugin pages (`"devices"`), Advanced → plugin pages, Plugins,
API Keys, Metadata Manager.

## 2. Device/app/plugin settings in the reference

| Route / key | Owner | Notes |
| --- | --- | --- |
| `/mpvplayer/video.html`, `/mpvplayer/audio.html` | Electron plugin (`libmpv.js` `getRoutes`) | mpv video/audio settings (see `Audio.md`, `General.md` context, `07-Media-Playback-Architecture.md` §3) |
| `/cec/cec.html` | Electron plugin `plugins/cec.js` (`type:"input"`, category `Playback`, title `Cec`, icon `tv`) | HDMI-CEC settings; only field `hdmiPort` stored in `appSettings` key `cec-hdmiport` (`plugins/cec/cec.js`) |
| `/settings/download`, `/settings/cameraupload.html`, notifications etc. | hosted web user/app settings | covered in their own docs or gated features |
| Plugin settings routes (`/configurationpage`) | server plugins via `pluginManager` | rendered by server-provided config pages; not applicable natively |

## 3. Current launcher — server administration baseline (`ServerAdministrationService.cs`, `SettingsViewModel`)

| Launcher capability | Implementation | State per `Progess.md` / source |
| --- | --- | --- |
| Dashboard read | `GetDashboardAsync` → `SystemServiceApi.GetSystemInfo` + counts/activity? | Verified read-only live |
| Users | `GetUsersAsync` (`GetUsersQuery`), `CreateUserAsync` (`PostUsersNew`), `DeleteUserAsync`, `SetUserAdministratorAsync` (`PostUsersByIdPolicy`), `SaveUserNameAsync` (`PostUsersById`) | Code complete; mutations untested |
| Libraries | `GetLibrariesAsync` (`LibraryStructureServiceApi` virtual folders), `AddLibraryAsync`, `RemoveLibraryAsync(name, refresh)`, `RefreshLibraryAsync` (`LibraryServiceApi`), `GetLibraryOptionsAsync` | Code; mutation tests missing; `RemoveLibraryAsync(refresh)` param unused (B) |
| Scheduled tasks | `GetTasksAsync`, `StartTaskAsync`, `StopTaskAsync` (`ScheduledTaskServiceApi`) | Code; mutation tests missing |
| Logs | `GetLogFilesAsync` (`SystemServiceApi` logs query), `GetLogLinesAsync(name)` redacted | Verified read-only |
| Server config | `GetConfigurationAsync` (`ConfigurationServiceApi`), `SaveServerNameAsync` | Reads live; only name write; network/transcoding/database read-only due to snapshot (D.3) |
| Live TV | `GetLiveTvInfoAsync` (`LiveTvServiceApi`), `GetTunerHostsAsync` | Read-only info |
| Sync / conversions | `GetSyncJobsAsync` (`SyncServiceApi`) | Read-only list |
| Activity log | `GetActivityLogAsync` (`ActivityLogServiceApi`) | Read-only |
| Active user | `GetActiveUserAsync` (`UserServiceApi`), `GetUserImageUrl` | Used by profile section |
| Emby Premiere | `PremiereStatus` placeholder / honest "not exposed" message | Blocked by API (D.2) |
| API keys, devices, plugins, metadata manager, wizard | Not implemented | Future / deferred |

Known code-quality notes from `Progess.md` B/D: `ExecuteAsync` not used by `GetDashboardAsync`;
cancellation tokens ignored in several calls; `RequireUser()` dead code; `RemoveLibraryAsync(refresh)`
unused; permission errors (401/403) mapped to messages; no mutation tests.

## 4. Gated/hosted extras seen (documented, not implemented in launcher)

- **Downloads / Sync** (`/settings/download`, `/serverdownloads`, `/conversions`): requires
  `apphost.supports("sync")`; sync jobs endpoints in `SyncServiceApi`; not planned currently
  (`Planned Implementation.md` §14 lists offline mode as future).
- **Camera upload** (`/settings/cameraupload.html`, `/devices/cameraupload.html`): client
  device feature; not planned.
- **Plugins** (`/plugins`, `/plugins/install`): server plugin catalog/install; deferred.
- **API keys** (`/apikeys`): generated `SessionsServiceApi` auth-key methods exist; could be
  added as an admin page with mutation tests; currently not in launcher.
- **Metadata Manager** (`/metadatamanager`): large admin surface; deferred.
- **Live TV setup/guide/tuners** and full Live TV guide: see `../Live-TV/README.md`; deferred.
- **Server setup wizard** (`/wizard/*`): belongs to a server installation, not the client.

## Implementation Blueprint for Emby External Launcher

- **Keep server administration in the settings center's "Emby Server Settings" group**, gated
  by `Connection.IsAdministrator` (currently may show all and surface 403; decide and test).
- **Phase 0/8 cleanups in `ServerAdministrationService`:** route `GetDashboardAsync` through
  `ExecuteAsync`; pass `CancellationToken` where generated APIs accept it (REST calls themselves
  are not cancelable via generated sync signatures; cancel at the task boundary); remove dead
  `RequireUser()` and unused `refresh` parameter (or implement refresh-after-remove);
  keep 401/403 mapping.
- **Add mutation tests** on a disposable Emby server for: create/delete user, toggle admin,
  rename user, add/remove library, start/stop scheduled task, save server name. Until a
  disposable server is available, use the local labeled protocol stub for request-shape tests
  and do not run mutations against the user's real server.
- **Optional additions (only with verified generated APIs/tests):** API keys page (list/create/
  delete using `SessionsServiceApi`), Devices page (list/delete using `DeviceServiceApi`),
  Plugin catalog read (using `PackageServiceApi`), Live TV info expansion
  (`GetLiveTvInfoAsync`, tuner hosts already), Metadata Manager read-only browse (optional).
- **Do not** show dead controls for network/transcoding/database editing; keep the honest
  read-only notice from `Progess.md` D.3, or add only fields whose write APIs exist in the
  snapshot.
- **Emby Premiere:** keep the explicit "not exposed / not assumed" message; never fake status.
- **Local app/device settings** from mpv/CEC/Electron are out of scope; no equivalent native
  settings unless a launcher feature needs them (e.g., don't add speaker layout).
- **Acceptance tests:** non-admin users don't see/can't invoke admin mutations (403 handled);
  each admin section loads with live read-only checks; mutations verified on disposable server;
  cancellation of section load on navigation doesn't crash; no secrets in logs.
