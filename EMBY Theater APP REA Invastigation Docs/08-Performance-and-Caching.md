# 08 — Performance and Caching

Scope: performance-relevant mechanisms verified in the reference (Electron + hosted web app) and
the baseline in the current launcher. Evidence tags as in `00-Research-Overview.md`.

## 1. Reference frontend loading and caching

### 1.1 App shell loading (`apploader.js`, observed v26.0.58 and v4.10.3.0)

- `apploader.js` (5,979 bytes, identical size in both) is loaded with a cache-busting version:
  `apploader.js?v=26.0.58` / `?v=4.10.3.0`. `index.html` sets `data-appversion` and
  `urlCacheParam="v="+appVersion` so lazy module requests can be versioned.
- The loader shows an `.app-splash-container` splash first, creates the app splash markup, loads
  `modules/alameda/alameda.js` (AMD loader), configures `require.config({ baseUrl, urlArgs })`,
  then loads `./app.js`.
- `app.js` registers routes with dynamic module controllers imported via `Emby.importModule()`
  (wrappers around AMD `require`); pages and settings modules are loaded on demand, not all at
  startup. This code-splitting is why `app.js` is small (56 KB) and controllers/HTML are separate
  files.
- Static assets and module files are served through the web server/service worker; browser HTTP
  cache headers also apply (`[UNVERIFIED]` exact cache headers).

### 1.2 Service worker / offline cache

- `onPromiseLoaded` in `apploader.js` registers `serviceworker.js` (when `caches` and
  `navigator.serviceWorker` exist and protocol is not `file:` and mode isn't native), opens cache
  `embyappinfo`, puts `appversion`, waits for `navigator.serviceWorker.ready`, and requests sync
  registration `emby-sync` if `registration.sync` exists.
- Runtime observation: in the combined reference launch the cache keys were
  `embyappinfo` and `sw-precache-v3-emby-https://tv.emby.media/`; the worker stayed `installing`
  under Electron 8.5.2, blocking `ready` (`[RUNTIME]`, see `live-evidence/runtime-test-2026-12-20`).
- Offline sync (`apphost.supports('sync')`, `SYNC` features) exists in the web client; sync jobs
  and offline downloads are server features (`/Sync/*` endpoints, `server/sync/sync.js`). Not
  investigated in depth.

### 1.3 API-level caching in the JS client

- `getUserViews(options, userId)` caches the in-flight/settled promise in `this._userViewsPromise`
  for the current user when default options are used; it clears the cache on rejection. This
  avoids duplicate view queries during a home render. `[SRC-WEB]` (`apiclient.js` `getUserViews`)
- `getUser(id, enableCache)` supports caching user lookups; `getCurrentUser` uses it.
- Server version and public system info are cached on the client (`serverId()`, `serverVersion()`,
  `isMinServerVersion`, `getPublicSystemInfo() → setSystemInfo`).
- `getHomeScreenSections` caches only implicitly via the server response; the client adds a
  `RandomSeed` per section if absent (`Math.floor(1e7*Math.random())+1`) so subsequent
  `Users/{userId}/Sections/{sectionId}/Items` requests are stable for that render session.
- `getItems` normalizes `Fields` (adds defaults) client-side; no client-side item cache for
  lists was identified beyond views/users. Server responses are requested with `StartIndex` /
  `Limit` for paging.
- `getPlaybackInfoInternal` builds a `DeviceProfile` on every call; no cache observed.

### 1.4 Images

- Image URLs encode requested size: `getImageUrl(itemId, options)` builds `maxWidth`/`width`/`height`/
  `quality`/`tag`/`type`/`index` parameters. `getImageUrls(itemId, imageOptions, sourceOptions)`
  builds multiple standard-width URLs per image for responsive `<img>`/`srcset` usage
  (`StandardWidths`). `getImageUrls` returns local URLs (server-relative).
- Lazy loading: `loading="lazy"` is likely used by cardbuilder/items containers — `[UNVERIFIED]`
  (module not fully read). The web client has `imageLoader`/`imageHelper` modules listed in the
  import map (`modules/common/imagehelper.js`) for load queues/failures.
- The server generates image sizes/crops; the client should request the display width, not full
  originals. Standard widths observed in `apiclient.js` via `StandardWidths` variable; exact array
  values not fully read here (project current defaults: 300 px posters, 1280 px backdrops).

### 1.5 List/scroll performance

- Import map includes `virtual-scroller` (`modules/virtual-scroller/virtual-scroller.js`),
  `emby-itemscontainer` (custom element), `scroller` (`modules/scroller/smoothscroller.js`),
  `emby-scroller`, `emby-tabs`, `cardbuilder`, `viewmanager`, `layoutmanager`, `focusmanager`.
  The item container/scroller system supports horizontal card rows with focus scrolling and
  optional lazy loading; exact virtualization thresholds are `[UNVERIFIED]` (not read).
- `emby-scroller` supports data-attributes `data-horizontal`, `data-focusscroll`,
  `data-centerfocus`, `data-forcescrollbar`, `data-mousewheel` (observed in `home.html`,
  `mpvplayer/video.html`, `settingslist.js` output).
- TV mode uses focus-based scrolling and `headroom` header hide-on-scroll.

### 1.6 Home page: avoiding whole-library loads

Verified from `hometab.js` and `apiclient.js`:

1. On tab open: `apiClient.getCurrentUser()` (one request) then
   `apiClient.getHomeScreenSections({userId, displayMode: layoutmanager.tv ? "tv" : "mobile,desktop"})`
   → **server computes** the ordered home sections (typically a handful) rather than the client
   downloading the whole library.
2. The client injects special sections: `appinfo` ("Discover Emby Premiere", unless recently
   shown and validated) after thefirst section, and `latestdownloads` ("Downloads") when
   downloading + sync features are enabled. Promotion info is cached with key
   `lastappinfopresent5` for `1728e5` ms (~48 h? `1728e5 = 172,800,000 ms` = 48 h).
3. For each section, `fetchSectionItems` builds a query: adds fields `PrimaryImageAspectRatio`,
   `ProgramPrimaryImageAspectRatio`, `ProductionYear`; for empty/`tvshows` collection type adds
   `Status,EndDate`; spotlight sections add `CommunityRating,CriticRating`; `Fields` includes
   requested fields + `Genres,OfficialRating,Taglines` for spotlight; always
   `ImageTypeLimit:1`, `EnableImageTypes: requested + Logo`; sets `Limit` based on layout
   (8 for spotlight in vertical layout, up to 16 vertical / 12 horizontal) unless the section
   query carries its own limit; calls `getHomeScreenSectionItems({query, section})` →
   `GET Users/{userId}/Sections/{section.Id}/Items` (when server home sections supported).
4. Resumption/Continue Watching, Next Up, Latest Media, Libraries (user views) are section
   types produced by the server's `HomeSections` API; the fallback path (servers without the
   feature) builds sections from home screen user settings in `getHomeScreenSections` else branch
   and maps section types (`resume`, `latestmedia`, `nextup`, `userviews`, `playlists`, ...) to
   specific endpoints (`getResumableItems`, `getLatestItems`, `getNextUpEpisodes`, `getUserViews`,
   `getItems(...)` with playlist/folder filters). Those endpoint names are visible in
   `getHomeScreenSectionItems` switch excerpt (`playlists`, `collections` cases verified).
