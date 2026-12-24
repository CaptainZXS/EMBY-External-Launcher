# Storage Manager & Library Refresh — Implementation Notes

## Scope

Settings → **Storage** is a dedicated desktop settings page backed entirely by the
authenticated Emby server. It displays indexed media sizes by library, folder and
individual file; supports stacking filters, sorting and multi-selection; executes
real server-side deletions; and monitors real Emby library scan progress.

## Emby API endpoints used

All requests go through the official vendored `Emby.ApiClient` (`EmbyApiClient`
plus generated `*ServiceApi` methods); no endpoint paths are invented.

| Operation | HTTP / official client method | Permission |
|---|---|---|
| Libraries visible to the user | `GET Users/{userId}/Views` (`UserViewsServiceApi.GetUsersByUseridViews`) | Authenticated user |
| Library physical roots (optional) | `GET Library/VirtualFolders` (`LibraryStructureServiceApi.GetLibraryVirtualfoldersQuery`) | Administrator; falls back to common item path prefix |
| Paged indexed media items | `GET Users/{userId}/Items?ParentId=…&Recursive=true&IncludeItemTypes=…&Fields=Path,MediaSources,Size,RunTimeTicks,MediaStreams,Width,Height,Container,ProductionYear,SeriesName,IndexNumber,ParentIndexNumber,DateCreated&StartIndex=…&Limit=…` (`ItemsServiceApi.GetUsersByUseridItems` via `EmbyApiClient.GetItemsAsync`) | Authenticated user |
| Deletion preview (paths Emby associates with the item) | `GET Items/{id}/DeleteInfo` (`LibraryServiceApi.GetItemsByIdDeleteinfo`) | Authenticated user / content deletion permission |
| Media deletion | `DELETE Items/{id}` (`LibraryServiceApi.DeleteItemsById`) | `UserPolicy.EnableContentDeletion` (server enforced; admin normally has it) |
| Library refresh request | `POST Library/Refresh` (`LibraryServiceApi.PostLibraryRefresh`) | Administrator |
| Scan task discovery / progress | `GET ScheduledTasks`, `GET ScheduledTasks/{id}` (`ScheduledTaskServiceApi`) | Administrator |
| Ensure scan task started if server queued it | `POST ScheduledTasks/Running/{id}` (`ScheduledTaskServiceApi`) | Administrator |
| Server-side scan cancellation | `DELETE ScheduledTasks/Running/{id}` (`ScheduledTaskServiceApi`) | Administrator |

### Deletion semantics and physical disk

Emby documents `DELETE Items/{id}` as “Deletes an item from the library and file
system”. The client fetches `GET Items/{id}/DeleteInfo` before confirmation to
show the server-reported paths, sends real Emby item IDs, and only reports an
item as accepted after a 2xx response. Whether the physical file is removed
depends on the Emby server's `EnableContentDeletion` policy, library
configuration, filesystem permissions and whether the path is accessible to the
server process. The desktop client never claims a physical file was deleted from
disk; it reports the server's response and reloads the indexed catalog.

Bulk deletion is issued as one real request per selected Emby item ID so partial
successes and failures are exact; failed selections remain selected for review.

### Library refresh progress

`POST Library/Refresh` triggers Emby's “Scan Media Library” scheduled task
(`Key = RefreshLibrary`). The refresh coordinator identifies the task, refuses
to post a duplicate while it is already running, polls real
`CurrentProgressPercentage` and `State`, and treats the server's
`LastExecutionResult.Status` (`Completed`, `Failed`, `Cancelled`, `Aborted`) as
the authoritative completion signal. Only after the server reports completion
does the client invalidate its derived cache, reload storage totals, item counts
and file information, and refresh the Home/Libraries/Settings sections.

Emby's scheduled task API exposes progress percentage but **not** processed
item counts. The UI states this explicitly and shows before/after indexed file
counts and total indexed size instead of inventing a processed count.

## Indexed size vs. physical disk usage

