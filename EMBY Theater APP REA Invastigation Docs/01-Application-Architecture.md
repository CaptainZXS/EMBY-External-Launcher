# 01 — Application Architecture

Evidence tags: `[SRC-WIN]`, `[SRC-ELEC]`, `[SRC-WEB]`, `[RUNTIME]`, `[INFERRED]`.

## 1. The system is three coupled layers in three different codebases

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ LAYER A — Emby.Theater (WinForms process host, .NET Framework 4.6.2)         │
│ repo: emby-theater-windows (GPL-2.0)                                         │
│  Program.Main → ApplicationHost.Init → ElectronApp (starts electron.exe)     │
│  → TheaterServer (HttpListener on http://localhost:8154/)                    │
│  → AppContext (WinForms message loop, no Forms/controls of its own)          │
│  Owns: paths, logging, config, task scheduling, update check, autorun,       │
│        device id, startup CEC driver prompt, local bridge :8154              │
└───────────────┬──────────────────────────────────────────────────────────────┘
                │ Process.Start(electron.exe "electronapp" "data\electron" "cec-client" "mpv.exe")
                ▼
┌──────────────────────────────────────────────────────────────────────────────┐
│ LAYER B — Emby Theater Electron shell (main + preload-less renderer helpers) │
│ repo: emby-theater-electron (GPL-2.0; package.json says MIT)                 │
│  main.js: BrowserWindow (transparent, frameless, 1280x720 default),          │
│   registers custom protocols, loads https://tv.emby.media/index.html,        │
│   persists window bounds to userData/windowstate.json, injects                │
│   appStartInfo { paths, name, version, deviceName, deviceId, plugins, scripts},│
│   handles app-command / CEC → inputmanager triggers, spawns child processes  │
│   and mpv plugins.                                                            │
│  apphost.js / shell.js / filesystem.js / fullscreenmanager.js expose the      │
│   bridge as AMD modules expected by the hosted web app.                       │
│  plugins/: libmpv player (libmpv.js), mpvplayer settings pages, cec settings. │
└───────────────┬──────────────────────────────────────────────────────────────┘
                │ BrowserWindow.loadURL(https://tv.emby.media/index.html?autostart=false)
                ▼
┌──────────────────────────────────────────────────────────────────────────────┐
│ LAYER C — Hosted Emby web client (the actual UI, pages, routing, API client) │
│ source: served by tv.emby.media (observed v26.0.58) / Emby Server /web       │
│         (local server serves v4.10.3.0). NOT in either git repository.       │
│  apploader → alameda(AMD) + app.js route registration → app host             │
│  modules/: home, list, item, videoosd, music, search, settings, dashboard,   │
│  emby-apiclient (REST+WebSocket), playbackmanager, cardbuilder, skinmanager,  │
│  emby-elements web components, etc.                                          │
└───────────────┬──────────────────────────────────────────────────────────────┘
                │ Emby REST API + WebSocket (/embywebsocket)
                ▼
        Emby Server (observed locally 4.10.3.0; any server the user connects to)
```

Ownership of each feature area:

| Feature area | Owner | Evidence |
| --- | --- | --- |
| Window creation, frameless/transparent presentation, window state, minimize/restore/fullscreen mapping | Electron `main.js`, `apphost.js`, `fullscreenmanager.js` | `[SRC-ELEC]` |
| Opening external URLs, sleep/shutdown/restart/exit, child processes, CEC, power-save blocking | Electron `main.js` (`electronapphost://` cases, `child_process`, `powerSaveBlocker`) | `[SRC-ELEC]` |
| Native file-existence check | `electronfs://fileexists`, `electronfs://directoryexists` in `main.js` / `filesystem.js`; also legacy `:8154/fileexists` / `:8154/directoryexists` in `TheaterServer.cs` | `[SRC-WIN]` `[SRC-ELEC]` |
| LAN server discovery | `serverdiscovery-native.js` sends `"who is EmbyServer?"` by UDP broadcast to port 7359 (`electronserverdiscovery://findservers?timeout=`) | `[SRC-ELEC]` |
| Wake-on-LAN | `wakeonlan-native.js` magic packet (`electronwakeonlan://wakeserver?...`) | `[SRC-ELEC]` |
| Refresh-rate switching helper | `libmpv/<arch>/RefreshRate.exe` via `electronrefreshrate://` (`list_possible`, `current`, `change`) | `[SRC-ELEC]` |
| HDMI-CEC remote control | `cec/cec.js` spawns `cec-client`, parses key events, emits `receive-cmd` → `inputmanager.trigger(cmd)` | `[SRC-ELEC]` |
| Playback engine in Electron | libmpv plugin (`plugins/libmpv.js` + `libmpv.js` native binding / `mpv-win32-<arch>.node` + `mpv-1.dll`) | `[SRC-ELEC]` |
| Playback settings UI (video/audio mpv options) | `plugins/mpvplayer/video.html|js`, `audio.html|js`, strings | `[SRC-ELEC]` |
| Playback engine claim for Windows repo (DirectShow/MadVR) | only README text, `.gitignore` paths, and one log filter string; no implementation in clone | `[SRC-WIN]` `[UNVERIFIED]` |
| Autorun-at-startup command handling | `TheaterServer.cs` (`runatstartup-true/false`) toggles `BaseApplicationConfiguration.RunAtStartup`; note: Alternate path Electron `apphost.js` lists `runatstartup` feature but `main.js` has no corresponding protocol case | `[SRC-WIN]` `[SRC-ELEC]` |
| Self-update download/check | `ApplicationHost` (`CheckForApplicationUpdate` against GitHub `MediaBrowser/Emby.Theater.Windows`, package `emby-theater-x64.zip` / `emby-theater-x86.zip`), `SystemUpdateTask` (startup + every 12 h), `ApplicationUpdater` + `Mediabrowser.Updater.exe` | `[SRC-WIN]` |
| Device ID | WinForms `App/DeviceId.cs` stores GUID in `<data>/device.txt`; Electron `main.js` reports `deviceId = os.hostname()` in `appStartInfo` | `[SRC-WIN]` `[SRC-ELEC]` |
| Logging | WinForms `SimpleLogManager`/Logger (`theater-*.log` under data logs dir), unhandled exception writer; Electron console writes to stdout/stderr | `[SRC-WIN]` `[SRC-ELEC]` |
| All pages, routing, navigation, home, libraries, details, search, settings, playback orchestration, API calls | Hosted web client (Layer C) | `[SRC-WEB]` |
| Server administration pages | Hosted web client's admin routes + server REST APIs | `[SRC-WEB]` |

## 2. Windows host startup sequence (`[SRC-WIN]`)

Source: `Emby.Theater/Program.cs`, `App/ApplicationHost.cs`, `App/ElectronApp.cs`, `TheaterServer.cs`,
`AppContext.cs`, `AppBase/BaseApplicationPaths.cs`.

1. `Program.Main()` (STAThread) sets `ApplicationPath` to entry assembly location; builds
   `EnvironmentInfo`; computes program-data path from `App.config` appSettings `ProgramDataPath`,
   replacing `%ApplicationData%` with `Environment.SpecialFolder.ApplicationData`
   (`Program.cs:465-494`). If config path is relative it is combined with the assembly folder.
2. Creates `SimpleLogManager(logDir, "theater")`, logger `"Main"`, logs application path and
   environment info (`Program.cs:67-77`).
3. Acquires global mutex `Global\{EmbyTheater}` for single-instance (5 s wait; exits with log
   message if held) (`Program.cs:84-113`).
4. `PerformUpdateIfNeeded` checks `<TempUpdatePath>/emby-theater.zip`; if present copies
   updater to temp and launches `Mediabrowser.Updater.exe` with `product="emby.theater"`,
   archive/version/installpath/startpath/systempath args, then exits (`Program.cs:217-241`,
   `App/ApplicationUpdater.cs`).
5. `RunApplication` builds `ApplicationPaths`, `ManagedFileSystem`, `NetworkManager`, then
   `ApplicationHost`, calls `appHost.Init(progress)`:
   - registers configuration, JSON serializer (`ServiceStack`), `HttpClientManager`, network,
     task manager, socket factory, installation manager, zip client (`ApplicationHost.cs:549-654`);
   - `SystemEvents`, `XmlSerializer`, `ConfigurationManager` with type
     `BaseApplicationConfiguration` (`Configuration/ConfigurationManager.cs`);
   - `DiscoverTypes()` scans `MediaBrowser.Model`, `MediaBrowser.Common`, and `Emby.Theater`.
6. Starts `ElectronApp` (`Program.cs:177`), whose constructor calls `StartProcess()`:
   - `electron.exe` located at `<app dir>/<x64|x86>/electron/electron.exe` on 64-bit OS
     (determined by `Environment.Is64BitOperatingSystem`; architecture string `x64`/`x86`,
     `ElectronApp.cs:40-75`);
   - arguments: `"<app dir>/electronapp" "<data path>/electron" "<app dir>/cec/cec-client[.x64].exe" "<app dir>/<arch>/mpv/mpv.exe"`
     (`ElectronApp.cs:54-71`); note: `mpv.exe` path is passed but the bundled runtime listing
     only showed `electronapp/libmpv/*` DLLs; the `mpvExePath` value is not referenced by
     `emby-theater-electron/main.js` `parseCommandLine`, which reads only the first two args
     (userData path, cec exe path) on Windows.
   - subscribes `process.Exited → Program.Exit()`.
   - `ElectronApp.Dispose` tries `POST http://127.0.0.1:8024/exit` then `WaitForExit(1000)`
     then `Kill()` (`ElectronApp.cs:107-164`). **The Electron `main.js` clone contains no
     `:8024` HTTP listener**, so the `/exit` POST cannot close it; the kill fallback is the
     effective path (`[SRC-ELEC]` verified by grep, `[SRC-WIN]` call site).
7. `InstallCecDriver` prompts (MessageBox OK/Cancel) to run `ThirdParty/cec/p8-usbcec-driver-installer.exe`
   silent install, and installs VC runtime redistributables from GitHub `Emby.Resources` if
   needed (`Program.cs:243-463`).
8. `using (new TheaterServer(...))` starts `HttpListener` prefix `http://localhost:8154/`
   (`TheaterServer.cs:32-51`), then `appHost.RunStartupTasks()` (adds scheduled tasks, configures
   autorun, logs "Core startup complete") and `Application.Run(new AppContext(server))`.
   `AppContext` starts the server and holds it; there are **no WinForms windows/controls**.
9. `TheaterServer` only handles (GET/POST-agnostic, by path):
   - `runatstartup-true` / `runatstartup-false` — sets `BaseApplicationConfiguration.RunAtStartup`
     and saves; no response body written;
   - `fileexists` — reads request body as path, responds `true`/`false`;
   - `directoryexists` — same for directories.
   Other paths are logged and closed with empty response. `directshowplayer/refresh` is
   excluded from request logging (`TheaterServer.cs:77`).

On shutdown, `ApplicationHost.Dispose` disposes registered singleton disposables; the Electron
process exit triggers `Program.Exit()` → `Application.Exit()`.

## 3. Electron shell startup (`[SRC-ELEC]`)

Source: `emby-theater-electron/main.js` (1045 lines), `apphost.js`, `shell.js`.

1. `main.js` is an IIFE. Requires `electron`, `app`, `BrowserWindow`, `powerSaveBlocker`,
   `nativeImage`.
2. `parseCommandLine()` (lines 847-875): on Windows first arg after process args is
   **`userDataPath`**, second is **`cecExePath`** (default `cec-client`). If userDataPath given,
   `app.setPath('userData', userDataPath)`.
3. `setCommandLineSwitches()` (752-774) appends Chromium switches:
   - `ignore-gpu-blacklist`
   - `register-pepper-plugins` = `<__dirname>/libmpv/<arch>/mpv-<platform>-<arch>.node;application/x-mpvjs`
   - `no-sandbox`
   - `disable-features` = `OutOfBlinkCors` and (separately) `BlockInsecurePrivateNetworkRequests`
   - `no-sandbox` and `webSecurity:false`, `plugins:true`, `webgl:false`, `allowRunningInsecureContent:true`,
     `allowDisplayingInsecureContent:true`, `nodeIntegration:false`, `nodeIntegrationInWorker:false`,
     `sandbox:false`, `enableRemoteModule:false`, `devTools:false` in `webPreferences`
     (`main.js:956-987`). Only one `disable-features` switch value may win if Chromium de-dupes
     switches — recorded as a risk, not verified.
4. On `app.ready`:
   - reads `userData/windowstate.json` for previous x/y/width/height; fullscreen on Raspberry Pi
     (`detect-rpi`) else saved state; creates `BrowserWindow` with defaults 1280×720, min 720×480,
     transparent true, frame false, title "Emby Theater", backgroundColor `#00000000`, center,
     show false (`main.js:942-1000`);
   - `loadStartInfo()` (506-558) builds `appStartInfo`:
     `paths.apphost/shell/wakeonlan/serverdiscovery/filesystem` (`electronfile://...`),
     `paths.fullscreenmanager` (`file://.../fullscreenmanager.js`), `name` (`app.name`), `version`,
     `deviceName: os.hostname()`, `deviceId: os.hostname()`, `plugins: file://.../plugins/*.js`,
     `scripts: file://.../scripts/*`.
   - `dom-ready` → `setStartInfo()` injects:
     `function startWhenReady(){ if (self.Emby && self.Emby.App) { self.appStartInfo = {...};
     Emby.App.start(appStartInfo); } else setTimeout(startWhenReady, 50); }`
     (`main.js:560-565`); this is the handshake with the hosted frontend.
   - registers protocols (`addPathIntercepts`, `registerAppHost`, `registerFileSystem`,
     `registerServerdiscovery`, `registerWakeOnLan`, `registerFreshRate`, `registerCec`,
     `registerFile`); registers `move`, `app-command`, `close`, `minimize`, `maximize`,
     `enter-full-screen`, `leave-full-screen`, `restore`, `unmaximize`, `show` events;
     `loadURL('https://tv.emby.media/index.html?autostart=false')`; calls `show()`.
5. Window state changes (`onWindowStateChanged`) execute JS in the page:
   `document.windowState = state; document.dispatchEvent(new CustomEvent('windowstatechanged', { detail:{windowState: state} }))`.
   `Maximized` is mapped to `Fullscreen` in `setWindowState` (lines 48-84);
   `fullscreenmanager.js` maps `requestFullscreen` → `apphost.setWindowState('Maximized')`,
   `exitFullscreen` → `Normal`, and listens to `windowstatechanged`.
6. On close (`onWindowClose`, lines 825-845) it writes current bounds/state to
   `userData/windowstate.json` (unless fullscreen, where previous bounds are used) and kills
   the CEC child process.
7. Media/page hardware keys arrive via Chromium `app-command` and are translated to frontend
   input-manager commands: `browser-backward→back`, `browser-forward→forward`,
   `browser-stop→stop`, `browser-search/find→search`, `browser-favorites→favorites`,
   `browser-home→home`, `browser-refresh→refresh`, `volume-mute→togglemute`,
   `volume-down→volumedown`, `volume-up→volumeup`, `media-nexttrack→next`,
   `media-previoustrack→previous`, `media-stop→stop`, `media-play→play`, `media-pause→pause`,
   `media-fast-forward→fastforward`, `media-rewind→rewind`, `media-play-pause→playpause`,
   `media-channel-up/down→channelup/channeldown`, `menu→menu`, `info→info`, `record→record`
   (`main.js:587-750`). It runs `require(['inputmanager'], function(im){ im.trigger(cmd); })`.
8. A new-window request opens the URL externally (`shell.openExternal(url)`), never in-app
   (`main.js:1008-1011`).

## 4. Electron ↔ web frontend bridge (`[SRC-ELEC]` `[SRC-WEB]`)

| Bridge API | Transport | Handler |
| --- | --- | --- |
| `shell.exec(options)` | `electronapphost://shellstart?path=...&arguments=a|||b...` (`shell.js`) | `main.js` `startProcess` → `child_process.execFile`; returns PID in callback; `shell.js` hooks `window.onChildProcessClosed` injected by main (`sendJavascript('onChildProcessClosed(...)')`) |
| `shell.close(id)` | `electronapphost://shellclose?id=` | `processes[id].kill()` |
| `shell.openUrl(url)` | `electronapphost://openurl?url=` | `electron.shell.openExternal` |
| apphost `exit`,`sleep`,`shutdown` | `electronapphost://exit|sleep|shutdown` | `app.quit`/closing window; `power-off` npm; `sleep-mode` npm. `restart` is empty in `main.js` while `apphost.js` exposes it |
| apphost `windowstate-*` | `electronapphost://windowstate-Normal|Maximized|Minimized|Fullscreen` | `setWindowState` |
| power management `video-on/off`, `audio-on/off` | `electronapphost://...` | `powerSaveBlocker.start('prevent-display-sleep')` / `'prevent-app-suspension'` then stop |
| app loaded handshake | `electronapphost://loaded` | `mainWindow.focus(); hasAppLoaded=true; onLoaded()` injects `window.PlayerWindowId` (native window handle as decimal) and `window.platform` |
| file existence | `electronfs://fileexists?path=...` (POST) | `fs.access`; responds `"true"`/`"false"` strings |
| server discovery | `electronserverdiscovery://findservers?timeout=N` | UDP broadcast port 7359; collects JSON server objects, adds `EndpointAddress` from UDP source; responds JSON array after timeout |
| Wake-on-LAN | `electronwakeonlan://wakeserver?macaddress=...&address=...&port=...` | magic packet via UDP (`createMagicPacket`: 6×FF + 16×MAC) |
| refresh rate | `electronrefreshrate://list_possible|current|change?rate` | spawns `libmpv/<arch>/RefreshRate.exe ... \\.\DISPLAY1` |
| CEC control | `electroncec://start?hdmiport=...` | `initCec` spawns cec-client; CEC key codes mapped via `cec/command-map.js` to `inputmanager.trigger(cmd)` |
| custom file protocol | `electronfile://...` | maps to `__dirname/<path>` (without query) |
| frontend `apphost` module | AMD `apphost.js` | `supports()` matrix of ~48 feature flags (`windowstate`, `exit`, `runatstartup`, `filedownload`, `externallinks`, `externalappinfo`, `sleep`, `shutdown`, `sharing`, `voiceinput`, `sync`, `youtube`, `connectsignup`, `soundeffects`, `displaymode`, `plugins`, `skins`, `exitmenu`, `htmlaudioautoplay`, `htmlvideoautoplay`, `fullscreenchange`, `displayableversion`, `externallinkdisplay`, `externalpremium`, `remotecontrol`, `multiserver`, `remoteaudio`, `remotevideo`, `screensaver`, `targetblank`, `otherapppromotions`, `fileinput`, `nativeblurayplayback`, `nativedvdplayback`, `subtitleappearancesettings`, `displaylanguage`, `keyboardsettings`, `serversetup`) and `getKeyOptions()` keymaps (`back: [8, 27]`). Note many advertised flags have no matching handler in `main.js` — they describe capabilities the hosted frontend may check, not guaranteed features. |
| fullscreen manager | `fullscreenmanager.js` AMD module | bridges fullscreenchange events to host events; uses `appHost.setWindowState` |

**Legacy Windows HTTP bridge (port 8154)**: Does the Electron `main.js` call it? No reference to
`8154` or `runatstartup` was found in the Electron repo (`[SRC-ELEC]` grep). The hosted frontend
may call it only in older builds or the Windows app may be for install-time/bridge; treat it as
a separate legacy endpoint (`TheaterServer.cs`). No current web frontend module inspected calls
`localhost:8154`.

## 5. How the Windows repo relates to the Electron repo at runtime

`README.md` of `emby-theater-windows` says: *"This contains the Windows Forms based shell for the
Windows version of Emby Theater. This repository assumes you have the Emby.Theater.Electron
repository running side by side."* `[OFFICIAL]`

However, the build/installer that merges the two repos is not in either clone (the Windows repo
contains only a partial `Emby.Theater/electronapp/` payload: `filesystem.js`, `libmpv/*`,
`scripts/windowsync.js`). The `.csproj` compiles only the C# host, and `ElectronApp.cs` expects
the assembled `electronapp` folder at runtime. During this research, launching required copying
the Electron repo files into the Windows host's `electronapp` directory. `[INFERRED]`

## 6. Existing Emby External Launcher (for contrast)

The current launcher is a single WPF `.NET 8` application (`src/EmbyLauncher.App` +
`src/EmbyLauncher.Core` + vendored `Emby.ApiClient`) that never uses Electron or a remote web
UI. Its equivalent of the Theater layers are:

| Reference layer | Current launcher equivalent |
| --- | --- |
| Host + shell process management | `App.xaml.cs` (composition root), `MainWindow.xaml(.cs)`, `Services/ClipboardService`, `ShortcutService` |
| Electron host bridges | In-process .NET services: `ConnectionManager`, `EmbyApiClient`, `ImageCache`, `SettingsManager`, `PlaybackManager`, `WebSocketManager`, `ServerAdministrationService` |
| Hosted web pages | Cached WPF views (`DashboardView`, `LibraryView`, `DetailsView`, `SearchView`, `SettingsView`, `SetupView`, `ServerView`, `PlayersView`, `DiagnosticsView`, `VideoPlayerView`, `AudioPlayerView`, `MiniPlayerView`) selected by `MainViewModel.Navigate(AppPage)` |
| mpv/libmpv playback plugin | `App/Services/Internal/LibVlcEngine.cs` (LibVLCSharp 3.10.2 + LibVLC 3.0.24) routed by `PlaybackEngineRouter`/`AppPlaybackFacade` |
| External player integration | `Players/*` (MPC-HC, VLC, mpv IPC, custom) + `MediaResolver` (not present in reference Clone; reference relies on libmpv or claimed DirectShow) |

See `10-Current-App-Migration-Strategy.md` and `Migration/*` for implications.

## 7. Architectural risks observed (do not copy)

| Risk in reference | Evidence | Guidance for launcher |
| --- | --- | --- |
| `webSecurity:false`, `allowRunningInsecureContent:true`, `allowDisplayingInsecureContent:true`, `no-sandbox`, remote code loaded from the internet | `main.js:752-774`, `970-984` | Do not add a web view with these settings; keep native WPF/.NET |
| Remote frontend version drifts from bundled runtime | runtime: Electron 8.5.2 vs hosted 26.0.58; service-worker stall | Never depend on a live remote app bundle for core UI |
| Tokens/API keys exposed in plain HTTP URLs for media (`api_key=`) | web client behavior; launcher `MediaSourceResolver.WithToken` | Keep tokens out of logs/clipboard; existing redaction rules still apply |
| Shell uses hostname as persistent deviceId | `main.js` `appStartInfo.deviceId = os.hostname()` | Launcher already has per-profile `DeviceId`; keep stable unique random ID |
| Exit handshake mismatch (`:8024` vs no server) | `ElectronApp.cs:122`; no :8024 in `main.js` | Do not implement process control via unverified HTTP ports |
| Two `disable-features` switches; ambiguous precedence | `main.js:759,761` | Not applicable to WPF; note only |