5. Each section's `RandomSeed` keeps a section's items stable within the session but allows
   range requests via `StartIndex`/`Limit` from `getHomeScreenSectionItems` callers.

This is the precise pattern the current launcher should copy: **server-driven section list plus
one request per section with a small Limit**, not a full library fetch.

### 1.7 Electron shell

- Only one BrowserWindow, transparent frameless; no extra renderer processes besides Chromium's
  normal ones; plugins are loaded on demand.
- Window bounds are persisted to `<userData>/windowstate.json` at close (no periodic writes).
- Power-save blockers keep display awake only during video and app suspension only during audio.
- Startup Flow: `loadStartInfo` reads plugin/script directories once; `setStartInfo` injected at
  `dom-ready`.

## 2. Performance problems and current launcher baseline

From `Planned Features/Progess.md` (F/G sections) and source review:

| Area | Reference behavior | Current launcher state | Gap / action |
| --- | --- | --- | --- |
| Page load / double load | not applicable (web client) | earlier duplicate dashboard load fixed (F.1/G.4); TTL cache + in-flight dedupe added; `LoadIfStaleAsync`/`RefreshAsync` | verify no page reloads on every revisit; keep cache TTL tests |
| Home data fetch | server-driven sections; one request per section, limited items; server random seeds | `DashboardViewModel.LoadCoreAsync` runs 5 queries in parallel (`Task.WhenAll`) each limited (view/resume/latest/favorites/items) | add `Users/{id}/HomeSections` support and section-level requests when server supports; keep current fallback |
| Image loading | sized URLs via `maxWidth`; responsive URLs | `ImageCache` with width buckets, concurrency capped (`ConcurrentImageRequests` default 6), disk cache + best-effort eviction by MB, in-flight dedupe, placeholders | add lazy loading when tiles enter viewport; verify eviction; avoid loading images for off-screen tiles |
| List virtualization | web `emby-itemscontainer`/virtual scroller (unverified internals) | `DashboardView` uses virtualizing ListBoxes with recycling per `Progess.md` G.4; `LibraryView` `VirtualizingStackPanel` | enable recycling on library lists; keep smoke tests (note: `SelectionMode="None"` smoke failure was fixed per G.6) |
| Settings re-render | settings list modules load on demand | `SettingsView.xaml` is 65 KB single XAML with all sections; `SettingsViewModel` loads section on selection | consider per-section DataTemplates/views; avoid re-parsing giant XAML |
| Page transitions | CSS animations in web app | 180 ms optional transitions in `MainViewModel.Navigate` | keep optional (`AnimationsEnabled`) |
| Service worker/cache | offline app shell | n/a (native app) | launcher's offline story is explicit local cache only (`Planned Implementation.md` §14) |
| Token redaction/perf | n/a | `AppLogger` redaction reduces tokens in logs | keep |
| WebSocket reconnect | web client browser WS with app-level events | `WebSocketManager` reconnect loop interval setting (10 s default), no backoff/heartbeat (Progess B) | add backoff/heartbeat/frame limit as planned |
| Playback progress throttling | ≥10 s between `timeupdate` reports and ≥5 s movement; immediate pause/unpause etc. | `PlaybackSessionManager` throttled progress timer; pause/resume/seek immediate | align details & test event-name semantics |

