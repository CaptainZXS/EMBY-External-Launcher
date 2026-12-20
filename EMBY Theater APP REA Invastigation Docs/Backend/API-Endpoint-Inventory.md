# Backend — API Endpoint Inventory

Evidence classification legend:
- **JS** = literal/method verified in `live-evidence/local-emby-web-4.10.3.0/modules/modules/emby-apiclient/apiclient.js` (web client, 4.10.3.0; tv.emby.media 26.0.58 same route/API family)
- **C#** = generated `*ServiceApi` method signature verified in `src/Emby.ApiClient/Api/*.cs` (v4.10.2.0). Endpoint paths for C# are derived from the generated operation name by RestSharp conventions in those files (e.g., `GetUsersPublic` → `GET Users/Public`); verify exact literal in the `.cs` file before changing code. Where a literal was not inspected, the "Path" column shows the conventional derivation with `†`.
- **Launcher raw** = hand-built `RestRequest`/URL in `src/EmbyLauncher.Core/Services/*` (explicit, documented extensions)
- **Live observed** = unauthenticated endpoint verified during this research; no authenticated endpoints were called.

No endpoint in this table was invented. Where a path or parameter was not directly verified, it is
marked with `†` / `[UNVERIFIED]` and must be confirmed against the generated file or a live server
before implementation.

## 1. Discovery, auth, users

| Feature | HTTP path | Method / parameters (verified names) | Response | Consumer | Evidence |
| --- | --- | --- | --- | --- | --- |
| Public server info | `GET System/Info/Public` | none | `PublicSystemInfo` (`Id`, `ServerName`, `Version`, `LocalAddress`, ...) | Startup server probe; launcher `GetSystemInfoAsync`? (official `SystemServiceApi.GetSystemInfoPublic`) | JS `getPublicSystemInfo`; C# `SystemServiceApi.GetSystemInfoPublic`; Live observed HTTP 200 |
| Server info (auth) | `GET System/Info` | — | `SystemInfo` | server admin/dashboard, version checks | C# `SystemServiceApi.GetSystemInfo`; JS `getSystemInfo` (called after login) |
| Server ping | `GET/POST/HEAD System/Ping` | — | empty/OK | connectivity | C# `SystemServiceApi.GetSystemPing/HeadSystemPing/PostSystemPing` |
| Public users | `GET users/public` | — | `List<UserDto>` | startup user list; launcher `TryGetUsersAsync` fallback | JS `getPublicUsers` / `getPublicUsersQueryResult`; C# `UserServiceApi.GetUsersPublic` |
| Users query | `GET Users/Query` | `isHidden`, `isDisabled`, `startIndex`, `limit`, `nameStartsWithOrGreater`, `sortOrder` | `QueryResultUserDto` | user list; launcher user resolution | C# `UserServiceApi.GetUsersQuery`; launcher `EmbyApiClient` |
| User detail | `GET Users/{id}` | `id` | `UserDto` | profile/current user | JS `getUser`; C# `UserServiceApi.GetUsersById`; Launcher `GetUserAsync` |
| Password login | `POST Users/authenticatebyname` | body `{Username, Pw}` (`AuthenticateUserByName`); optional `X-Emby-Authorization` header | `AuthenticationAuthenticationResult` (`User`, `AccessToken`, `ServerId`, ...) | sign-in screen; launcher `EmbyPasswordAuthenticator` | JS `authenticateUserByName`; C# `UserServiceApi.PostUsersAuthenticatebyname` |
| Refresh/validate token | `GET Users/{id}` or `/Users/Query` with token | — | user or 401 | restore/verify | launcher `ValidateCurrentCredentialAsync`/`VerifyAccessTokenAsync` (via official client) |
| Logout | `POST Sessions/Logout` | — | — | sign out | JS `logout`; C# `SessionsServiceApi.PostSessionsLogout` |
| Forgot password | `POST Users/ForgotPassword` | `ForgotPassword` model | `ForgotPasswordResult` | forgot-password startup route (not launcher) | C# `UserServiceApi.PostUsersForgotpassword`; JS not extracted |
| Forgot password PIN | `POST Users/ForgotPassword/Pin` | `ForgotPasswordPin` model | `PinRedeemResult` | forgot-password-pin startup route | C# `UserServiceApi.PostUsersForgotpasswordPin` |
| Create user | `POST Users/New` | `CreateUserByName` model | `UserDto` | launcher admin `CreateUserAsync` | C# `UserServiceApi.PostUsersNew` |
| Delete user | `POST Users/{id}/Delete` (also `DELETE Users/{id}` alias) | `id` | — | launcher admin `DeleteUserAsync` | C# `UserServiceApi.PostUsersByIdDelete`, `DeleteUsersById` |
| Update user policy | `POST Users/{id}/Policy` | `UserPolicy` (`IsAdministrator`, etc.) | — | launcher admin `SetUserAdministratorAsync` | C# `UserServiceApi.PostUsersByIdPolicy` |
| Rename user | `POST Users/{id}` | `UserDto` body, `id` | — | launcher admin `SaveUserNameAsync` | C# `UserServiceApi.PostUsersById`; launcher comment `ServerAdministrationService.cs:239` |
| Change password | `POST Users/{id}/Password` | `UpdateUserPassword` body | — | profile password change | C# `UserServiceApi.PostUsersByIdPassword` |
| User configuration | `POST Users/{id}/Configuration`, `POST Users/{id}/Configuration/Partial` | `UserConfiguration` / partial object | — | user settings sync (home screen, etc.) | C# `UserServiceApi.PostUsersByIdConfiguration(Partial)`; JS `updatePartialDisplayPreferences`? separate usersettings path |
| Clear track selections | `POST Users/{id}/TrackSelections/{tracktype}/Delete` (derived path) | `trackType` (audio/subtitle) | — | clear saved audio/subtitle tracks | C# `UserServiceApi.DeleteUsersByIdTrackselectionsByTracktype`; JS `clearUserTrackSelections` method name observed (literal not extracted) |
| Upload user image | `POST Users/{id}/Images/{type}` (derived) | multipart image | — | profile avatar (launcher future) | JS `uploadUserImage` method; C# image APIs in `UserServiceApi`/`ImageServiceApi` (exact method inspect before use) |
| User image URL | `GET Users/{id}/Images/Primary?...` | `tag`, `height`, `width`, `quality` etc. | image bytes | user avatar UI; launcher `GetUserImageUrl` | JS `getUserImageUrl`; launcher `ServerAdministrationService.GetUserImageUrl`; web `profile.js` uses `{height:200, tag, type:"Primary"}` |
| API keys | `GET Auth/Keys`, `POST Auth/Keys`, `POST Auth/Keys/{key}/Delete` or `DELETE Auth/Keys/{key}` | paging/options | auth key list/result | `/apikeys` admin; launcher future | JS `createApiKey` → `POST Auth/Keys`; C# `SessionsServiceApi.GetAuthKeys/PostAuthKeys/PostAuthKeysByKeyDelete/DeleteAuthKeysByKey` |

