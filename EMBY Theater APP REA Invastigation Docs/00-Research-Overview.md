# 00 — Research Overview and Evidence Ledger

**Research date:** 2026-12-20
**Scope:** documentation-first reverse engineering of Emby Theater Windows and its companion
Electron project, plus the official Emby API client repository, intended as the blueprint for
rebuilding the Emby Theater experience inside Emby External Launcher.
**Out of scope for this task:** changing application source, replacing pages, modifying API
implementations, or copying reference assets/code.

## 1. What was investigated

### 1.1 Reference clones (all under `EMBY Theater GIT Clonned/`)

| Repository | Remote | Commit cloned | Commit date | Declared version | Licence file |
| --- | --- | --- | --- | --- | --- |
| `emby-theater-windows` | `https://github.com/MediaBrowser/emby-theater-windows` | `6087ca477898b8edcbde39f34613a367373a0b6a` (master) | 2023-09-13 | .NET Framework 4.6.2 WinForms executable `Emby.Theater` + `Emby.Theater.RefreshRate` | GPL-2.0 |
| `emby-theater-electron` | `https://github.com/MediaBrowser/emby-theater-electron` | `db0f4c814ee1e7d9b5f50010065c5cb64a20357e` (master, also tag `3.0.21`) | 2023-09-13 | `package.json` version `3.0.21`, `electron ^9.4.0` devDependency | GPL-2.0 `LICENSE.md`; `package.json` says `MIT` |
| `Emby.ApiClients` | `https://github.com/MediaBrowser/Emby.ApiClients` | `f8499bd9d0e356b8a204a27b142765494dc6f450` (master) | 2026-10-20 | C# client `4.10.2.0` | upstream repository |

`src/Emby.ApiClient` in the current launcher is a verbatim copy of `Clients/Emby.ApiClient/Emby.ApiClient`
at the same `Emby.ApiClients` commit and version (`src/Emby.ApiClient/OFFICIAL_SOURCE.md`,
`Emby.ApiClient.csproj`). The clone was inspected but **not rebuilt**.

### 1.2 Live services inspected read-only

| Service | Evidence | Details |
| --- | --- | --- |
| Local Emby Server `http://localhost:8096` | `GET /System/Info/Public` returned HTTP 200 | `Version: 4.10.3.0`; server name/id observed but not reproduced here; public info only |
| Local Emby Server web client `http://localhost:8096/web/` | HTTP 200; `index.html` contains `data-appversion="4.10.3.0"` | `app.js`, `apploader.js`, `manifest.json`, route table and selected JS/HTML modules fetched into `live-evidence/local-emby-web-4.10.3.0/` |
| Hosted Theater web client `https://tv.emby.media/index.html?autostart=false` | HTTP 200; `data-appversion="26.0.58"`; `manifest.json` version `26.0.58` | `app.js`, manifest, and route table fetched into `live-evidence/tv-emby-media/`; this is the exact URL `emby-theater-electron/main.js` loads |

No credentials, API keys, access tokens, or saved profiles were read, printed, or written into
these documents. The local server was only probed through its unauthenticated public info
endpoint and by reading the static web client files it serves.

### 1.3 Tools actually used

| Tool / capability | Use |
| --- | --- |
| Shell (PowerShell), `git`, `Invoke-WebRequest` | Clone repositories, inspect files, fetch read-only static frontend files, capture local server public info |
| `read` / `grep` / file inspection | Source analysis of clones and of the current launcher |
| `reverse-engineer-anything` skill (loaded) | Checked its guidance. Its REA MCP tools are for binaries/ASAR/packaged apps; the main evidence here is source + hosted JavaScript, so REA binary analysis was not invoked and no REA result is claimed |
| Electron binaries bundled in `emby-theater-windows/Emby.Theater/x64/electron/electron.exe` (8.5.2) | Optional combined-runtime launch of the unchanged Electron shell main process |
| DevTools Protocol (`--remote-debugging-port`, Node 26 built-in `WebSocket`) | Read runtime DOM/URL state, unregister the stuck service worker, capture genuine page screenshot (`Page.captureScreenshot`) |
| .NET SDK 10.0.404 / `dotnet --version` | Environment probe only; reference .NET Framework projects were not built (no MSBuild/VS, no `packages/` folder) |

Tools that were checked for and **not available / not used**: GitHub MCP server, an Emby Server
reverse-engineering skill (not installed), IDA/Ghidra-style .NET decompiler tooling, or a
full IDE build of the legacy solution. None of the findings depend on them.

## 2. Key architectural findings (summary)

1. **The Windows repository does not contain the user interface screens.** It is a .NET
   Framework 4.6.2 **WinForms process host** (`Program.cs`, `AppContext.cs`, `TheaterServer.cs`,
   `App/ElectronApp.cs`) that starts the Electron executable from a sibling `electronapp` folder
   and hosts local infrastructure (paths, logging, scheduling, update check, a small local HTTP
   server on port **8154**). `[SRC-WIN]`