## 3. Caching and storage map

| Data | Reference location | Notes |
| --- | --- | --- |
| Server credentials/tokens | web `appStorage` key `servercredentials3` (localStorage/IndexedDB abstraction) | plaintext in browser storage; not a model to copy |
| App preferences (per client/app) | `appSettings` module — `localStorage` per app/user (e.g. `mpv-*`, display mode settings) | `appSettings.get/set` used by plugins and app settings pages |
| User display/settings | server user configuration/display preferences (`usersettings/{userId}`) | synced across clients for user prefs |
| User views / home sections / items | server responses; only `_userViewsPromise` cached in API client | server is source of truth |
| Images | browser HTTP cache + service worker (web); launcher: `%LOCALAPPDATA%\Emby External Launcher\ImageCache` | launcher cache is tag/width keyed on disk |
| Window state | `<userData>/windowstate.json` (Electron) | x,y,width,height,state |
| Electron userData | Windows passes `<data>/electron` as first arg to electron.exe | contains Chromium cache, local storage, service workers |
| App logs | WinForms `SimpleLogManager` logs in data logs folder; Electron console stdout/stderr | launcher: `artifacts/debug/logs/launcher.log` |
| Device ID | WinForms `data/device.txt`; Electron `appStartInfo.deviceId=os.hostname()` | different values per layer (inconsistency) |
| App config | WinForms `BaseApplicationConfiguration` via XML config manager | `RunAtStartup`, etc. |
| Playlists/Queue | web `playQueueManager` in memory + server `Sessions/PlayQueue`/playlist APIs | not persisted locally by reference |

## 4. Implementation Blueprint for Emby External Launcher

- **Add server home sections** (optional fast path in `DashboardViewModel`):
  1. `EmbyApiClient.GetHomeSectionsAsync(displayMode)` → `User.Configuration`/user fetch; if
     endpoint returns 404/unsupported, fall back to current five-query dashboard.
  2. For each returned section create `HomeSection` with server `SectionType`, `ViewType`,
     `ScrollDirection`, `CollectionType`, `Limit`; call `GetHomeSectionItemsAsync(sectionId,
     query)` with `Limit` per device layout, `Fields`, `ImageTypeLimit=1`.
  3. Keep the current user-configurable sections (My Libraries, Continue Watching, Recently
     Added, Favorites, Recently Watched) mapped 1:1 to server sections where possible; do not
     lose toggles/order/hidden-library preferences (`HomeScreenSettings`).
- **Caching/TTL:** keep `PerformanceSettings.HomeCacheSeconds`, `LibraryPageSize` (60),
  `ConcurrentImageRequests` (6), `PosterRequestWidth` (300), `BackdropRequestWidth` (1280),
  `ImageCacheLimitMb` (512); make sure each is actually consumed and tested. Add lazy image
  loading tied to virtualization container recycling.
- **Cancellation:** pass `CancellationToken` through page loads (search-as-you-type, library
  navigation) so stale requests are cancelled; the web client passes `signal` through fetch.
- **Random seed stability:** when implementing server sections, carry `RandomSeed` in the section
  view model so refreshes keep the same "random" picks as the reference.
- **Offline/explicit caching:** do not add a service-worker-like implicit cache; keep explicit
  `ImageCache` + optional user-managed metadata cache (future).
- **Acceptance tests:** (1) Home performs exactly 1 user request + N section requests, not full
  library queries; (2) TTL/in-flight dedupe honored; (3) image request count per page bounded;
  (4) lists recycle containers (UI smoke/log check); (5) progress throttle timing tests;
  (6) no regression in existing 119/125 test checks.
