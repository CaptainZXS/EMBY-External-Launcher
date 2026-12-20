# 09 — Feature Inventory

Status key: **Verified** = observed in source or runtime evidence listed; **Hosted** = implemented in
the hosted web frontend (not in the reference git repos) and documented from fetched code /
observed route; **Launcher** = present in Emby External Launcher (per current source / `Progess.md`);
**Gap** = missing or partial in the launcher.

## A. Startup, identity and connection

| Feature | Reference status / owner | Evidence | Launcher baseline | Gap / action |
| --- | --- | --- | --- | --- |
| Application process host | Verified — WinForms host starts Electron and local bridge | `[SRC-WIN]` `Program.cs`, `ElectronApp.cs`, `TheaterServer.cs` | WPF single process | None (do not adopt Electron) |
| Splash + app loading | Hosted (`apploader.js` splash; service worker gating observed) | `[SRC-WEB]` `apploader.js`; `[RUNTIME]` screenshot of splash in `live-evidence` | Launcher WPF startup | None |
| Onboarding welcome | Hosted; route `/startup/welcome.html`; genuine screenshot captured | `[RUNTIME]`, `[SRC-WEB]` `startup/welcome.*` | `SetupView` initial setup | Align copy/flow if desired; not high priority |
| TV display-mode onboarding toggle | Hosted; `welcome_settings.html` with `chkTVDisplayMode` saved via `settingmethod=enableTVDisplayMode` owner `layoutmanager` | `[SRC-WEB]` | Launcher has Display settings | Out of scope for desktop mouse UI; no TV mode |
| LAN server discovery (UDP 7359) | Verified native bridge + hosted UI route | `[SRC-ELEC]` `serverdiscovery*`, `main.js`; `[SRC-WEB]` route `/startup/selectserver.html` | Not in Core (no UDP discovery found) | **Add `ServerDiscoveryService`** |
| Emby Connect sign-in/signup | Hosted routes + connect service URLs; C# `ConnectServiceApi` exists but unused | `[SRC-WEB]` `connectionmanager.js`; `[SRC-API]` | Not used (future per `Planned Implementation.md` §14) | Defer unless approved |
| Username/password sign-in | Hosted `Users/authenticatebyname`; observed sign-in screen | `[SRC-WEB]`; `[RUNTIME]` DOM text | Verified (`EmbyPasswordAuthenticator`) | Keep |
| Public user list / user choice | Hosted `GET users/public` | `[SRC-WEB]` | Verified identity resolution + user selection | Keep; add tests for multi-user case |
| API key auth | Server admin surface only (`Auth/Keys`); not a Theater login screen | `[SRC-WEB]` `createApiKey`; `[SRC-WIN]` n/a | Verified (`EmbyApiKeyAuthenticator`) | Keep as launcher-specific capability |
| Saved access token restore | Hosted stores in `servercredentials3`; launcher DPAPI | `[SRC-WEB]` `credentials.js` | Verified (`EmbyKnownTokenAuthenticator`, `BuildRestoreAttempts`) | Keep |
| Multiple saved servers | Hosted multi-server address/credential list, Change Server UI | `[SRC-WEB]` `connectionmanager.js`, `credentials.js` | Verified profiles (add/rename/duplicate/default/delete) | Keep; add discovery results into this list |
| Realtime WebSocket | Hosted `ensureWebSocket()` `/embywebsocket?api_key=..&deviceId=..` | `[SRC-WEB]` `apiclient.js` | Verified `WebSocketManager`; gaps in reconnect/heartbeat/401 subscription (`Progess.md` B) | Fix gaps |
| Wake-on-LAN | Electron magic packet bridge; saved server info may include `WakeOnLanInfos` | `[SRC-ELEC]` `wakeonlan*`; `[SRC-WEB]` `connectionmanager.js` | Not present (source grep) | Optional future; needs server WOL info endpoint `GET System/WakeOnLanInfo` (C# `GetSystemWakeonlaninfo`) |
| Remote logout / 401 handling | Hosted API/WS auth | `[SRC-WEB]` | REST handled; WS `AccessDenied` not subscribed | Fix per `Progess.md` B |
| Exit during playback | Electron `shell.js`/`videohandler`/appclose: playback stop on app close | `[SRC-ELEC]` `scripts/appclose.js`, `scripts/videohandler.js` | `MainWindow` close / `PlaybackManager.Dispose` — stop reporting fix noted in G.1 | Ensure stop reported on window close |

## B. Navigation and shell

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Root navigation | Hash-router route table (81/82 routes) | `[SRC-WEB]` `app.js`, `routes.txt` | `MainViewModel.AppPage` + sidebar | Keep native enum; add missing pages as needed |
| Header | Injected buttons per route flags | `[SRC-WEB]` `appheader`, `app.js` | `MainWindow` custom header | Polish |
| Drawer (library) | Home, Search, My Media (views), user/server switch, Downloads, Playlists/Collections | `[SRC-WEB]` `navdrawercontent.js` `getLibraryDrawerHtml` | Sidebar has Home, Libraries, Search, etc. | Add user/server switcher visibility, Favorites link if absent |
| Drawer (settings) | App group + user preferences group + admin group (conditional) | `[SRC-WEB]` `getAppSettingsMenuItems`, `getAdminMenuItems` | Settings center with 3 groups / 21 sections | Align section names & admin gating; hide admin group if no permission or show read-only |
| Back / Home / Search keys | `inputmanager` commands | `[SRC-WEB]`; `[SRC-ELEC]` app-command | `ShortcutService` shortcuts | Add back/forward/home robustly |
| TV horizontal home tabs | `home_horiz/home.js`, per-library tabs for livetv/music/audiobooks/movies/tvshows | `[SRC-WEB]` | Not needed for mouse-first WPF; could be optional | Optional |
| Favorites tab | Home tabs Home/Favorites (`home.js` `getTabs`) | `[SRC-WEB]` | Dashboard Favorites section | Add Favorites page/tab? Partial; current home section covers favorites |
| Metadata Manager | Hosted admin route `/metadatamanager` | `[SRC-WEB]` | Not in launcher | Defer |

## C. Home

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Server-driven home sections | `GET Users/{userId}/HomeSections` with `displayMode`; `GET Users/{userId}/Sections/{id}/Items` | `[SRC-WEB]` `apiclient.js`, `hometab.js` | Fixed 5 sections fetched client-side | Add server sections fast path |
| Section types | `userviews`, `resume`, `nextup`, `latestmedia`, `playlists`, `collections`, etc. | `[SRC-WEB]` `hometab.js`/`getHomeScreenSectionItems` | My Libraries, Continue Watching, Recently Added, Favorites, Recently Watched | Map & optionally add Next Up, Playlists |
| Section personalization | Server computes per-user sections (TV vs mobile/desktop display mode); client adds Premiere info + Downloads | `[SRC-WEB]` `hometab.js` | User-toggleable sections `HomeScreenSettings` | Combine: server sections + local show/hide/order prefs |
| Spotlight / hero layout | `ViewType:"spotlight"`, larger limit (8/16/12) and extra fields | `[SRC-WEB]` `hometab.js` | Cinematic featured hero from resume/recent per `Progess.md` G.5 | Align hero to spotlight item |
| Premiere promo card | Special `appinfo` section, 48 h cache key `lastappinfopresent5`, local placeholder images from GitHub `Emby.Resources` | `[SRC-WEB]` `hometab.js` | No promo (and launcher should not include Emby promo/branding) | Skip (branding/promo not appropriate) |
| Menu/card actions | Play, details, favorite, played, context menus | `[SRC-WEB]` modules | Verified tile commands | Keep; add context menu parity |
| Empty/error states | Inline section states; retry via refresh; `canRefresh` on list routes | `[SRC-WEB]` `app.js`; `[INFERRED]` UI modules | Partial per `Progess.md` F.6 | Add explicit loading/empty/error states with retry |

## D. Libraries and browsing

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Library list from user views | `GET Users/{userId}/Views` | `[SRC-WEB]` `getUserViews` | Verified | Keep |
| Hierarchical browsing (library→folder→show→season→episode/album/tracks) | `/list/list.html` with `parentId`, `collectionType`, etc.; item route `/item` | `[SRC-WEB]` routes; `list.js` (downloaded, not fully read) | Verified (`LibraryViewModel`) | Add breadcrumbs parity check, folder behavior |
| Movies library | Movies view + item cards; filters/sort | `[SRC-WEB]` routes, `movic` modules not fetched; likely `list.js` handles | Verified | Keep |
| TV shows → seasons → episodes | `Shows/{seriesId}/Seasons`, `Shows/{seriesId}/Episodes`; item detail child handling | `[SRC-WEB]` `getSeasons`, `getEpisodes` | Verified (`GetSeasonsAsync`, `GetEpisodesAsync`) | Verify specials/season 0 and next-up |
| Music (artists/albums/tracks) | `/music`, `music/music.js`; Artists/Albums APIs; `InstantMix` | `[SRC-WEB]` routes, API methods | Verified music browsing + internal audio player | Verify album/artist detail layout vs reference |
| Playlists | `/playlists` drawer section, PlaylistServiceApi; route table has list/master? (`/playlists` not in route list but drawer builds dynamic section) | `[SRC-WEB]` `navdrawercontent.js`; `[SRC-API]` `PlaylistServiceApi` | Not implemented (`Progess.md` C/Future) | Add playlists page + add-to-playlist action |
| Search | `/search`, `search/search.js` (7.1 KB), server-side search API | `[SRC-WEB]`; `apiclient.js` `getSearchResults` | Verified (`SearchViewModel`, server-side) | Add type filter parity and recent searches if desired |
| Sorting | `SortBy`, `SortOrder` parameters | `[SRC-WEB]` `getItems` options | Verified six sort fields × two orders; sort changes require reload gap noted | Fix immediate reload |
| Filters | `Filters` (`IsPlayed`, `IsFavorite`, `IsUnplayed`?), `Genres`, `Years`, `Studios`, `OfficialRatings`, `Tags` | `[SRC-API]` `ItemsServiceApi`; `[SRC-WEB]` `getItems` options | Verified played/favorite/genre/year | Optional studios/tags if UI added |
| Pagination | `StartIndex` / `Limit` | `[SRC-WEB]`; `[SRC-API]` | Verified 60/page | Keep configurable |
| Grid/list layouts | card templates + list view | `[SRC-WEB]` `cardbuilder.js`, `list.js`, `listview` | Verified grid/list toggle; grid/list choice not persisted (B) | Persist; add list row layout parity |
| Item context menus | Included in web modules (`itemContextMenu`) | `[SRC-WEB]` import map; not fetched | Launcher context menus for items | Verify parity (play, favorite, watched, go to series, etc.) |
| Pagination/refresh controls | `canRefresh` route flag, pull refresh on touch; refresh button | `[SRC-WEB]` `app.js` | Refresh commands present on pages | Keep |

## E. Details and metadata

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Movie details | `/item/item.html` + `item/item.js` (125 KB) | `[SRC-WEB]` routes | Verified (metadata, cast, media info) | Align layout hierarchy; add loading indicator |
| Series/season/episode details | Same item controller with child navigation | `[SRC-WEB]` | Verified child items | Verify season/episode UX |
| Music album/artist details | Same item controller / music routes | `[SRC-WEB]` | Verified basics | Align tracks list / album art |
| Artwork | Image URLs/tags, logo/backdrop/primary | `[SRC-WEB]` `getImageUrls`, `ImageTags` | Verified `ImageCache` + tags | Add lazy loading |
| Technical media info | MediaSources/MediaStreams display | `[SRC-WEB]` (`mediainfo` module in import map) | Verified | Add video/audio track display polish |
| Theme media | Route `supportsThemeMedia`, API `Items/{id}/ThemeMedia` | `[SRC-WEB]`; `apiclient.js` | Not implemented | Optional future |
| Similar / trailers / specials | APIs: `/Similar`, `/LocalTrailers`, `/SpecialFeatures`, `/Intros`, `/AdditionalParts`; `InstantMix` | `[SRC-WEB]` `apiclient.js` | Not implemented (details page only children) | Add "More like this", trailers, special features |
| Ratings/critic reviews | `CriticReviews`, `CommunityRating`, `CriticRating` | `[SRC-WEB]`; `[SRC-API]` | Verified ratings display | Add critic reviews optional |
| Theme video/song playback | Theme media endpoints | `[SRC-WEB]` | No | Optional |

## F. Playback

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Video playback engine | libmpv native plugin in Electron (only verified engine); DirectShow/MadVR unverified | `[SRC-ELEC]` `plugins/libmpv.js`, `libmpv/*` | LibVLC internal engine verified | Keep LibVLC; no change |
| Playback source resolution | `POST Items/{id}/PlaybackInfo` with DeviceProfile; server `MediaSources` | `[SRC-WEB]` `playbackmanager.js`, `apiclient.js` | `MediaSourceResolver` uses item `MediaSources` + URL builders; no PlaybackInfo call found in resolver | Add PlaybackInfo negotiation + verify transcode reporting |
| Direct play / direct stream / transcode | Device profile (mpv): universal direct play, HLS ts transcode | `[SRC-ELEC]` `libmpv.js`; `[SRC-WEB]` | `PlayMethod` DirectStream/Transcode; local file path via `MediaResolver` | Verify all three methods; show method info |
| Direct file playback (local) | libmpv loads `options.url` (server URL) — web client can hand local? not verified | `[SRC-ELEC]` `libmpv.js`; `[SRC-WEB]` `[UNVERIFIED]` | External players use local file/path mapping; LibVLC engine resolves server URL | Consider local-file fast path in internal engine where mapped |
| Audio playback | Same playback manager + libmpv; audio profile | `[SRC-WEB]`, `[SRC-ELEC]` | `AudioPlayerViewModel`, internal LibVLC engine, queue/shuffle/repeat/mini-player | Add parity: gapless/queue-next/instant mix optional |
| Start position / resume | `startPositionTicks` passed to player; `PlaybackInfo`; server user data | `[SRC-WEB]` `playbackmanager.js`, `libmpv.js` start property | Verified `UserData.PlaybackPositionTicks` resume; `RememberPosition` settings | Keep; test across all methods |
| Pause/resume/seek/stop | player transport + progress reports with event names | `[SRC-WEB]` `playbackmanager.js`; `[SRC-ELEC]` libmpv | Verified (LibVLC) | Ensure pause/unpause report naming and immediate reporting |
| Volume / mute | player methods + `GeneralCommand` WebSocket | `[SRC-WEB]` `inputmanager`; `[SRC-ELEC]` | Verified; internal engine volume/mute | Keep |
| Audio/subtitle track selection | mpv `setAudioStreamIndex`/`setSubtitleStreamIndex`; web track menus | `[SRC-ELEC]` `libmpv.js`; `[SRC-WEB]` | Verified selectors in video player; gaps for external (VLC etc.) | Ensure internal LibVLC track selection works on all containers |
| Subtitle styling | libmpv applies `sub-font-size`, `sub-color`, `sub-back-color` from user settings; web `subtitleAppearanceSettings` | `[SRC-ELEC]` `libmpv.js` lines ~530-590 | Preferences stored but not consumed (Progess B) | Apply subtitle styling in LibVLC or documented limitation |
| Subtitle offset / sync | `sub-delay` property; `SetSubtitleOffset` supported | `[SRC-ELEC]` `libmpv.js`; `[SRC-WEB]` `subtitleoffsetdialog` in import map | Not implemented | Add subtitle delay control to player |
| Subtitle search/download | Remote subtitle search endpoints | `[SRC-WEB]` `SubtitleServiceApi`; web `subtitleeditor`/`subtitleDownload` modules | Not in launcher | Optional future |
| Aspect ratio / zoom | mpv auto/cover/fill; web `toggleAspectRatio`; OSD | `[SRC-ELEC]`; `[SRC-WEB]` `inputmanager` | Not implemented (Progess C) | Add to LibVLC engine |
| Playback speed | `SetPlaybackRate`; mpv `speed` property | `[SRC-ELEC]` `libmpv.js`; `[SRC-WEB]` `getSupportedFeatures` | Not present | Add 0.5–2× speed |
| Chapters | `Chapters` on item; `nextChapter`/`previousChapter`; OSD `btnChapters` | `[SRC-WEB]` `inputmanager`; `videoosd.html` | Not present | Optional; requires LibVLC chapter support |
| Up Next prompt | `upNextContainer` in OSD; `nextItem` queue | `[SRC-WEB]` `videoosd.html`, `playbackmanager.js` | Not present | Add next-episode prompt |
| Play queue / playlist management | `playQueueManager.js`, queue/`queueNext`, move/remove | `[SRC-WEB]` import map + playbackmanager methods | Audio queue exists; video queue not | Add queueNext for series episodes |
| Shuffle / repeat | `toggleShuffle`, `setRepeatMode(RepeatNone|RepeatAll|RepeatOne)`; `repeatnone/all/one` commands | `[SRC-WEB]` `inputmanager`, `playbackmanager.js` | Audio shuffle/repeat cycling exists; video repeat not | Add for video, expose remote commands |
| Remote control from Emby server/clients | WebSocket `Play`/`Playstate`/`GeneralCommand`; session capabilities | `[SRC-WEB]` `apiclient.js`; `[SRC-API]` `SessionsServiceApi`, `GeneralCommand.cs` | Partial per `Progess.md` B (play ignores non-ItemId fields; no repeat/shuffle/rate/next/prev) | Complete command coverage |
| Playback reporting | `POST Sessions/Playing`, `/Progress`, `/Stopped` (throttled timeupdate; immediate pause/unpause) | `[SRC-WEB]`; `[SRC-API]` `PlaystateServiceApi` | Verified live (`Progess.md` G.6) | Keep; align event names |
| External players | Not a reference feature (reference uses internal libmpv) | — | Launcher has MPC-HC/VLC/mpv/custom adapters; external MPC-HC missing on machine | Keep as opt-in; fix known adapter gaps |
| Power management during playback | `video-on/off`, `audio-on/off` `powerSaveBlocker` | `[SRC-ELEC]` `main.js`, `scripts/videohandler.js` | Not in launcher; not essential (could use `SetThreadExecutionState`) | Optional desktop nicety; guard during playback only |
| Screen saver suppression | `screensaverManager` in web app | `[SRC-WEB]` import map | No | Optional |
| CEC | Electron CEC client + command map | `[SRC-ELEC]` | No | Out of scope |
| Refresh-rate switching | `RefreshRate.exe` via `electronrefreshrate://`; mpv setting `mpv-displaysync` | `[SRC-ELEC]` | No | Out of scope (monitor-dependent) |
| Display language/subtitle appearance | Hosted settings + user settings | `[SRC-WEB]` `settings/display.js`, `settings/subtitles.js` | Partial | See Settings |

## G. Settings

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Settings center structure | App group + user preferences group + admin group (permission-gated) | `[SRC-WEB]` `navdrawercontent.js`, `settings.js` | 3 groups, 21 sections | Align labels (General, Playback, Keyboard & Remote / Display, Home Screen, Playback, Subtitles, Profile, Notifications / server) |
| General (app) | `settings/appgeneral.html|js` (app settings) | `[SRC-WEB]` | Verified local settings incl. language, theme, landing page, date/time, confirm exit | Check unused fields (`ShowItemCounts`, `MinimizeToTray`, etc. per Progess B) |
| Playback (app) | `settings/appplayback.html|js` — bitrate/quality per network type | `[SRC-WEB]` | Local playback/transcode prefs | Map quality options; current `PreferredQuality` not consumed |
| Display (user) | `settings/display.html|js` — theme, language, display mode, etc. | `[SRC-WEB]` | Verified partial | Review fields |
| Home Screen (user) | `settings/homescreen.js|html` (edits server user home sections/order) | `[SRC-WEB]` | Local toggles/order/hidden libraries | Decide server-synced vs local home config |
| Playback (user) | `settings/playback.js|html` — resume rewind, skip forward/back, audio language, clear saved track selections | `[SRC-WEB]` | Local playback prefs (resume, remember position, sync, audio/subtitle language) | Map "resume rewind", skip lengths, clear track selections |
| Subtitles (user) | `settings/subtitles.js|html` — subtitle mode (Default/Smart/OnlyForced/HearingImpaired/Always/None), appearance editor, clear saved tracks | `[SRC-WEB]` | Local subtitle preferences | Apply styling to internal player; add subtitle mode |
| Profile (user) | `settings/profile.js|html` — username, avatar upload/delete, password | `[SRC-WEB]` | Profile name edit; avatar/password not in launcher | Add avatar/password via user API |
| Notifications (user) | `settings/notifications.js`; server notification prefs | `[SRC-WEB]` | Local notification toggles | Connect to server notifications API if adopted |
| Keyboard & remote | `settings/keyboard.html|js` — read-only keyboard/remote info; shortcut handling in `inputmanager` | `[SRC-WEB]` | Editable shortcut config + `ShortcutService` (partial per Progess B) | Fix Focus search / Play-Pause global actions |
| Camera upload | `settings/cameraupload.js`; devices camera upload | `[SRC-WEB]` | No | Out of scope |
| Downloads | `settings/download/*`; sync features | `[SRC-WEB]` | No | Out of scope (future in Planned Implementation §14) |
| Server admin sections | dashboard/settings/users/library/livetv/network/transcoding/database/conversions/tasks/logs/devices/plugins/apikeys/premiere | `[SRC-WEB]` `getAdminMenuItems` | Launcher has 12 server sections via `ServerAdministrationService` | See `Pages/Server-Administration/README.md` |
| mpv video/audio settings | Plugin settings routes with `mpv-*` appSettings | `[SRC-ELEC]` `plugins/mpvplayer/*` | N/A (LibVLC) | Map only applicable prefs |

## H. Server administration and other surfaces

| Feature | Reference | Evidence | Launcher baseline | Gap |
| --- | --- | --- | --- | --- |
| Server dashboard/activity | `/dashboard`, `/serveractivity`; `System/ActivityLog/Entries` | `[SRC-WEB]`, `[SRC-API]` | Verified read-only dashboard + activity log | Keep; test mutations separately |
| Users admin | `/users` etc.; `Users/New`, `Users/{id}`, delete, policy | `[SRC-WEB]`; `[SRC-API]` `UserServiceApi` | Implemented in code; mutation tests missing | Add tests |
| Library admin | `/librarysetup`; virtual folders query/add/remove, refresh | `[SRC-WEB]`; `[SRC-API]` | Implemented; mutation tests missing | Add tests |
| Scheduled tasks | `/scheduledtasks`; start/stop | `[SRC-WEB]`; `[SRC-API]` | Implemented; mutation tests missing | Add tests |
| Logs | `/logs`, `/log`; log file list + lines | `[SRC-WEB]`; `[SRC-API]` | Verified read-only redacted logs | Keep |
| Server config | `/dashboard/settings`, `/network`, `/transcoding`, `/database` | `[SRC-WEB]` routes | Read-only display; edits blocked by snapshot | Document limitation honestly |
| Emby Premiere | `/embypremiere` route | `[SRC-WEB]` | Placeholder honest message; no verified API | Keep honest; no fake status |
| Plugins | `/plugins`, `/plugins/install`; `Packages/*` APIs | `[SRC-WEB]`, `[SRC-API]` `PackageServiceApi` | No | Optional future |
| API keys admin | `/apikeys`; `Auth/Keys` | `[SRC-WEB]`; `[SRC-API]` `SessionsServiceApi.PostAuthKeys` etc. | No | Optional future |
| Devices | `/devices`; `Devices` API | `[SRC-WEB]`; `[SRC-API]` `DeviceServiceApi` | No | Optional future |
| Live TV | `/livetv`, `/livetvsetup/*`; LiveTvServiceApi (large) | `[SRC-WEB]`; `[SRC-API]` | Launcher only shows Live TV info read-only | See `Pages/Live-TV/README.md`; full Live TV is large future work |
| Sync/Conversions | `/serverdownloads`, `/conversions`; `SyncServiceApi` | `[SRC-WEB]`; `[SRC-API]` | Read-only list in server admin (sync jobs) | Out of scope beyond read-only |
| Server setup wizard | `/wizard/*` | `[SRC-WEB]` | N/A (launcher is a client, not a server) | Out of scope |
| Notifications (client) | Toasts + server notification system (`Notifications` API) | `[SRC-WEB]` `toast`, `notifications.js`; `[SRC-API]` `NotificationsServiceApi` | Local toasts (Progess A.9) | Optional server notification center |
| Context menus | `itemContextMenu`, context menu behaviours | `[SRC-WEB]` import map; launcher `ContextMenuBehavior` | Launcher has clipboard/media/info menus | Add web-parity item context menus |
| Parental controls / access schedules | Server-side user policy; `ParentalRating` fields | `[SRC-API]` models | Not in launcher UI | Out of scope |

## I. Platform and OS integration (Electron/Windows host only — not for WPF parity)

| Feature | Reference | Evidence | Decision |
| --- | --- | --- | --- |
| HDMI-CEC remote | `cec/cec.js`, `cec/command-map.js`, `cec-client.exe` | `[SRC-ELEC]` `[SRC-WIN]` | Do not implement |
| System sleep/shutdown/restart | `electronapphost://sleep|shutdown|restart` via npm `sleep-mode`/`power-off`; `ApplicationHost.SetSystemToSleep/ShutdownSystem/RebootSystem` use Windows APIs | `[SRC-ELEC]` `main.js`; `[SRC-WIN]` `ApplicationHost.cs:1053-1069` | Out of scope |
| Auto-update | GitHub release check + updater exe | `[SRC-WIN]` `ApplicationHost.cs:911-930`, `ApplicationUpdater.cs` | Not planned for launcher now (`Planned Implementation.md` §14 future) |
| Autorun at startup | `runatstartup-true/false` on `:8154`; `ConfigureAutoRunAtStartup` copies Start Menu shortcut | `[SRC-WIN]` `ApplicationHost.cs:932-948`, `TheaterServer.cs` | Launcher has `MinimizeToTray` setting unused; no autorun. Optional |
| Second instance blocking | Global mutex `EmbyTheater` | `[SRC-WIN]` `Program.cs:84-113` | WPF default allows multiple; consider single-instance mutex in stability phase |
| Window bounds persistence | Electron `windowstate.json` | `[SRC-ELEC]` | WPF can persist window placement (currently not in `settings.json`; verify) |
| CEC driver install prompt / VC runtime install | `Program.cs` | `[SRC-WIN]` | Not applicable |
| Transparent frameless window | Electron BrowserWindow options | `[SRC-ELEC]` | Not applicable (WPF window chrome stays) |