2. **The Electron repository does not contain the application pages either.** Its `main.js`
   loads the **remote hosted Emby web client** `https://tv.emby.media/index.html?autostart=false`
   into a frameless transparent `BrowserWindow`, and exposes native bridges through custom
   protocols (`electronapphost://`, `electronfs://`, `electronserverdiscovery://`,
   `electronwakeonlan://`, `electronrefreshrate://`, `electroncec://`, `electronfile://`). The
   local JS in that repo is limited to host bridges, shell helpers, CEC, and an **mpv player
   plugin** (`plugins/libmpv.js`, `plugins/mpvplayer/*`, native `mpv-win32-*.node`). `[SRC-ELEC]`
3. **Therefore the actual pages, navigation, settings, library browsing, detail pages, search
   and playback orchestration live in the hosted Emby web frontend** loaded at runtime. The
   route table and modules are inspectable in `app.js`/HTML/JS fetched from
   `tv.emby.media` (26.0.58) and the local server's `/web` (4.10.3.0). Both route tables are
   nearly identical (only `/pluginview` differs), which is consistent with the shell loading a
   separately versioned web app. `[SRC-WEB]`
4. **Playback engine discrepancy:** the Windows README says "The app uses DirectShow for both
   audio and video playback, and integrates MadVR support". In the cloned sources there is
   **no DirectShow or MadVR implementation** — only `.gitignore` entries for
   `Emby.Theater.DirectShow/FilterZips/*` (LAV, madVR, XySubFilter, etc.), one log-filter string
   `directshowplayer/refresh` in `TheaterServer.cs`, and the mpv binaries/plugin in the Electron
   repo. DirectShow/MadVR must be treated as `[UNVERIFIED]`/absent from the public clone. The
   verifiable playback engine available for analysis is **libmpv via a Node native plugin**.
5. **API communication is done by the web frontend**, not by the C# shell. The frontend uses
   `modules/emby-apiclient/apiclient.js` and `connectionmanager.js` (REST + WebSocket
   `/embywebsocket`); the official C# client repository is a separate official client that the
   current Emby External Launcher already vendors. The two client families expose the same
   protocol with some endpoint-version differences (see `Backend/API-Endpoint-Inventory.md`).
6. **Runtime reality check (2026-12-20):** combining the unchanged Electron shell with the
   Windows-bundled Electron **8.5.2** (the Electron repo declares ^9.4.0 and has no
   `node_modules/electron`) launched a window titled "Emby" and displayed the hosted splash.
   It stalled because the current hosted frontend waits for a service worker that stays in
   `installing` under Electron 8.5.2. After a research-only DevTools intervention (unregister
   worker + block `serviceworker.js` + reload), the genuine startup route
   `#!/startup/welcome.html` rendered ("Welcome to Emby" with **Next**), and the app then
   auto-advanced to a sign-in route for the local server. No sign-in was performed. See
   `UI-Reference/Screenshots/` and `live-evidence/runtime-test-2026-12-20/`.

## 3. Deliverables and what is inside each

| Document / folder | Purpose |
| --- | --- |
| `01-Application-Architecture.md` | Three-process/source architecture, ownership of each subsystem, startup & shutdown sequence |
| `02-Technology-Stack.md` | Versions, dependencies, build/runtime requirements, observed environment limits |
| `03-Application-Navigation.md` | Route table and transitions (startup, home, library, item, search, settings, playback) |
| `04-Design-System.md` | Reconstructed visual language, spacing, typography, tokens (from CSS/HTML evidence where available; clearly flagged) |
| `05-API-and-Data-Architecture.md` | Both API clients, request pipeline, data flow across frontend/server |
| `06-Authentication-and-Connections.md` | Server discovery, sign-in, user identity, persistence, WebSocket |
| `07-Media-Playback-Architecture.md` | Frontend playback manager, libmpv plugin, shell integrations, gaps |
| `08-Performance-and-Caching.md` | Frontend loader/caching, image URLs, server home sections, current launcher performance notes |
| `09-Feature-Inventory.md` | Full feature matrix by area with status/evidence |
| `10-Current-App-Migration-Strategy.md` | How to map reference behavior into the current launcher |
| `Pages/**` | Page-by-page documentation with an **Implementation Blueprint for Emby External Launcher** |
| `Backend/**` | Endpoint inventory, models, auth, data flows, WebSocket, caching |
| `UI-Reference/**` | Page inventory, component inventory, tokens, genuine screenshots |
| `Migration/**` | Comparison, audit, roadmap, dependency mapping, acceptance tests |

## 4. Completed vs incomplete investigation

### Completed (backed by code/evidence)

- Windows host lifecycle, Electron launch args, local port 8154 endpoints, settings paths,
  scheduled update task, logging, self-update paths.
