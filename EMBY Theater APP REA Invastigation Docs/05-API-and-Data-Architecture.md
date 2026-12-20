# 05 — API and Data Architecture

Evidence: `[SRC-WEB]` = fetched Emby web client modules; `[SRC-API]` = official
`Emby.ApiClients` C# snapshot; `[SRC-WIN]`/`[SRC-ELEC]` as tagged.

## 1. Who talks to Emby Server?

| Layer | Speaks to Emby Server? | Evidence |
| --- | --- | --- |
| WinForms host (`Emby.Theater`) | **No** Emby API calls at all. It only downloads application updates from GitHub / package endpoints and checks its own files. | `[SRC-WIN]` grep of source; `ApplicationHost.cs`, `InstallationManager.cs` |
| Electron shell (`main.js`) | **No** Emby API calls. Its HTTP/XHR-like bridges are local custom protocols. | `[SRC-ELEC]` grep (`emby.media` only in `getAppBaseUrl` and apphost device icon URL) |
| Hosted web frontend (Layer C) | **Yes** — all server communication (REST + WebSocket) is here. | `modules/emby-apiclient/*` `[SRC-WEB]` |
| Current Emby External Launcher | **Yes**, through `ConnectionManager` + `EmbyApiClient` (+ `WebSocketManager`, `ServerAdministrationService`) | `src/EmbyLauncher.Core/Services/` |

The runtime Electron `main.js` also exposes an `appStartInfo.paths` map whose modules are
provided by the web app/page (or expected as AMD modules); the actual implementation of
`modules/emby-apiclient/*` comes from the **hosted web app**, not from the Electron repo.

## 2. Web frontend API client (`modules/emby-apiclient/apiclient.js`, 118,196 bytes minified)

`[SRC-WEB]` (local server 4.10.3.0 copy; tv.emby.media 26.0.58 routes match)

### 2.1 Request plumbing

- `define(["exports", "./events.js", "../common/servicelocator.js", "../common/querystring.js",
  "../common/qualitydetection.js", "./fetchhelper.js"], ...)`.
- JSON requests with `contentType === "application/json"` are converted to
  `contentType = "text/plain"` and the URL gains `?reqformat=json` (or `&reqformat=json`) —
  seen at the top of `apiclient.js` (`getFetchPromise`).
- `getUrl(relative, options)` prefixes the server base address; the API supports legacy server
  prefixes `/emby` and `/mediabrowser` as well as root. The URL contains a query string built
  from `options`; `api_key` is added when using token auth (this is how image/stream URLs work).
- `onNetworkChanged` and `getAddresses(serverInfo)` choose a server address from
  `ManualAddress`, `LocalAddress`, remote/custom addresses; `setServerAddress` triggers
  `serveraddresschanged`.
- Methods return Promises. `apiClient.ajax({url, type, data, contentType, dataType, signal})` is
  the low-level request; `getJSON` is the common wrapper. `AbortSignal` is supported.
- `getCurrentUserId()`, `getCurrentUser()`, `getUser(id, enableCache)`, `serverId()`,
  `serverName()`, `serverVersion()`, `isMinServerVersion(version)` gate newer endpoint shapes by
  server version. `isLoggedIn()` checks `_userAuthInfo.UserId && _userAuthInfo.AccessToken`.

### 2.2 Endpoint shape groups (verified from `apiclient.js`)