## 2. User views, items, libraries, search

| Feature | Path | Method / key parameters | Response | Consumer | Evidence |
| --- | --- | --- | --- | --- | --- |
| User views (libraries) | `GET Users/{userId}/Views` | `includeExternalContent?` | `QueryResultBaseItemDto` | Drawer My Media, launcher libraries/home | JS `getUserViews`; C# `UserViewsServiceApi.GetUsersByUseridViews` |
| Items query | `GET Users/{userId}/Items` (or `GET Items` for server-level) | see parameter list below | `QueryResultBaseItemDto` | Libraries, Search, Home fallback, sections | JS `getItems`; C# `ItemsServiceApi.GetUsersByUseridItems` |
| Item details | `GET Users/{userId}/Items/{id}` (or `GET Items/{id}`) | `userId`, `id`, fields | `BaseItemDto` | Details pages, launcher `GetItemAsync` | JS `getItem`; C# `UserLibraryServiceApi.GetUsersByUseridItemsById` |
| Root folder | `GET Users/{userId}/Items/Root` | — | `BaseItemDto` | folder root | JS `getRootFolder`; C# `UserLibraryServiceApi.GetUsersByUseridItemsRoot` |
| Item ancestors | `GET Items/{id}/Ancestors` | `userId` | `List<BaseItemDto>` | breadcrumbs | C# `LibraryServiceApi.GetItemsByIdAncestors`; JS method not extracted |
| Latest items | `GET Users/{userId}/Items/Latest` | `limit`, `parentId`, `fields`, `includeItemTypes`, `mediaTypes`, `isFolder`, `isPlayed`, `groupItems`, `enableImages`, `imageTypeLimit`, `enableImageTypes`, `enableUserData` | `List<BaseItemDto>` | Home "Recently Added", libraries | JS `getLatestItems`; C# `UserLibraryServiceApi.GetUsersByUseridItemsLatest` |
| Resume items | `GET Users/{userId}/Items/Resume` | standard item query params | `QueryResultBaseItemDto` | Continue Watching | JS `getResumableItems`; C# `ItemsServiceApi.GetUsersByUseridItemsResume` |
| Next up | `GET Shows/NextUp` | `userId`, `seriesId`, `limit`, `fields`, ... | `QueryResultBaseItemDto` | Home Next Up; TV library; launcher future `GetNextUpAsync` | JS `getNextUpEpisodes`; C# `TvShowsServiceApi` (next-up method) |
| Upcoming episodes | `GET Shows/Upcoming` | query | `QueryResultBaseItemDto` | optional | JS `getUpcomingEpisodes`; C# `TvShowsServiceApi` |
| Missing episodes | `GET Shows/Missing` | query; server ≥ 4.8.0.59 | `QueryResultBaseItemDto` | optional | JS `getMissingEpisodes` |
| Seasons | `GET Shows/{seriesId}/Seasons` | `userId`, `fields`, ... | `QueryResultBaseItemDto` | Series details | JS `getSeasons`; C# `TvShowsServiceApi` |
| Episodes | `GET Shows/{seriesId}/Episodes` | `seasonId`, `startItemId`, `limit`, `fields`, ... | `QueryResultBaseItemDto` | Series details, library | JS `getEpisodes`; C# `TvShowsServiceApi` |
| Similar items | `GET Items/{itemId}/Similar` | `userId`, `limit`, `fields`, ... | `QueryResultBaseItemDto` | More Like This row | JS `getSimilarItems`; C# `LibraryServiceApi.GetItemsByIdSimilar` |
| Intros | `GET Users/{userId}/Items/{itemId}/Intros` | `fields`, image options | `QueryResultBaseItemDto` | playback intros | JS `getIntros`; C# `UserLibraryServiceApi.GetUsersByUseridItemsByIdIntros` |
| Local trailers | `GET Users/{userId}/Items/{itemId}/LocalTrailers` | image options, fields | `List<BaseItemDto>` | details trailers | JS method grep `getLocalTrailers`; C# `UserLibraryServiceApi.GetUsersByUseridItemsByIdLocaltrailers` |
| Special features | `GET Users/{userId}/Items/{itemId}/SpecialFeatures` | image options, fields | `List<BaseItemDto>` | details specials | JS method grep `getSpecialFeatures`; C# `UserLibraryServiceApi.GetUsersByUseridItemsByIdSpecialfeatures` |
| Additional parts | `GET Videos/{itemId}/AdditionalParts` | `userId`, fields, image options | `QueryResultBaseItemDto` | multi-part videos | JS `getAdditionalParts` (API method name grep); C# `UserLibraryServiceApi.GetVideosByIdAdditionalparts` |
| Theme media | `GET Items/{itemId}/ThemeMedia` | `userId`, `inheritFromParent?` etc. | `AllThemeMediaResult`/theme result | details theme media | JS `getThemeMedia`; C# (generated method in `LibraryServiceApi`/`ItemsServiceApi` — inspect exact name) |
| Critic reviews | `GET Items/{itemId}/CriticReviews` | paging | `QueryResultBaseItemDto` | details critic reviews | JS method `getCriticReviews`? (method name observed in grep); C# `LibraryServiceApi.GetItemsByIdCriticreviews` |
| Instant mix | `GET Items/{itemId}/InstantMix` | query | `QueryResultBaseItemDto` | music mix | JS `getInstantMixFromItem`; C# `InstantMixServiceApi` |
| Movie recommendations | `GET Movies/Recommendations` | `userId`, query | `QueryResultBaseItemDto` (or recommendation DTO list) | Home recommendations | JS `getMovieRecommendations`; C# `MoviesServiceApi` |
| Artists / album artists | `Artists` / `Artists/AlbumArtists` (derived) | `userId`, `parentId`, `startIndex`, `limit`, `recursive`, `fields`, ... | `QueryResultBaseItemDto` | music views | JS `getArtists`, `getAlbumArtists`; C# `ArtistsServiceApi` |
| Music genres | `MusicGenres` (derived) | `userId`, query | `QueryResultBaseItemDto` | music genres | JS `getMusicGenres`, `getMusicGenre`; C# `MusicGenresServiceApi` |
| Genres | `Genres` (derived) | `userId`, `parentId`, `includeItemTypes`, ... | `QueryResultBaseItemDto` | genre filters | C# `GenresServiceApi`; JS method not in grep |
| Persons | `Persons` (derived) | query | `QueryResultBaseItemDto` | people browse | C# `PersonsServiceApi` |
| Studios | `Studios` (derived) | query | `QueryResultBaseItemDto` | studio filters | C# `StudiosServiceApi` |
| Item refresh | `POST Items/{itemId}/Refresh` (derived) | `metadataRefreshMode`, `imageRefreshMode`, `replaceAllMetadata`, `replaceAllImages` | — | metadata refresh | C# `ItemRefreshServiceApi`; JS endpoint strings `/Refresh` |
| Refresh library | `POST Library/Refresh` (derived) | — | — | admin scan | launcher `ServerAdministrationService.RefreshLibraryAsync` via `LibraryServiceApi`; C# methods inspect exact name |
| Virtual folders query | `GET Library/VirtualFolders/Query` (or `POST` per JS/C#) | `userId` etc. | `QueryResultVirtualFolderInfo` / list | admin libraries; launcher `GetLibrariesAsync` | JS `getVirtualFolders`; C# `LibraryStructureServiceApi` |
| Virtual folder add/remove | `POST Library/VirtualFolders` / `DELETE Library/VirtualFolders?name=...` (derived) | `LibraryAddVirtualFolder`/`name`, `collectionType`, `paths`, `refreshLibrary` | — | admin add/remove library | C# `LibraryStructureServiceApi` methods (inspect names); launcher `AddLibraryAsync`/`RemoveLibraryAsync`; JS endpoint strings `/Library/...` not fully extracted → verify |
| Physical paths | `GET Library/PhysicalPaths` | — | list of paths | library setup | JS `getPhysicalPaths` |
| Item delete | `DELETE Items/{id}` / `POST Items/Delete?ids=` | `ids` | — | admin delete | JS endpoint strings `/Items/Delete`; C# `LibraryServiceApi.DeleteItemsById`/`DeleteItems` |
| Directory contents | `POST Environment/DirectoryContents` (server ≥ 4.8.0.53; else GET) | `path`, `includeFiles`, `includeDirectories` | file system entries | folder picker | JS `getDirectoryContents` |
| Search | `GET Users/{userId}/Items?SearchTerm=...&Recursive=true&...` + optional item types | see Search doc; `EnableTotalRecordCount`, `ImageTypeLimit`, `Limit`, `ParentId`, `Fields`, `GroupProgramsBySeries`, `HasAired` | `QueryResultBaseItemDto` with `ItemTypes` when `IncludeSearchTypes` | Search page; launcher `SearchAsync` | JS `getSearchResults` → `getItems` + `getItemTypes`; verified params in `search.js` |
| Search item types | JS `getItemTypes(userId, query)` — literal endpoint not extracted | — | `{Items: ItemTypes}` | Search type sections | JS method exists in `getSearchResults` (endpoint `[UNVERIFIED]`) |
| Report searched item | `POST Users/{userId}/SearchedItems` | `UserLibraryReportItemsSearched` model | — | search reporting (`reportSearched:true`) | C# `UserLibraryServiceApi.PostUsersByUseridSearcheditems`; JS endpoint strings `/SearchedItems` |
| Recently searched delete | `POST/DELETE Users/{userId}/RecentlySearched/Delete` (derived) | — | — | clear recent searches | JS endpoint string `/RecentlySearched/Delete`; exact verb `[UNVERIFIED]` |
| Report items searched (web?) | same as `/SearchedItems` | — | — | search cards | as above |

**Items query parameters** verified in C# `ItemsServiceApi` signatures (all available to `GetUsersByUseridItems`): `userId`, `startIndex`, `limit`, `recursive`, `sortOrder`, `sortBy`, `parentId`, `fields`, `excludeItemTypes`, `includeItemTypes`, `filters`, `isFavorite`, `isPlayed`, `searchTerm`, `genres`, `officialRatings`, `tags`, `excludeTags`, `years`, `studios`, `studioIds`, `person`, `personIds`, `personTypes`, `artistIds`, `albumIds`, `artists`, `albums`, `ids`, `excludeItemIds`, `enableImages`, `enableUserData`, `imageTypeLimit`, `enableImageTypes`, `mediaTypes`, `videoTypes`, `audioCodecs`, `audioLayouts`, `videoCodecs`, `containers`, `subtitleCodecs`, `path`, `minOfficialRating`, `maxOfficialRating`, `hasSubtitles`, `hasTrailer`, `hasThemeSong`, `hasThemeVideo`, `isHD`, `isMissing`, `isUnaired`, `isMovie`, `isSeries`, `isFolder`, `isNews`, `isKids`, `isSports`, `isNew`, `isPremiere`, `isNewOrPremiere`, `isRepeat`, `is3D`, `isLocked`, `isPlaceHolder`, `collapseBoxSetItems`? (parameter list names: `groupItemsIntoCollections`?), `adjacentTo`, `minIndexNumber`, `minStartDate`, `maxStartDate`, `minEndDate`, `maxEndDate`, `minPlayers`, `maxPlayers`, `parentIndexNumber`, `hasParentalRating`, `minCommunityRating`, `minCriticRating`, `airedDuringSeason`, `minPremiereDate`, `maxPremiereDate`, `minDateLastSaved`, `minDateLastSavedForUser`, `hasOverview`, `hasImdbId`, `hasTmdbId`, `hasTvdbId`, `isSpecialSeason` etc. Use the generated method's typed parameters — do not hand-build this query for C# calls.

## 3. Home screen sections

| Feature | Path | Method / params | Response | Evidence |
| --- | --- | --- | --- | --- |
| Home sections | `GET Users/{userId}/HomeSections` | `displayMode` (`tv` or `mobile,desktop`), optional `isEditMode` | list of section objects (`Id`, `Name`, `SectionType`, `CollectionType`, `ViewType`, `ScrollDirection`, `Items`, `Href`, ...) | JS `getHomeScreenSections` (path literal verified); no C# generated method found in 4.10.2 snapshot → launcher raw extension candidate |
| Home section items | `GET Users/{userId}/Sections/{sectionId}/Items` | query (`Fields`, `ImageTypeLimit`, `EnableImageTypes`, `Limit`, `RandomSeed`, item-query params) | `QueryResultBaseItemDto` | JS `getHomeScreenSectionItems` (path literal verified); no C# generated method → launcher raw extension candidate |
| Home screen edit/move/delete | JS endpoint strings `/HomeSections`, `/HomeSections/Move`, `/HomeSections/Delete`; C# models `UserLibraryHomeSections`-related (`UserLibraryMoveHomeSections.cs`, `UserLibraryDeleteHomeSections.cs`) | — | — | JS strings (`apiclient.js` endpoint list); C# model classes exist; exact methods/verbs `[UNVERIFIED]` |

## 4. Playback reporting and sessions

| Feature | Path | Body / params | Response | Evidence |
| --- | --- | --- | --- | --- |
| Playback info | `POST Items/{itemId}/PlaybackInfo` | `PlaybackInfoRequest`/DeviceProfile JSON (`{DeviceProfile: ...}` per JS; C# model `PlaybackInfoRequest`) | `PlaybackInfoResponse` (`MediaSources`, `PlaySessionId`, `ErrorCode`) | JS `getPlaybackInfoInternal`; C# `ItemsServiceApi` posted playback info method (inspect exact name) |
| Report start | `POST Sessions/Playing` | `PlaybackStartInfo` | — | JS `reportPlaybackStart`; C# `PlaystateServiceApi.PostSessionsPlaying` |
| Report progress | `POST Sessions/Playing/Progress` | `PlaybackProgressInfo` | — | JS `reportPlaybackProgress`; C# `PlaystateServiceApi.PostSessionsPlayingProgress` |
| Report stopped | `POST Sessions/Playing/Stopped` | `PlaybackStopInfo` | — | JS `reportPlaybackStopped`; C# `PlaystateServiceApi.PostSessionsPlayingStopped` |
| Playing ping | `POST Sessions/Playing/Ping` | `playSessionId` | — | C# `PlaystateServiceApi.PostSessionsPlayingPing` |
| Legacy per-user playing | `POST Users/{userId}/PlayingItems/{itemId}`, `.../Progress`, `DELETE ...` | playing DTOs | — | C# `PlaystateServiceApi.PostUsersByUseridPlayingitemsById(Progress)`, `DeleteUsersByUseridPlayingitemsById` |
| Sessions list | `GET Sessions` | `controllableByUserId`, `deviceId`, `id` | `List<SessionSessionInfo>` | JS `getSessions`; C# `SessionsServiceApi.GetSessions`; launcher raw `GET /Sessions` |
| Play queue | `GET Sessions/PlayQueue` | `id`, `deviceId` | `QueryResultBaseItemDto` | JS `getPlayQueue`; C# `SessionsServiceApi.GetSessionsPlayqueue` |
| Remote play command | `POST Sessions/{id}/Playing` | `PlayRequest` (`ItemIds`, `StartPositionTicks`, `PlayCommand`, `MediaSourceId`, `AudioStreamIndex`, `SubtitleStreamIndex`) | — | C# `SessionsServiceApi.PostSessionsByIdPlaying`; JS `sendPlayCommand` |
| Remote playstate command | `POST Sessions/{id}/Playing/{command}` | `PlaystateRequest` (`SeekPositionTicks`, etc.) + `PlaystateCommand` in path (`Stop`, `Pause`, `Unpause`, `NextTrack`, `PreviousTrack`, `Seek`, `Rewind`, `FastForward`) | — | C# `SessionsServiceApi.PostSessionsByIdPlayingByCommand`; JS `sendPlaystateCommand` |
| General command | `POST Sessions/{id}/Command` (derived) | `GeneralCommand` (`Name`, ...) | — | C# `SessionsServiceApi.PostSessionsByIdCommand`, `PostSessionsByIdCommandByCommand` |
| Message to session | `POST Sessions/{id}/Message` | `text`, `header`, `timeoutMs` | — | C# `SessionsServiceApi.PostSessionsByIdMessage` |
| Viewing report | `POST Sessions/{id}/Viewing` | `itemType`, `itemId`, `itemName` | — | C# `SessionsServiceApi.PostSessionsByIdViewing` |
| Capabilities | `POST Sessions/Capabilities` (and Full) | `playableMediaTypes`, `supportedCommands`, `supportsMediaControl`, `supportsSync` / `ClientCapabilities` | — | C# `SessionsServiceApi.PostSessionsCapabilities(Full)` |
| Send message to user session | `POST Sessions/{id}/Users/{userId}` / `DELETE` | — | — | C# `SessionsServiceApi.PostSessionsByIdUsersByUserid(Delete)` |
| Played items (user data) | `POST Users/{userId}/PlayedItems/{itemId}` / `.../Delete` | `datePlayed?` | `UserItemDataDto` | JS `markPlayed`/`markUnplayed`; C# `PlaystateServiceApi.PostUsersByUseridPlayeditemsById(Delete)` |
| Favorite items | `POST Users/{userId}/FavoriteItems/{itemId}` / `.../Delete` | — | `UserItemDataDto` | JS `updateFavoriteStatus`; C# `UserLibraryServiceApi.PostUsersByUseridFavoriteitemsById(Delete)` |
| Item rating | `POST Users/{userId}/Items/{itemId}/Rating` / `.../Delete` | `likes` | `UserItemDataDto` | JS `updateUserItemRating`; C# `UserLibraryServiceApi.PostUsersByUseridItemsByIdRating(Delete)` |

## 5. Settings, display preferences, localization

| Feature | Path | Method / params | Evidence |
| --- | --- | --- | --- |
| User settings (read) | `GET usersettings/{userId}` | — (server ≥ 4.9.0.23) | JS `getDisplayPreferences`; C# `DisplayPreferencesServiceApi.GetUsersettingsByUserid` |
| User settings (save) | `POST usersettings/{userId}` | JSON object | JS `updateDisplayPreferences`; C# `DisplayPreferencesServiceApi.PostUsersettingsByUserid` |
| User settings partial | `POST usersettings/{userId}/Partial` | partial JSON object | JS `updatePartialDisplayPreferences`; C# `DisplayPreferencesServiceApi.PostUsersettingsByUseridPartial` |
| Legacy display preferences | `GET DisplayPreferences/usersettings?userId=..&client=emby`; `POST DisplayPreferences/{displayPreferencesId}?userId=..` | `DisplayPreferences` model | JS `getDisplayPreferences`/`updateDisplayPreferences` (old branch); C# `DisplayPreferencesServiceApi.GetDisplaypreferencesById`, `PostDisplaypreferencesByDisplaypreferencesid` |
| Cultures | `GET Localization/Cultures` / `GET Localization/cultures` (case per client) | — | JS `getCultures`; C# `LocalizationServiceApi`; used by `selectAudioLanguage` |
| Countries | `GET Localization/countries` | — | JS `getCountries`; C# `LocalizationServiceApi` |
| Parental ratings | `GET Localization/ParentalRatings` | — | JS `getParentalRatings` |
| Server configuration | `GET System/Configuration` | — | JS `getServerConfiguration`; C# `ConfigurationServiceApi` (`GetSystemConfiguration` etc.) |
| Devices config | `GET System/Configuration/devices` | — | JS `getDevicesOptions` |
| Notifications services/types | `GET Notifications/Services?UserId=`, `GET Notifications/Services/Configured?UserId=`, `GET Notifications/Services/Defaults?UserId=&NotifierKey=`, `GET NotificationTypes?userId=` (method-derived) | — | JS `settings/notifications.js`; C# `NotificationsServiceApi` |

## 6. Admin, logs, tasks, sync, live TV selected

| Feature | Path | Method / params | Evidence |
| --- | --- | --- | --- |
| System logs query | `GET System/Logs/Query` (derived) | `startIndex`, `limit` | C# `SystemServiceApi.GetSystemLogsQuery`; launcher `GetLogFilesAsync` |
| System log lines | `GET System/Logs/{name}/Lines` | `name` | JS `getLogLines`; C# `SystemServiceApi.GetSystemLogsByNameLines`; launcher `GetLogLinesAsync` |
| Log file download | `GET System/Logs/{name}` | `sanitize?` | C# `SystemServiceApi.GetSystemLogsByName`; JS `getLogDownloadUrl` |
| Activity log | `GET System/ActivityLog/Entries` | `startIndex`, `limit`, `minDate` | JS `getActivityLog`; C# `ActivityLogServiceApi`; launcher `GetActivityLogAsync` |
| Scheduled tasks | `GET ScheduledTasks` | `isHidden?`, `isEnabled?` | JS `getScheduledTasks`; C# `ScheduledTaskServiceApi.GetScheduledtasks` |
| Task by id | `GET ScheduledTasks/{id}` | — | C# `GetScheduledtasksById`; JS `getScheduledTask` |
| Start task | `POST ScheduledTasks/Running/{id}` | — | JS `startScheduledTask`; C# `PostScheduledtasksRunningById` |
| Stop task | `DELETE ScheduledTasks/Running/{id}` | — | JS `stopScheduledTask`; C# `DeleteScheduledtasksRunningById`; launcher `StopTaskAsync` |
| Task triggers | `POST ScheduledTasks/{id}/Triggers` | `List<TaskTriggerInfo>` | C# `PostScheduledtasksByIdTriggers` |
| Sync jobs | `GET Sync/Jobs` (derived from `SyncServiceApi`) | `status?` etc. | C# `SyncServiceApi`; launcher `GetSyncJobsAsync` |
| Devices list/delete | `GET Devices`, `DELETE Devices?id=` (derived) | `sortOrder` | JS `getDevices`; C# `DeviceServiceApi.GetDevices/DeleteDevices/PostDevicesDelete` |
| Packages (plugins) | `GET Packages`, `POST Packages/Installed/{name}`, `DELETE Packages/Installing/{id}` (derived) | query/params | C# `PackageServiceApi`; JS package methods |
| Live TV | see `../Pages/Live-TV/README.md` and `LiveTvServiceApi.cs` | many | JS/C# |
| Reboot/shutdown server | `POST System/Restart`, `POST System/Shutdown` (derived) | — | C# `SystemServiceApi.PostSystemRestart/PostSystemShutdown`; not used by launcher |
| Wake-on-LAN info | `GET System/WakeOnLanInfo` (derived) | — | C# `SystemServiceApi.GetSystemWakeonlaninfo` |
| System endpoint | `GET System/Endpoint` | — | C# `SystemServiceApi.GetSystemEndpoint` |
| Release notes | `GET System/ReleaseNotes` / `Versions` (derived) | — | C# `SystemServiceApi.GetSystemReleasenotes(Versions)` |

## 7. Images and media URLs (client-composed / binary)

| Purpose | URL / pattern | Evidence |
| --- | --- | --- |
| Item image | `GET /Items/{itemId}/Images/{type}` or `/Items/{itemId}/Images/{type}/{index}` with `tag`, `width`/`maxWidth`, `height`, `quality`, crop options | JS `getImageUrl`/`getImageUrls`; launcher `EmbyApiClient.GetImageBytesAsync` uses `RestRequest("/Items/{Id}/Images/{Type}", Method.Get)` with query; launcher `GetImageUrl` → `Items/{id}/Images/{imageType}?width=..&tag=..` |
| User image | `GET /Users/{userId}/Images/{type}` | JS `getUserImageUrl`; launcher `ServerAdministrationService.GetUserImageUrl` |
| Direct stream (external/launcher) | `GET /Items/{itemId}/file?api_key=...&MediaSourceId=...` | launcher `EmbyApiClient.GetDirectStreamUrl` (documented URL builder); media server usually also returns `DirectStreamUrl` in `MediaSources` |
| Transcode stream (launcher) | `GET /Items/{itemId}/Stream.mkv?api_key=...&VideoCodec=h264&AudioCodec=aac,mp3&MaxWidth=1920&VideoBitrate=8000000&AudioBitrate=128000&MediaSourceId=...` | launcher `GetTranscodeUrl`; server usually returns `TranscodingUrl` |
| Universal audio stream | `GET /Audio/{itemId}/universal?...` | JS `getAudioStreamUrl` |
| Subtitle stream | `GET /Videos/{itemId}/{mediaSourceId}/Subtitles/{index}/Stream.{format}?api_key=...` | launcher `GetSubtitleUrl` (extension map srt/vtt/ass); JS `getSubtitleUrl` (via playbackManager); C# `SubtitleServiceApi` stream methods |
| Remote subtitle search | `GET/POST Videos/{id}/{mediaSourceId}/RemoteSearch/Subtitles/{language}` etc. | C# `SubtitleServiceApi` methods (`GetItemsByIdRemotesearchSubtitlesByLanguage`, `PostItemsByIdRemotesearchSubtitlesBySubtitleid`) |
| Item download/original file | `/Items/{id}/Download`, `/Items/{id}/File` (derived) | C# `LibraryServiceApi.GetItemsByIdDownload/GetItemsByIdFile`; JS `getItemDownloadUrl`, `getItemOriginalFileUrl` |

## 8. Launcher-specific raw endpoints (explicit, documented)

| Endpoint | File / lines | Why manual | Test coverage |
| --- | --- | --- | --- |
| `GET /Sessions` | `EmbyApiClient.cs:563-568` | official client snapshot has no session-list method | unit/stub + live read-only check per `Progess.md` |
| `GET /Items/{Id}/Images/{Type}` | `EmbyApiClient.cs:786` | binary image fetch not exposed by generated service | live smoke + cache tests |
| `Items/{id}/Images/...`, `Items/{id}/file`, `Items/{id}/Stream.mkv`, `Videos/{id}/{mediaSourceId}/Subtitles/{index}/Stream.{ext}` | `EmbyApiClient.cs:803-860` | URL builders for external players/images/subtitles | URL normalization tests |
| `WebSocket /embywebsocket?api_key=...&deviceId=...` | `WebSocketManager.cs:58` | official C# client has no WebSocket | live WS check (`Progess.md` A.4) |

## 9. `Emby.ApiClients` official repo notes

- Clone at `EMBY Theater GIT Clonned/Emby.ApiClients` is commit `f8499bd` ("SDK Version 4.10.2.0",
  2026-10-20) — identical to the vendored `src/Emby.ApiClient` (per `OFFICIAL_SOURCE.md`).
- Generated C# classes use RestSharp 112.1.0 + ServiceStack.Text.Core 6.11.0 + System.Text.Json 8.0.5.
- `Clients/Net.RestSharp/EmbyClient.Dotnet` is a second generated .NET client in the repo; the
  launcher uses `Clients/Emby.ApiClient/Emby.ApiClient` (official `ApiClient` + `*ServiceApi`).

## Implementation Blueprint for Emby External Launcher

- **Single API boundary:** add every new server operation to `EmbyApiClient` (or
  `ServerAdministrationService` for admin) using generated services whenever the method exists;
  only hand-build URLs with a comment explaining the generated-client gap, as done for
  `/Sessions`, images and media URLs. Keep this file updated whenever an endpoint is added.
- **Verify before implement:** for any row marked `†` or `[UNVERIFIED]`, first inspect the exact
  generated method literal in `src/Emby.ApiClient/Api/*.cs` or run a read-only live probe on a
  disposable/test server; record the verified literal here.
- **Tests:** each endpoint wrapper gets a stub protocol test asserting method/path/query/body;
  read-only live checks where a test account exists; never run mutation tests on the user's real
  server.
