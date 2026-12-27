# Integrated Server UI — Investigation Report & Implementation Plan

## Investigation

### Desktop (`EMBY-External-Launcher`)
- **Startup & shell:** `App.OnStartup` resolves `StorageLocation`, creates `SettingsManager`, `ConnectionManager`, `App.Server` (`ServerManager`), registers singleton views in `App.Views` and creates `MainViewModel`; `MainWindow.xaml` hosts one `<ContentControl Content="{Binding CurrentView}"/>`.
- **Navigation:** `AppPage` enum + `MainViewModel.Navigate(AppPage)` with history stack, `GetView<T>()` from `App.Views`, 180 ms opacity fade when `Display.AnimationsEnabled`. `SetupView` is a `UserControl` whose `SetupStep` drives StackPanel visibility plus `AnimateStepChange()` (CubicEase fade).
- **Theme:** `Themes/DarkTheme.xaml`, `LightTheme.xaml`, `GlassTheme.xaml`, `Views/Shared.xaml`; key resources `WindowBrush`, `CardBrush`, `CardHoverBrush`, `ElevatedBrush`, `BorderBrushKey`, `TextBrush`, `MutedBrush`, `AccentBrush`, `EmbyGreenBrush`, `SuccessSoftBrush`, `ErrorBrush`, `PrimaryButton`, `GhostButton`, `WizardInputTextBox`, `ChoiceCardButton`, `WizardEyebrow`/`WizardTitle`/`WizardDescription`/`WizardCard`.
- **Why a separate window opened:** `SetupViewModel.CreateNewServer()` constructed `EmbyLauncher.Server.Ui.ServerCreationWindow` (a WPF `Window`) and called `ShowDialog()`, bypassing `MainViewModel` navigation and the app theme. Two runtime XAML defects were also found and fixed earlier (`PasswordField` Style BasedOn TextBox, and TwoWay MultiBinding to read-only VM properties), but the separate-window behavior itself remained wrong.
- **Engine (independent):** `server/ServerManager.cs` owns `<data root>/server/server.json`, `server.db`, `artwork/`; `StandaloneServerHost` runs an HTTP/1.1 listener (`TcpListener`) with `/api/v1` + browser UI + Emby-compatible adapter; `LibraryScanner`, `MediaProbeService` (ffprobe), `ArtworkGenerator` (ffmpeg @ 65%, <=50 KB). `Start()` is idempotent, `Stop()` closes the listener, `App.OnExit` disposes it.

### Android (`EMBY-External-Launcher Android`)
- **Navigation:** `LauncherActivity.kt` `LauncherRoot` mounts `LauncherScaffold` (ModalNavigationDrawer + EmbyTopBar + `NavHost` with `Routes` from `NavCustomizationRules`) when a session is active, and full-screen connection overlays (`AuthScreen`, `ConnectionProgressScreen`, `OfflineScreen`) otherwise.
- **Theme:** `ui/theme/DesignEngine.kt` (`EmbyDesign`) and `ui/design/EmbyComponents.kt` (`EmbyPrimaryButton`, `EmbySecondaryButton`, `GlassSurface`, `EmbyTopBar`).
- **Current server UI:** `AuthScreen` holds a local `showServerSetup` flag that swaps its body for `server/ui/ServerSetupScreen.kt`; no Navigation Compose route/back-stack integration and no dashboard.
- **Engine (independent):** `ServerForegroundService` (`foregroundServiceType="dataSync"`) started from `EmbyLauncherApp.onCreate` when `server.json` is initialized; `ServerManager.get(context)` hosts `ServerSocket` HTTP/1.1, SQLite DB, SAF `SafFolderStore`, `MediaMetadataRetriever`/`MediaExtractor` probe, artwork and streamer.

## Architecture decision
**Engine and UI are strictly separated:** all server execution, API, DB, scanning, metadata, artwork and streaming remain in each project's `server/` folder. Integrated setup/management UI lives in each app's normal UI layer (`src/EmbyLauncher.App/Views` + `ViewModels`; Android `ui/` + `server/ui/` composables mounted in `LauncherActivity`), communicating with the engine through `ServerManager` / `/api/v1`.

## Implementation
1. Windows: remove the separate `ServerCreationWindow` and WPF wizard from `server/Ui`; add `AppPage.ServerSetup`, `AppPage.ServerDashboard`, `ServerSetupView`, `ServerDashboardView`, `ServerSetupViewModel`, `ServerDashboardViewModel` using existing theme resources; `SetupViewModel.CreateNewServerCommand` navigates internally.
2. Windows dashboard: status, Start/Stop/Restart, local + LAN address + Copy, folders, libraries + scan progress, manual artwork, storage info.
3. Android: integrated Navigation Compose routes/states for intro → configuration → initialization → dashboard, with `EmbyTopBar` back handling and `ServerForegroundService` Start/Stop/Restart.
4. Verify builds, UI automation on desktop (no second window), tests, and document Android device limitations.