| Group | Verified JS method → endpoint construction |
| --- | --- |
| Public info | `getPublicSystemInfo()` → `GET System/Info/Public`; `getPublicUsers()` → `GET users/public`; `serverId()` caches from public info |
| Password login | `authenticateUserByName(name, pw)` → `POST Users/authenticatebyname` with body `{Username, Pw}`; caches user and calls `onAuthenticated` hooks |
| Logout | `logout()` → `POST Sessions/Logout`, clears auth info, closes WebSocket |
| Users | `getUser(id)` → `Users/{id}`; `getUsers` → `Users/Query` (C#: `GetUsersQuery`); `getCurrentUser()` → `Users/{userId}`; `getPublicUsersQueryResult` → `users/public` (client-side paging) |
| User views | `getUserViews(options)` → `Users/{userId}/Views` (cached in `_userViewsPromise` when current user & default options) |
| Items | `getItems(userId, options)` → `Users/{userId}/Items` (or `Items` without user); `normalizeFields(options)` |
| Item | `getItem(userId, itemId, options)` → `Users/{userId}/Items/{itemId}` or `Items/{itemId}` |
| Resume | `getResumableItems(userId, options)` → `Users/{userId}/Items/Resume` |
| Latest | `getLatestItems(options)` → `Users/{userId}/Items/Latest` |
| Recommendations | `getMovieRecommendations(options)` → `Movies/Recommendations` |
| Next up / upcoming | `getNextUpEpisodes(options)` → `Shows/NextUp`; `getUpcomingEpisodes` → `Shows/Upcoming`; `getMissingEpisodes` → `Shows/Missing` (server ≥ 4.8.0.59) |
| Seasons / episodes | `getSeasons(itemId, options)` → `Shows/{itemId}/Seasons`; `getEpisodes(itemId, options)` → `Shows/{itemId}/Episodes` (with optional `SeasonId`, `StartItemId` compatibility logic) |
| Search | `getSearchResults(query)` → `getItems(userId, query)` (with `SearchTerm`) + `getItemTypes` for `IncludeSearchTypes` |
| Similar / intros / theme / specials | `getSimilarItems(itemId)` → `Items/{itemId}/Similar` (+ `/Similar` alias endpoints in C#); `getIntros` → `Users/{userId}/Items/{itemId}/Intros`; `getThemeMedia` → `Items/{itemId}/ThemeMedia`; `getSpecialFeatures`; `getAdditionalParts`; `getLocalTrailers`; `getCriticReviews` → `Items/{id}/CriticReviews` |
| Playback info | `getPlaybackInfoInternal(itemId, options, deviceProfile)` → `POST Items/{itemId}/PlaybackInfo` body `{DeviceProfile: ...}` (JSON stringified); `getPlaybackInfo` normalizes returned `MediaSources` |
| Playback state | `reportPlaybackStart` → `POST Sessions/Playing`; `reportPlaybackProgress` → `POST Sessions/Playing/Progress`; `reportPlaybackStopped` → `POST Sessions/Playing/Stopped`; `sendPlayCommand(sessionId, options)` → `POST Sessions/{sessionId}/Playing`; `sendPlaystateCommand` → `POST Sessions/{sessionId}/Playing/{command}`; `ensureWebSocket()` |
| Favorites | `updateFavoriteStatus(userId, itemIds, isFavorite)` → `POST Users/{userId}/FavoriteItems/{itemId}` (add) or `POST Users/{userId}/FavoriteItems/{itemId}/Delete` (remove) |
| Played state | `markPlayed(userId, itemIds, date)` → `POST Users/{userId}/PlayedItems/{itemId}` (`DatePlayed` param); `markUnplayed` → `.../PlayedItems/{id}/Delete` |
| Rating | `updateUserItemRating(userId, itemId, likes)` → `POST Users/{userId}/Items/{itemId}/Rating` (`likes`) / Delete |
| User data | `getUserItemData` etc. use `/Users/{userId}/Items/{itemId}/UserData` shapes (C# `UserLibraryServiceApi`) |
| Display/user settings | `getDisplayPreferences(userId)`: server ≥ 4.9.0.23 → `GET usersettings/{userId}`; else `GET DisplayPreferences/usersettings?userId=..&client=emby`. `updateDisplayPreferences(obj,userId)`: `POST usersettings/{userId}` (≥ 4.9.0.23) or `POST DisplayPreferences/usersettings?userId=..&client=emby`. `updatePartialDisplayPreferences` → `POST usersettings/{userId}/Partial` |
| Home screen | `getHomeScreenSections(options)` → server-home-sections capable servers: `GET Users/{userId}/HomeSections` with `displayMode`, optional `isEditMode`; fallback computes sections from user settings. `getHomeScreenSectionItems({query, section})` → `GET Users/{userId}/Sections/{section.Id}/Items` with `RandomSeed`, `Fields`, `ImageTypeLimit`, `EnableImageTypes`, `Limit`, etc.; fallback switch across `playlists`, `collections`, etc. |
| Sessions / devices | `getSessions(options)` → `GET Sessions`; `getDevices(query)` → `GET Devices`; `getDevicesOptions` → `GET System/Configuration/devices` |
| Server admin | `getActivityLog(options)` → `GET System/ActivityLog/Entries`; `getScheduledTasks()` → `GET ScheduledTasks`; `startScheduledTask(id)` → `POST ScheduledTasks/Running/{id}`; `getVirtualFolders(query)` → `POST?`/`GET Library/VirtualFolders/Query` (uses `getJSON(this.getUrl("Library/VirtualFolders/Query", query))`); `getPhysicalPaths()` → `Library/PhysicalPaths`; `getServerConfiguration()` → `System/Configuration`; `getLogs()` → `System/Logs/Query`; `getLogLines({name})` → `GET System/Logs/{name}/Lines` |
| Library refresh | `refreshItems` → endpoint using `/Items/{id}/Refresh`, `/Library/Refresh` (C# `ItemRefreshServiceApi`, `LibraryServiceApi`) |
| Sync / packages | `getPackages`, `getAvailablePackages`, `installPackage`, `getSyncJobs`, etc. map to `Packages/*`, `Sync/*` |
| Instant mix | `getInstantMixFromItem(itemId, options)` → `Items/{itemId}/InstantMix` |
| Local trailers / additional parts | `Users/{userId}/Items/{itemId}/LocalTrailers`, `/AdditionalParts` |
| Image URLs | `getImageUrls(itemId, imageOptions, sourceOptions)` builds local URLs for standard widths (array `StandardWidths`); `getImageUrl` variants; `getUserImageUrl(userId, opts)`; image fetch uses `Images/{type}/{index}` / `Items/{id}/Images/{type}` shapes; item image deletion → `DELETE Items/{id}/Images/{type}` |
| Subtitle URLs | `getSubtitleUrl(stream, serverId)` delegates to playback manager; subtitle stream URLs follow `Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/Stream.{format}` (C# `SubtitleServiceApi` and `GetSubtitleUrl` in launcher) |
| Audio universal stream | `getAudioStreamUrl(...)` → `Audio/{itemId}/universal` with `UserId`, `DeviceId`, `MaxStreamingBitrate`, `Container`, `AudioCodec`, ... |
| Directory browser | `getDirectoryContents(path, options)` → `Environment/DirectoryContents` (POST JSON) |

Note: this is an extraction by method-name search; some minor endpoint literals may be assembled
from adjacent strings. The complete raw lists are in `Backend/API-Endpoint-Inventory.md`, with
the exact JS method names to verify at the source.

### 2.3 Data shapes (`BaseItemDto`-like JSON)

The JS client consumes plain JSON from Emby Server; the C# client consumes the same shapes as
`Emby.ApiClient.Model.*` DTOs. Key properties used by pages (verified in JS + C# models):

- Item identity: `Id`, `ServerId`, `Name`, `Type` (`Movie`, `Series`, `Season`, `Episode`,
  `MusicAlbum`, `MusicArtist`, `Audio`, `Playlist`, `Folder`, `CollectionFolder`, `TvChannel`,
  `Recording`, ...), `MediaType` (`Video`, `Audio`, ...), `CollectionType` (on views),
  `ParentId`, `SeriesId`, `SeasonId`, `IndexNumber`, `ParentIndexNumber`, `ProductionYear`,
  `PremiereDate`, `RunTimeTicks`, `OfficialRating`, `CommunityRating`, `CriticRating`,
  `Genres`, `Studios`, `Taglines`, `Overview`, `ProviderIds`, `Path`.
- Images: `ImageTags` (per type), `BackdropImageTags`, `ParentBackdropImageTags`,
  `ParentBackdropItemId`, `PrimaryImageAspectRatio`, `SeriesPrimaryImageTag`.
- User data: `UserData` (`Played`, `PlayedPercentage`, `PlayCount`, `IsFavorite`,
  `UnplayedItemCount`, `PlaybackPositionTicks`, `LastPlayedDate`, `Key`, `ItemId`).
- Playback: `MediaSources[]` (`Id`, `Path`, `Protocol`, `Container`, `Size`, `Bitrate`,
  `SupportsDirectPlay`, `SupportsDirectStream`, `SupportsTranscoding`, `DirectStreamUrl`,
  `TranscodingUrl`, `TranscodingSubProtocol`, `TranscodingContainer`, `RunTimeTicks`, `Name`,
  `IsRemote`, `RequiredHttpHeaders`, `DefaultAudioStreamIndex`, `DefaultSubtitleStreamIndex`,
  `MediaStreams[]`), `MediaStreams[]` (`Index`, `Type` Audio/Video/Subtitle/EmbeddedImage,
  `Codec`, `Language`, `DisplayTitle`, `IsDefault`, `IsForced`, `IsExternal`, `DeliveryMethod`,
  `DeliveryUrl`, `IsExternalUrl`, `Width`, `Height`, `AverageFrameRate`, `BitRate`, `Channels`,
  `ChannelLayout`, `Title`, `Path`).
- Playback state reports: `PlaybackStartInfo`, `PlaybackProgressInfo`, `PlaybackStopInfo` with
  `ItemId`, `MediaSourceId`, `PlaySessionId`, `PositionTicks`, `IsPaused`, `IsMuted`,
  `VolumeLevel`, `PlayMethod` (`DirectPlay`/`DirectStream`/`Transcode`), `CanSeek`,
  `AudioStreamIndex`, `SubtitleStreamIndex`, `RepeatMode`, `PlaybackRate`, etc.

DTO reference: `src/Emby.ApiClient/Model/BaseItemDto.cs` (103 KB), `MediaSourceInfo.cs` (33 KB),
`MediaStream.cs` (42 KB), `PlaybackStartInfo.cs` (21 KB), `PlaybackProgressInfo.cs` (21 KB),
`PlaybackStopInfo.cs` (10.9 KB), `UserItemDataDto.cs` (9 KB), `QueryResultBaseItemDto.cs`.

## 3. Official C# client (same protocol, different generation)

`[SRC-API]` The vendored `src/Emby.ApiClient` (v4.10.2.0) exposes generated `*ServiceApi`
classes with typed DTOs and authenticators. It is already the launcher's transport layer; see
`Backend/API-Endpoint-Inventory.md` for the endpoint/resource mapping from method names and
sample resource literals. Key services relevant to migration:

| Service class | Representative methods (prefix = resource derived from name, verified in `Api/*.cs`) |
| --- | --- |
| `UserServiceApi` | `GetUsersPublic`, `GetUsersQuery`, `GetUsersById`, `PostUsersAuthenticatebyname`, `PostUsersNew`, `PostUsersByIdDelete`, `PostUsersByIdPassword`, `PostUsersByIdPolicy`, `PostUsersByIdConfiguration(Partial)` |
| `UserViewsServiceApi` | `GetUsersByUseridViews` |
| `ItemsServiceApi` | `GetItems`, `GetUsersByUseridItems`, `GetUsersByUseridItemsResume` (large generated parameter surface: `ParentId`, `Recursive`, `IncludeItemTypes`, `SearchTerm`, `SortBy`, `SortOrder`, `Filters`, `IsPlayed`, `IsFavorite`, `Genres`, `Years`, `Studios`, `StartIndex`, `Limit`, `Fields`, `EnableUserData`, `EnableImageTypes`, ...) |
| `UserLibraryServiceApi` | `GetUsersByUseridItemsById`, `GetUsersByUseridItemsLatest`, `GetUsersByUseridItemsByIdIntros`, `GetUsersByUseridItemsByIdLocaltrailers`, `GetUsersByUseridItemsByIdSpecialfeatures`, `PostUsersByUseridFavoriteitemsById(Delete)`, `PostUsersByUseridPlayeditemsById(Delete)`, `PostUsersByUseridItemsByIdRating(Delete)`, `PostUsersByUseridItemsByIdHidefromresume`, `GetVideosByIdAdditionalparts` |
| `PlaystateServiceApi` | `PostSessionsPlaying` (start), `PostSessionsPlayingProgress`, `PostSessionsPlayingStopped`, `PostSessionsPlayingPing`, `PostUsersByUseridPlayingitemsById(Progress)`, `DeleteUsersByUseridPlayingitemsById`, `PostUsersByUseridPlayeditemsById(Delete)` |
| `SessionsServiceApi` | `GetSessions`, `GetSessionsPlayqueue`, `PostSessionsByIdPlaying`, `PostSessionsByIdPlayingByCommand`, `PostSessionsByIdCommand`, `PostSessionsByIdMessage`, `PostSessionsCapabilities(Full)`, `PostSessionsLogout`, `PostAuthKeys`, `GetAuthKeys`, `PostAuthKeysByKeyDelete` |
| `DisplayPreferencesServiceApi` | `GetDisplaypreferencesById`, `GetUsersettingsByUserid`, `PostUsersettingsByUserid`, `PostUsersettingsByUseridPartial` |
| `SystemServiceApi` | `GetSystemInfo`, `GetSystemInfoPublic`, `GetSystemLogsQuery`, `GetSystemLogsByNameLines`, `GetSystemReleasenotes`, `GetSystemWakeonlaninfo`, `PostSystemRestart`, `PostSystemShutdown` |
| `ActivityLogServiceApi` | `GetSystemActivitylogEntries` |
| `ScheduledTaskServiceApi` | `GetScheduledtasks`, `GetScheduledtasksById`, `PostScheduledtasksRunningById`, `DeleteScheduledtasksRunningById`, `PostScheduledtasksByIdTriggers` |
| `LibraryServiceApi`, `LibraryStructureServiceApi`, `ItemRefreshServiceApi` | library items/refresh/virtual folders (used by launcher's `ServerAdministrationService`: `LibraryStructureServiceApi` for virtual folders, `LibraryServiceApi` for refresh/scan, `ItemRefreshServiceApi` for item refresh) |
| `ImageServiceApi` | user/item image operations; launcher instead builds image URLs and fetches bytes (`GetImageBytesAsync`) |
| `SubtitleServiceApi` | subtitle stream fetch/remote search/download (launcher composes external subtitle URLs directly) |
| `LiveTvServiceApi`, `TvShowsServiceApi`, `AudioServiceApi`, `ArtistsServiceApi`, `MoviesServiceApi`, `GenresServiceApi`, `PersonsServiceApi`, `PlaylistServiceApi`, `DeviceServiceApi`, `PackageServiceApi`, `SyncServiceApi`, `ConnectServiceApi`, `ConfigurationServiceApi` | remaining generated product surface; not all used by launcher |

**Client differences observed:**
- User settings: newer web client prefers `usersettings/{userId}` / `Partial` on server ≥ 4.9.0.23;
  official C# snapshot names them `GetUsersettingsByUserid`, `PostUsersettingsByUserid(Partial)`.
- Home screen sections: web client calls `Users/{userId}/HomeSections` and
  `Users/{userId}/Sections/{sectionId}/Items` when the server supports server home sections;
  the official C# 4.10.2 snapshot has no generated methods for these paths (the launcher currently
  builds the dashboard sections from `GetUserViewsAsync`, `GetResumeItemsAsync`,
  `GetLatestItemsAsync`, `GetFavoritesAsync`, `GetItemsAsync`). This is a migration opportunity:
  call the new endpoints via a documented raw request or extend the adapter.
- Playback reporting: web client uses `Sessions/Playing`, `Sessions/Playing/Progress`,
  `Sessions/Playing/Stopped` (matches C# `PostSessionsPlaying*`).
- Web client adds `reqformat=json` for JSON bodies; C# RestSharp client sends JSON bodies normally.

## 4. API data flow in the current launcher (audit baseline)

1. **Views/ViewModels** (e.g. `DashboardViewModel.LoadCoreAsync`, `LibraryViewModel.LoadItemsCoreAsync`,
   `DetailsViewModel.LoadDetailsAsync`, `SearchViewModel.SearchAsync`) call `MainViewModel`/services.
2. `MainViewModel` holds `SettingsManager.Current` profile + `ConnectionManager`; `ConnectionManager`
   creates one `EmbyApiClient` per connected profile using official authenticators.
3. `EmbyApiClient` calls generated service APIs (`UserViewsServiceApi`, `ItemsServiceApi`,
   `UserLibraryServiceApi`, `PlaystateServiceApi`, ...), plus a small number of documented hand-built
   URLs: `GET /Sessions` (official snapshot lacks session listing per comment in
   `EmbyApiClient.cs:563-568`), `GET /Items/{id}/Images/{type}` (binary artwork,
   `EmbyApiClient.cs:786`), image URL builder (`Items/{id}/Images/{imageType}?width=..&tag=..`),
   `GET Videos/{itemId}/{mediaSourceId}/Subtitles/{streamIndex}/Stream.{ext}...`,
   direct-stream `Items/{id}/file?...`, transcode `Items/{id}/Stream.mkv?VideoCodec=..`,
   and `WebSocketManager` `/embywebsocket?api_key=...`.
4. `ImageCache` downloads images through `EmbyApiClient.GetImageBytesAsync` and caches by
   item/type/tag/width on disk (`%LOCALAPPDATA%\Emby External Launcher\ImageCache`).
5. `PlaybackManager`/`PlaybackSessionManager` report playback via `PlaystateServiceApi`
   and receive remote commands through `WebSocketManager`.

No source code was changed during research; this is the baseline to preserve.

## 5. Data flow diagram (`[SRC-WEB]`)

```
[User interaction]
   └─ page controller (e.g. home/hometab.js, item/item.js, list/list.js)
        ├─ connectionManager.getApiClient(serverId) → apiClient (modules/emby-apiclient)
        ├─ apiClient.getX(...) ──fetch──▶ Emby Server REST endpoint
        │       └─ JSON DTOs ─▶ page models ─▶ cardbuilder/emby-itemscontainer/DOM
        ├─ imageUrl = apiClient.getImageUrl(itemId, {type, tag, maxWidth})
        │       └─ <img src> ──GET /Items/{id}/Images/...──▶ server returns image bytes
        └─ playbackManager.play({items, startPositionTicks, mediaSourceId, audioStreamIndex, subtitleStreamIndex})
                ├─ POST Items/{id}/PlaybackInfo (device profile) → MediaSources
                ├─ select source / build stream URL → active player (libmpv plugin or HTML5 video/audio)
                └─ POST Sessions/Playing → progress timer POST Sessions/Playing/Progress → .../Stopped
```

## 6. Implementation Blueprint for Emby External Launcher

- **Keep `EmbyApiClient` as the only REST boundary.** Views and view models must never build
  URLs or call `RestClient`; add methods to `EmbyApiClient` (using generated `*ServiceApi`
  where possible) for each new operation needed by the Home/Settings migration.
- **New endpoints to add to `EmbyApiClient`** (optional, evidence-backed): `GetHomeSectionsAsync`
  (`GET Users/{userId}/HomeSections?displayMode=...`), `GetHomeSectionItemsAsync`
  (`GET Users/{userId}/Sections/{sectionId}/Items?...&RandomSeed=...`),
  `GetUserSettingsAsync` (`GET usersettings/{userId}`) / `SaveUserSettingsPartialAsync`
  (`POST usersettings/{userId}/Partial`), `GetMovieRecommendationsAsync`
  (`GET Movies/Recommendations?userId=...`), `GetIntrosAsync`, `GetThemeMediaAsync`,
  `GetSimilarAsync`, `GetSpecialsAsync`. Each must be covered by a protocol/stub test and, when
  possible, a live read-only check.
- **Keep WebSocket behavior** (`WebSocketManager`: `/embywebsocket`, redaction, reconnect,
  401 handling) and the per-profile client isolation rule from `Planned Features/Instruction.md`.
- **Data models:** reuse `BaseItemDto`/`QueryResultBaseItemDto`/`MediaSourceInfo`/`MediaStream`
  from the vendored client; avoid duplicating DTO classes. For Home sections define a small local
  `HomeSection` model mapped from server JSON (unknown fields preserved or ignored safely).
- **Caching:** respect `HomeCacheSeconds`, in-flight dedupe and per-user/per-server cache
  invalidation already in `DashboardViewModel`/`LibraryViewModel` (see `Progess.md` G.4).
- **Acceptance:** endpoint calls match the table in `Backend/API-Endpoint-Inventory.md`;
  no invented endpoints; errors map to `AuthIssue`/`ConnectionStatus`; tokens never logged;
  live read-only test pass for every added query.
