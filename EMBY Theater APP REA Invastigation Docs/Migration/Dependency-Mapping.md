# Migration — Dependency Mapping

Mapping of reference technologies/capabilities to the current launcher's stack and to what the
migration actually needs. Sources: `src/*/*.csproj`, `README.md`, `Progess.md`,
`01-Application-Architecture.md`, `02-Technology-Stack.md`, `07-Media-Playback-Architecture.md`.

## 1. Project-level mapping

| Reference component (tech) | Current launcher equivalent | Migration decision |
| --- | --- | --- |
| `Emby.Theater` WinForms host (.NET Framework 4.6.2) | `EmbyLauncher.App` WPF (`net8.0-windows`) + `EmbyLauncher.Core` (`net8.0-windows`) | Keep WPF; no WinForms host needed. (Note: `README.md`/`Planned Implementation.md` say Core targets `net8.0`; the csproj actually targets `net8.0-windows` — documentation correction only when permitted.) |
| `Emby.Theater.RefreshRate` helper | None | Out of scope (monitor-dependent) |
| Electron shell + bundled Electron 8.5.2 | None (single WPF process) | Do not adopt; reference UI is remote and fragile (runtime SW stall) |
| Hosted Emby web frontend (Alameda AMD, web components, CSS themes) | WPF views + XAML themes + view models | Reimplement behavior natively; never embed/copy web code/assets |
| `emby-apiclient` JS (REST + WebSocket) | Official `Emby.ApiClient` 4.10.2.0 vendored + `EmbyApiClient`/`WebSocketManager` adapters in Core | Keep official client; add only documented raw endpoints for generated-client gaps |
| `Emby.ApiClients` official C# repo (commit f8499bd, v4.10.2.0) | `src/Emby.ApiClient` (same commit, verbatim) | Keep vendored; do not edit generated code; update only with documented upstream sync |
| libmpv plugin (`plugins/libmpv.js`, `libmpv/*.node`, `mpv-1.dll`) | `LibVLCSharp 3.10.2`, `LibVLCSharp.WPF 3.10.2`, `VideoLAN.LibVLC.Windows 3.0.24` (`App/Services/Internal/LibVlcEngine.cs`) | Keep LibVLC; map only capabilities LibVLC supports/verifies (no mpv vo/hwdec/video-sync settings) |
| Electron mpv audio/video settings (`mpv-*` appSettings) | `PlaybackPreferences`/`SubtitlePreferences`/`PerformanceSettings` (subset) | Do not replicate mpv-specific knobs; implement user-relevant playback/subtitle/quality prefs |
| External players (not in reference) | `Core/Players/*` (MPC-HC web, VLC HTTP, mpv JSON IPC, custom) + `MediaResolver` | Keep as opt-in launcher feature; fix documented gaps as low priority; do not remove |
| WinForms `HttpClientManager`, `SimpleLogManager`, scheduler, aggregator/`SimpleInjector` | .NET `HttpClient` (via official client/RestSharp), `AppLogger`, no scheduler needed | No port; use existing |
| WinForms CEC/driver/VC runtime installers | None | Out of scope |
| Server discovery native Node UDP (`dgram`) + WO 7359 | .NET `System.Net.Sockets.UdpClient` (built-in) | Implement `ServerDiscoveryService` in Core (no new package) |
| Wake-on-LAN native Node magic packet | .NET `UdpClient` (built-in), optional | Defer; low priority |
| Electron custom protocols (`electronapphost://`, etc.) | N/A (in-process .NET services) | Not applicable |
| Electron window-state persistence (`windowstate.json`) | New `WindowSettings` in `settings.json` (not implemented yet) | Add in Phase 0 |
| WinForms device id (`device.txt` GUID) | `ServerProfile.DeviceId` (`"E2EL-"+MachineName` default) | Keep per-profile device id; optionally generate random GUID per profile for privacy |
| Web storage `servercredentials3` (plaintext tokens) | `SettingsManager`: `settings.json` non-secret + DPAPI `secrets.dat` | Keep DPAPI model; improve atomicity/redaction |
| Web service worker cache | None; explicit `ImageCache` only | No implicit offline cache; future explicit user-managed cache only |

## 2. Package/dependency status

| Package / API | Version | Where | Needed for migration? |
| --- | --- | --- | --- |
| Emby official client (project reference) | 4.10.2.0 (`netstandard2.0`) | `src/Emby.ApiClient` | Already present (RestSharp 112.1.0, ServiceStack.Text.Core 6.11.0, System.Text.Json 8.0.5 transitively) |
| `LibVLCSharp` | 3.10.2 | App csproj | Already present |
| `LibVLCSharp.WPF` | 3.10.2 | App csproj | Already present |
| `VideoLAN.LibVLC.Windows` | 3.0.24 | App csproj | Already present |
| `System.Security.Cryptography.ProtectedData` | 8.0.0 | Core + App csproj | Already present (DPAPI) |
| `System.Net.Sockets.UdpClient` / `System.Net.Http` | .NET 8 BCL | — | No new package for discovery/background probes |
| Notification/tray (`System.Windows.Forms.NotifyIcon` or custom) | BCL/WPF interop | — | Only if `DesktopNotifications`/tray is implemented; avoid WinForms dependency unless justified (WPF tray options need package or WinForms `UseWindowsForms`) |
| Toast notifications (Windows App SDK/CommunityToolkit) | not present | — | Not required; skip unless product adds tray/desktop notifications |
| Dialog service | none | App project | Pure WPF windows; no new package |
| Virtualization/lazy loading | WPF built-in | — | No new package |
| Windows media keys (`WM_APPCOMMAND`) | P/Invoke `user32` | — | Optional; no package |

**No new NuGet packages are required for Phases 0–8 as specified.** Any addition (e.g., tray
icon library) must be justified, licence-checked, and recorded in `Progess.md`.

## 3. Reference-only items explicitly not to port

| Reference item | Reason |
| --- | --- |
| GPL-2.0 reference source code (Windows/Electron) | Research reference only; any reuse needs licence review; prefer clean-room implementation from these specs |
| Emby web frontend JavaScript/CSS/assets/logos/icons | Emby proprietary/branded content; not copied |
| Electron/Chromium runtime | Unnecessary and security-risky |
| Node native `mpv` addon (`libmpv/index.cc`, `mpv-win32-*.node`, `mpv-1.dll`) | LibVLC replaces it |
| CEC driver (`p8-usbcec-driver-installer.exe`, `cec-client.exe`), `7za.exe`, third-party DLLs | Not needed |
| Emby Connect / server admin endpoints not in official snapshot | Deferred unless verified |

## 4. Docs/source references for dependencies

- `src/EmbyLauncher.App/EmbyLauncher.App.csproj` — WPF, packages listed above.
- `src/EmbyLauncher.Core/EmbyLauncher.Core.csproj` — `net8.0-windows`, DPAPI package, project
  reference to `src/Emby.ApiClient`.
- `src/Emby.ApiClient/Emby.ApiClient.csproj` — `netstandard2.0`, RestSharp/ServiceStack/System.Text.Json.
- `src/Emby.ApiClient/OFFICIAL_SOURCE.md` — official source path/branch/commit/version.
- `E:...` no; clone evidence: `EMBY Theater GIT Clonned/Emby.ApiClients/Clients/Emby.ApiClient/Version.txt`
  (`4.10.2.0 Release`), commit `f8499bd`.
