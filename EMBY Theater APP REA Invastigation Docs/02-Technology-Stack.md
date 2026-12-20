# 02 — Technology Stack

## 1. Reference application stack

### 1.1 Emby Theater Windows host (`emby-theater-windows`, commit 6087ca4) `[SRC-WIN]`

| Item | Value | Source |
| --- | --- | --- |
| Language / runtime | C#, .NET Framework **4.6.2** (`TargetFrameworkVersion v4.6.2`) | `Emby.Theater/Emby.Theater.csproj` |
| UI host | WinForms message loop only (`Application.Run(new AppContext(server))`); **no forms/controls in source** | `Program.cs`, `AppContext.cs` |
| Output | `WinExe`, assembly `Emby.Theater`, icon `Icon.ico`, manifest `app.manifest` | csproj |
| Projects | `Emby.Theater`, `Emby.Theater.RefreshRate` (C# console helper to set refresh rate; 6 KB `Program.cs`) | `Emby.Theater.sln` |
| Old-style project | `ToolsVersion="12.0"`, explicit `<Compile Include>` items, `packages.config` | csproj |
| NuGet references (via HintPath) | `MediaBrowser.Common 3.3.10`, `MediaBrowser.Model 3.3.10`, `ServiceStack.Text 4.5.14`, `SimpleInjector 4.0.11` | csproj |
| Bundled assemblies/libs | `SocketHttpListener.dll` (`ThirdParty/emby`), `SharpCompress.dll`, `Microsoft.Expression.Effects/Interactions` | csproj, `ThirdParty/` |
| HTTP server | `SocketHttpListener` prefix `http://localhost:8154/` | `TheaterServer.cs:35-46` |
| Update mechanism | `Mediabrowser.Updater.exe` + `Mediabrowser.InstallUtil.dll` in `Tools/Installation`; GitHub release asset names `emby-theater-x64.zip` / `emby-theater-x86.zip`; check repo `MediaBrowser/Emby.Theater.Windows` | `Program.cs`, `ApplicationUpdater.cs`, `ApplicationHost.cs:911-930` |
| Embedded Electron runtime | `Emby.Theater/x64/electron/electron.exe` (Electron **8.5.2**, per `x64/electron/version`) and `x86/electron` | repo contents |
| Embedded mpv runtime | `Emby.Theater/electronapp/libmpv/{ia32,x64}/mpv-1.dll` and `RefreshRate.exe`; `emby-theater-electron/libmpv/{ia32,x64}/mpv-win32-*.node` | repo contents |
| CEC | `ThirdParty/cec/cec-client.exe`, `cec-client.x64.exe`, `p8-usbcec-driver-installer.exe` | repo contents |
| Third-party binaries | `ThirdParty/7zip/7za.exe`, `ThirdParty/SharpCompress`, `ThirdParty/Expression` | repo contents |
| License file | `LICENSE.md` GPL-2.0 | repo root |

Note: `packages/` is not committed (`.gitignore`), so the solution cannot restore/build on a machine
without a Visual Studio/.NET Framework 4.6.2 developer setup. The `Emby.Theater.DirectShow` project
referenced by `.gitignore` (`Emby.Theater.DirectShow/FilterZips/{babgvant,madVR,xy-VSFilter,LAV,mpaudio,XySubFilter}.txt`)
is **not present in the clone**.

### 1.2 Emby Theater Electron shell (`emby-theater-electron`, commit db0f4c8 / tag 3.0.21) `[SRC-ELEC]`

| Item | Value | Source |
| --- | --- | --- |
| Package name/product | `emby-theater` / "Emby Theater" | `package.json` |
| Version | `3.0.21` | `package.json`, git tag |
| License declaration | package.json `"MIT"`; `LICENSE.md` is GPL-2.0 (inconsistent; recorded) | `package.json`, `LICENSE.md` |
| Runtime | Electron main process (CommonJS), Electron `^9.4.0` devDependency; no `electron` in `node_modules` clone | `package.json` |
| Node libraries | `detect-rpi ^1.4.0`, `is-linux ^1.0.1`, `is-windows ^1.0.2`, `long ^3.2.0`, `power-off ^1.1.2`, `sleep-mode ^1.1.0` | `package.json` |
| Build tool | `node-gyp ^6.1.0`; `libmpv/binding.gyp` and `libmpv/index.cc` (12.8 KB C++ binding) + prebuilt binaries `libmpv/{arm,arm64,ia32,x64}/mpv-*.node` | repo |
| Renderer libraries | none bundled except AMD modules (`apphost.js`, `shell.js`, `filesystem.js`, `fullscreenmanager.js`, plugin scripts) | repo |
| Remote UI | `https://tv.emby.media/index.html?autostart=false` hardcoded in `getAppBaseUrl()` | `main.js:490-503` |
| Local plugins | `plugins/libmpv.js` (~49 KB player plugin), `plugins/libmpv.css`, `plugins/mpvplayer/{video,audio}.{html,js}` + 20 locale JSON, `plugins/cec.js`, `plugins/cec/cec.{html,js}` | repo |
| Scripts auto-loaded | `scripts/appclose.js` (defines `window.AppCloseHelper.onClosing` → `playbackManager.onAppClose()`), `scripts/videohandler.js` (power-save on playbackstart/stop + `loaded` handshake), `scripts/windowsync.js` | repo / `main.js` `loadStartInfo` |
| CEC | `cec/cec.js` (spawns cec-client `-t r -d 15 -o EmbyTheater [-p <port>]`), `cec/command-map.js` (7.6 KB key code map) | repo |
| Server discovery | `serverdiscovery/serverdiscovery-native.js` (UDP 7359 broadcast `"who is EmbyServer?"`) + AMD wrapper | repo |
| Wake-on-LAN | `wakeonlan/wakeonlan-native.js` (UDP magic packet) + AMD wrapper | repo |
| Window persistence | `<userData>/windowstate.json` (`x,y,width,height,state`) | `main.js:810-845` |
| Native window handle | `window.PlayerWindowId` decimal string from `win.getNativeWindowHandle()` with endian swap using `long` | `main.js:265,905-924` |

### 1.3 Hosted Emby web frontend (Layer C) `[SRC-WEB]`

| Item | tv.emby.media (observed 2026-12-20) | Local server `/web` (observed 2026-12-20) |
| --- | --- | --- |
| App version (`data-appversion` / `manifest.json`) | `26.0.58` | `4.10.3.0` (same as local Emby Server) |
| HTML shell | `index.html` with import map of ~120 ES module names, `<body class="mainAnimatedPages skinBody">`, splash container, `apploader.js?v=26.0.58` | `index.html` analogous; `apploader.js?v=4.10.3.0` |
| Module loader | `apploader.js` loads `modules/alameda/alameda.js`, then `require.config({baseUrl})`, then `app.js`; uses `Promise`, `globalThis`, service worker registration, Cache API, optional ES module features, dynamic import wrappers | same `apploader.js` bytes (5,979 bytes) |
| App bundle | `app.js` 56,782 bytes minified (AMD route registration and bootstrap) | `app.js` 56,457 bytes |
| Routes (objects captured) | 82 (adds `/pluginview` vs 4.10.3.0) | 81 |
| Offline | `serviceworker.js`, caches `embyappinfo`, `sw-precache-v3-emby-https://tv.emby.media/` | same mechanism |
| Styling/UI toolkit | CSS classes `mainAnimatedPages`, `skinBody`, `skinHeader`, `focuscontainer`, `headerTop`; web components with `is=` (e.g., `emby-scroller`, `emby-button`, `emby-select`, `emby-toggle`, `emby-input`); Material Design icons (`material-icons` codepoints) | same |
| Settings storage | `appSettings` (localStorage per app), `userSettings` (server / display preferences), `usersettings/{userId}` API on server ≥ 4.9.0.23 | same |

The module paths are visible from the import map in `index.html` and from module dependency arrays
(e.g., `modules/common/playback/playbackmanager.js`, `modules/emby-apiclient/apiclient.js`,
`modules/videoosd/videoosd.js`, `modules/cardbuilder/cardbuilder.js`).

### 1.4 Official C# client repository (`Emby.ApiClients`, commit f8499bd) `[SRC-API]`

| Item | Value |
| --- | --- |
| Client version | `4.10.2.0` (`Clients/Emby.ApiClient/Version.txt`) |
| Target | `netstandard2.0`, SDK-style project |
| Dependencies | RestSharp 112.1.0, ServiceStack.Text.Core 6.11.0, System.Text.Json 8.0.5 |
| Generated surface | 70+ `*ServiceApi` classes in `Api/` and hundreds of DTOs in `Model/` |
| Other clients in repo | `Clients/Net.RestSharp/EmbyClient.Dotnet` (generated .NET RestSharp client) + example apps |
| Relationship to launcher | Launcher vendored `Clients/Emby.ApiClient/Emby.ApiClient` verbatim in `src/Emby.ApiClient` (same commit) |

## 2. Current Emby External Launcher stack (baseline for migration)

| Project | Technology | Notes |
| --- | --- | --- |
| `src/EmbyLauncher.App` | WPF, `net8.0-windows`, procedural code + XAML views, custom `ObservableObject`/`RelayCommand` (no MVVM framework) | 9 cached page views plus player views; `Themes/DarkTheme.xaml`, `LightTheme.xaml`, `Shared.xaml` resources |
| `src/EmbyLauncher.Core` | `net8.0` class library | `ConnectionManager`, `EmbyApiClient`, `SettingsManager`, `ImageCache`, `PlaybackManager`, `PlaybackSessionManager`, `MediaSourceResolver`, `MediaResolver`, `WebSocketManager`, `ServerAdministrationService`, `Players/*`, `AppLogger`, `CopyPayload` |
| `src/Emby.ApiClient` | `netstandard2.0`, vendored official client 4.10.2.0 | do not edit generated code |
| `tests/EmbyLauncher.Tests` | STA console host, `net8.0-windows` | 119–125 checks per `Progess.md` (not re-run in this task; read-only research) |
| Media engine | `LibVLCSharp 3.10.2`, `LibVLCSharp.WPF 3.10.2`, `VideoLAN.LibVLC.Windows 3.0.24` | `LibVlcEngine`, `PlaybackEngineRouter`, `AppPlaybackFacade` |
| Persistence | `%APPDATA%\Emby External Launcher\settings.json` + DPAPI `secrets.dat` | per README / `SettingsManager` |
| Logging | `artifacts\debug\logs\launcher.log` (redacted) | `AppLogger` |

## 3. Research environment used

| Component | Observed |
| --- | --- |
| OS | Windows (win32) |
| .NET | `dotnet --version` = `10.0.404`; no `msbuild` on PATH; no `vswhere.exe` |
| Node.js | `v26.13.1` (only used for DevTools Protocol helper scripts) |
| Local Emby Server | `4.10.3.0`, reachable at `http://localhost:8096` |
| Legacy build feasibility | Windows solution: **not buildable here** (missing MSBuild/.NET Framework 4.6.2 targeting pack and `packages/`); Electron repo standalone: **not runnable** (no `node_modules/electron`); combined runtime using the Windows-bundled Electron 8.5.2: **launched**, see `live-evidence/runtime-test-2026-12-20/README.md` |

## 4. Dependency and licensing notes for migration

- Do not add Electron/Node to Emby External Launcher; the launcher's WPF/.NET/LibVLC stack already
  covers the functionality. The reference UI is delivered by a remote web app and cannot be
  vendored without a major licensing and security review.
- `emby-theater-windows` and `emby-theater-electron` are GPL-2.0 (`LICENSE.md`); if any code is
  adapted later, document origin and GPL obligations (the current project's distribution/licence
  model must be checked). Prefer clean-room implementation from these behavioral specs.
- `Emby.ApiClients` is already used through the vendored client; continue using generated
  `*ServiceApi` methods and the documented raw endpoints only where the snapshot lacks support.
- Emby web frontend files in `live-evidence/` are read-only research artifacts of Emby's
  proprietary/web code; do not ship or copy them.