- Electron main-process features: window options, window-state persistence, custom protocols,
  CEC, server discovery (UDP 7359), Wake-on-LAN, refresh-rate helper, media keys/app commands,
  child process management, mpv plugin registration, power-save blockers.
- Hosted web client route table (81 routes in 4.10.3.0; 82 in 26.0.58 including `/pluginview`),
  settings menu construction (app settings vs user preferences vs server administration),
  home screen section pipeline, API endpoint strings for items/users/sessions/playback/
  display preferences, keyboard/remote input command map, playback manager public method list.
- Built-in mpv playback plugin: settings routes, appSettings keys, libmpv plugin commands and
  player capability list (partially inspected by targeted grep, not full line-by-line read).
- Runtime launch reaching splash → welcome screen (with workaround), screenshot kept.
- Existing launcher audit across `EmbyLauncher.Core`, `EmbyLauncher.App`, tests and
  `Planned Features/*.md`.

### Partly investigated / inferred

- Full logic of large minified modules (item detail page JS is ~125 KB, video OSD JS ~112 KB,
  playback manager ~113 KB, API client ~118 KB) was inspected with targeted symbol/string
  searches and selected excerpts, not every line. Where behavior is described beyond the
  excerpt, the docs label it `[INFERRED]` or cite the module function that owns it.
- Component styling/design tokens: CSS modules referenced by the web app were not all fetched;
  tokens in `UI-Reference/Design-Tokens.md` are limited to observed screenshots and specific
  markup/CSS class evidence. Items not verified are marked `[UNVERIFIED]`.
- Home screen exact section definitions come from the server's `Users/{id}/HomeSections`
  response; the shape is inferred from the client code (`SectionType`, `CollectionType`,
  `ViewType`, `ScrollDirection`, `Items`, `Href`, etc.). A live authenticated response was
  not inspected (no credentials used).

### Not verified / blocked

- **Authenticated runtime screens** (Home logged in, Libraries, Details, Search, Settings
  panels, Video/Audio player rendering) were **not captured**, because doing so requires
  signing in and could expose the local user's private library. Those pages are documented
  from the fetched frontend code and route/markup evidence, clearly labelled.
- **Windows solution build**: cannot be built here: legacy `ToolsVersion="12.0"` csproj style,
  `packages/` folder absent, .NET Framework 4.6.2 targeting pack/MSBuild not present (only
  .NET SDK 10.0.404).
- **Electron repo standalone install**: `node_modules/electron` not present; only the
  Windows-bundled Electron 8.5.2 was available, which is older than the declared `^9.4.0`.
- **DirectShow/MadVR implementation**: not present in the public clone; not verified.
- **Playback with real media**: not exercised in this research task (no login/streaming).
- **Server admin mutations / Live TV / Sync / Downloads / plugins**: documented at route and
  feature-ownership level; no live admin actions were performed.

## 5. Evidence quick map

| Topic | Primary evidence files |
| --- | --- |
| Windows startup & Electron launch | `emby-theater-windows/Emby.Theater/Program.cs`, `App/ElectronApp.cs`, `App/ApplicationHost.cs`, `TheaterServer.cs` |
| Hosted URL & bridges | `emby-theater-electron/main.js`, `apphost.js`, `shell.js`, `filesystem.js`, `fullscreenmanager.js`, `serverdiscovery/*`, `wakeonlan/*`, `cec/*`, `scripts/*` |
| mpv playback plugin | `emby-theater-electron/plugins/libmpv.js`, `plugins/mpvplayer/video.html|js`, `audio.html|js`, `strings/en-US.json`, `libmpv/x64/mpv-win32-x64.node` |
| Route table | `live-evidence/local-emby-web-4.10.3.0/routes.txt`, `routes-extract.txt`, `app.js`; `live-evidence/tv-emby-media/routes.txt` |
| Home sections | `live-evidence/local-emby-web-4.10.3.0/modules/home/home.js`, `home/hometab.js`, `modules/emby-apiclient/apiclient.js` (`getHomeScreenSections`, `getHomeScreenSectionItems`) |
| Settings | `modules/navdrawer/navdrawercontent.js` (`getAppSettingsMenuItems`, `getAdminMenuItems`, `getSettingsDrawerHtml`), `settings/*.js|html`, `modules/settingslist/settingslist.js` |
| Playback orchestration | `modules/common/playback/playbackmanager.js`, `modules/common/inputmanager.js`, `modules/input/keyboard.js`, `videoosd/*` |
| API | `modules/emby-apiclient/apiclient.js`, `connectionmanager.js`, `credentials.js`; official C# `src/Emby.ApiClient/Api/*.cs` |
| Existing launcher audit | `src/EmbyLauncher.Core/**`, `src/EmbyLauncher.App/**`, `tests/EmbyLauncher.Tests/Program.cs`, `Planned Features/*.md` |