- File size comes from `BaseItemDto.Size` or, when absent, the largest reported
  `MediaSources[].Size`. Items with no server-reported size show `—` and are
  counted separately as “without reported size”.
- Folder sizes are computed by summing real indexed child item sizes, grouped
  by the directory component of `BaseItemDto.Path` relative to the library's
  configured locations (or a derived common path prefix for non-administrators).
- These totals are **indexed media metadata only**. They exclude unindexed
  files, subtitles/artwork/metadata caches, database storage and free disk
  space; the Emby API does not expose server disk capacity. The UI displays
  this distinction on the Storage page.

## Clean architecture

| Layer | Files | Responsibility |
|---|---|---|
| Core models | `src/EmbyLauncher.Core/Models/StorageModels.cs` | Snapshot/tree/filter models, resolution classification, formatting, pure tree builder, filter and sort engine |
| Core services | `src/EmbyLauncher.Core/Services/StorageManagementService.cs` | Paged Emby enumeration, DeleteInfo, deletion, permission evaluation |
| Core services | `src/EmbyLauncher.Core/Services/LibraryRefreshService.cs` | Real library refresh request, task progress monitor, cancellation |
| Core services | `src/EmbyLauncher.Core/Services/StorageCacheStore.cs` | Account/server-scoped derived snapshot cache (atomic writes) |
| Settings | `src/EmbyLauncher.Core/Models/Settings.cs`, `SettingsManager.cs` | Account-scoped `UserPreferenceScope.Storage` (filters, sorting, expansion); introduced in schema v3 and still present in schema v4 (which adds `LibraryBrowsingPreferences`) |
| Application | `src/EmbyLauncher.App/ViewModels/StorageSettingsViewModel.cs` | Tree flattening, filters, sorting, multi-selection, confirmation, refresh/deletion workflow, offline/cache state |
| UI | `src/EmbyLauncher.App/Views/StorageSettingsView.xaml(.cs)` | Compact AMOLED/Emby-green content-first page with virtualized expandable tree |
| Settings wiring | `SettingsViewModels.cs`, `SettingsView.xaml`, `AppViewModels.cs` | Storage section, embedded page, functional Refresh Library button with progress |
| Demo server (DEV_BUILD) | `DemoCatalog.cs`, `DemoEmbyServer.cs` | Deterministic demo sizes/paths/resolutions, DeleteInfo, delete, scan task simulation |

## Caching, offline and account isolation

- Derived snapshots are written under `<data>\cache\metadata\storage\` keyed by
  the `serverId|userId` preference scope. A cached snapshot is only loaded
  when its embedded scope, server and user match the active connection.
- On entering Storage, cached data is shown immediately with a clear “Cached”
  indicator while live data loads; if loading fails or the connection is
  offline, the banner states that the data is **not current**.
- Successful deletion or library refresh invalidates the cache and reloads from
  Emby. Account/server switches clear selection, tree state and stale snapshot.
- Filters, custom ranges, sorting and expanded folders are persisted per
  Emby user/server in `settings.json` (schema v3) and restored after restart.

## Verification

Automated tests in `tests/EmbyLauncher.Tests/StorageFeatureTests.cs` use:
1. Pure unit checks for classification, aggregation, filters and sorting.
2. A loopback `StorageProtocolStub` exercising the **real** `EmbyApiClient`,
   `StorageManagementService`, `LibraryRefreshService` and
   `StorageSettingsViewModel`, including authentication, pagination, cache
   isolation, partial-delete failures, 403 permissions, progress completion,
   failure and cancellation, confirmation, and restart persistence.
3. The in-process `DemoEmbyServer` (development simulation only) for
   end-to-end demo data, delete and scan checks.
4. Optional read-only live verification via `EMBY_TEST_STORAGE_LIVE=1` using
   the saved profile; destructive deletion and refresh are never automated
   against the user's live server.

Live server deletion/refresh and manual UI interaction are not claimed as
verified by this document; see `Development Timeline.md` for the exact test
results of the current build.
