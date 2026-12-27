using System.IO;
using System.Windows;
using System.Windows.Threading;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.Server;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.App.Views;
#if DEV_BUILD
using EmbyLauncher.App.Demo;
using EmbyLauncher.Core.Demo;
#endif
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App;

public partial class App : Application
{
    public static List<object> Views { get; } = new();
    public static AppLogger Logger { get; private set; } = null!;
    public static StorageLocation Storage { get; private set; } = null!;
    private static StorageResolutionResult? _storageResolution;
    public static SettingsManager Settings { get; private set; } = null!;
    public static ConnectionManager Connection { get; private set; } = null!;
    public static ServerManager Server { get; private set; } = null!;
    public static MainViewModel MainVm { get; private set; } = null!;
    public static string? PlaybackInitializationError { get; private set; }
    private static LibVlcEngine? _videoEngine;
    private static LibVlcEngine? _audioEngine;
    private static VideoPlayerViewModel? _videoViewModel;
#if DEV_BUILD
    private static DemoEmbyServer? _demoServer;
#endif

#if DEBUG
    private const bool IsDebugBuild = true;
#else
    private const bool IsDebugBuild = false;
#endif

    public App()
    {
#if DEV_BUILD
        // Development-only Demo Mode writes to an isolated temporary data
        // directory, never the user's real settings, credentials or cache.
        if (DemoMode.IsRequested) DemoMode.PrepareIsolatedStorage();
#endif
        // Resolve the centralized data directory before creating the logger so
        // startup failures are recorded in the same persistent data store.
        _storageResolution = StorageLocationResolver.Resolve();
        Storage = _storageResolution.Location;
        Logger = new AppLogger(Storage.LogsDirectory);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Worker-thread log entries must reach the bound collection on the UI thread.
        Logger.UiContext = new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher);

        var version = typeof(App).Assembly.GetName().Version?.ToString() ?? "unknown";
        Logger.Info("Startup", $"Emby External Launcher {version} starting ({(IsDebugBuild ? "Debug" : "Release")} build).");
        Logger.Info("Startup", $"Base directory: {AppContext.BaseDirectory}");
        Logger.Info("Startup", $"Log file: {Logger.LogPath}");
        Logger.Info("Startup", $"Storage: mode={Storage.Mode}, root={Storage.RootDirectory}, layout=v{StorageLocation.CurrentLayoutVersion}");
        if (!string.IsNullOrWhiteSpace(_storageResolution?.FallbackReason))
            Logger.Warning("Storage", _storageResolution!.FallbackReason!);
        Logger.Info("Startup", $"OS: {Environment.OSVersion} | .NET {Environment.Version} | {(Environment.Is64BitProcess ? "64-bit" : "32-bit")} process");

        var explicitDataOverride = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable(StorageLocationResolver.DataDirectoryEnvironmentVariable));
        var legacyMigration = explicitDataOverride
            ? new LegacyStorageMigrationResult()
            : LegacyStorageMigrator.MigrateIfNeeded(Storage, Logger);
        if (legacyMigration.MigratedAnything)
            Logger.Info("Storage", "Legacy data copied into " + Storage.RootDirectory + ": " + string.Join(", ", legacyMigration.MigratedFiles));
        if (!string.IsNullOrWhiteSpace(legacyMigration.Warning))
            Logger.Warning("Storage", legacyMigration.Warning!);

        Settings = new SettingsManager(Logger, Storage);
        if (!string.IsNullOrWhiteSpace(_storageResolution?.FallbackReason))
            Settings.RecordStorageFallbackReason(_storageResolution.FallbackReason);
        ApplyAppearance();
        ApplyCulture();
        PresentationFormat.Configure(Settings.Current.General);
        Logger.Info("Startup", "Creating connection manager...");
        Connection = new ConnectionManager(Settings, Logger)
        {
            UiContext = Logger.UiContext
        };

        // Load the persistent standalone server state (<data>/server) and start
        // hosting only if a server was previously initialized. Never recreates
        // the server database on launch.
        Server = new ServerManager(Path.Combine(Storage.RootDirectory, "server"),
            message => Logger.Info("Server", message));
        if (Server.Config.Initialized)
            Server.Start();

        Logger.Info("Startup", "Creating views...");
        Views.Add(new SetupView());
        Views.Add(new DashboardView());
        Views.Add(new LibraryView());
        Views.Add(new DetailsView());
        Views.Add(new ServerView());
        Views.Add(new PlayersView());
        Views.Add(new DiagnosticsView());
        Views.Add(new SettingsView());
        Views.Add(new SearchView());
        Views.Add(new RemoteView());
        Views.Add(new ServerSetupView());
        Views.Add(new ServerDashboardView());

        Logger.Info("Startup", "Creating main view model...");
        MainVm = new MainViewModel(
            Logger, Settings, Connection,
            Views.OfType<SetupView>().First(),
            Views.OfType<DashboardView>().First(),
            Views.OfType<LibraryView>().First(),
            Views.OfType<DetailsView>().First(),
            Views.OfType<ServerView>().First(),
            Views.OfType<PlayersView>().First(),
            Views.OfType<DiagnosticsView>().First(),
            Views.OfType<SettingsView>().First(),
            Views.OfType<SearchView>().First(),
            Views.OfType<RemoteView>().First(),
            Views.OfType<ServerSetupView>().First(),
            Views.OfType<ServerDashboardView>().First());
        Logger.Info("Startup", "Main view model created.");

        // Dedicated internal playback: both engines are created once, routed
        // through a single facade and disposed on exit. External players remain
        // available as an opt-in setting.
        try
        {
            var playbackPrefs = Settings.Current.Playback;
            _videoEngine = new LibVlcEngine(Logger, audioOnly: false, playbackPrefs.HardwareAcceleration);
            Logger.Info("Playback", "Video engine created.");
            _audioEngine = new LibVlcEngine(Logger, audioOnly: true, hardwareAcceleration: false);
            Logger.Info("Playback", "Audio engine created.");
            var router = new PlaybackEngineRouter();
            var facade = new AppPlaybackFacade(Connection, router);

            var videoVm = new VideoPlayerViewModel(facade, router, _videoEngine, MainVm, Logger);
            _videoViewModel = videoVm;
            var audioVm = new AudioPlayerViewModel(facade, router, _audioEngine, MainVm, Logger);
            var videoView = new Views.VideoPlayerView(videoVm);
            var audioView = new Views.AudioPlayerView(audioVm);
            var miniView = new Views.MiniPlayerView { DataContext = audioVm };
            MainVm.AttachPlayers(videoVm, audioVm, videoView, audioView, miniView);
            Logger.Info("Playback", "Internal video and audio engines are ready.");
        }
        catch (Exception ex)
        {
            // A playback engine failure must not prevent the rest of the app.
            PlaybackInitializationError = ex.Message;
            Logger.Warning("Playback", "Internal playback engine unavailable: " + ex);
        }

        Logger.Info("Startup", "Creating the main window...");
        var window = new MainWindow { DataContext = MainVm };
        MainWindow = window;
        Logger.Info("Startup", "Showing the main window...");
        window.Show();
        Logger.Info("Startup", "Main window shown.");
        if (_videoViewModel is not null)
            Services.PictureInPictureService.Initialize(_videoViewModel, window);

        var shortcuts = ShortcutService.Apply(window, Settings.Current.Keyboard, MainVm);
        Logger.Info("Startup", $"{shortcuts} keyboard shortcut(s) registered.");

        // Start the in-process Emby Remote server when it was enabled in a
        // previous session. Failure is reported on the Emby Remote page and
        // never prevents the launcher from starting.
        _ = MainVm.Remote.InitializeAsync();

#if DEV_BUILD
        if (DemoMode.IsRequested)
        {
            // Development-only Demo Mode: launch directly into a populated
            // simulated library without requesting or using real credentials.
            _ = StartDemoModeAsync();
            return;
        }
#endif
        _ = RestoreSessionAsync();
    }

#if DEV_BUILD
    private static async Task StartDemoModeAsync()
    {
        try
        {
            Logger.Info("Demo", "Demo Mode requested (" + DemoMode.EnvironmentVariable + "=1).");
            var catalog = DemoCatalog.Create();
            var videoPath = DemoVideoProvider.EnsureDemoVideo(Storage.TemporaryCacheDirectory, Logger);
            _demoServer = DemoEmbyServer.Start(catalog, videoPath);
            Logger.Info("Demo", "Local demo Emby server listening at " + _demoServer.BaseUrl);

            var result = await Connection.ConnectDemoAsync(_demoServer.BaseUrl);
            if (!result.Success)
            {
                Logger.Warning("Demo", "Demo Mode connection failed: " + (result.Error ?? "unknown error"));
                MainVm.Navigate(AppPage.Setup, resetHistory: true);
                MainVm.Setup.BeginOnboarding();
                return;
            }

            MainVm.ShowToast("Demo Mode active — simulated local library");
            await MainVm.OnConnectedAsync(preferHome: true);
            Logger.Info("Demo", "Demo Mode ready on the Home page.");
        }
        catch (Exception ex)
        {
            Logger.Error("Demo", "Demo Mode startup failed", ex);
            MainVm.Navigate(AppPage.Setup, resetHistory: true);
            MainVm.Setup.BeginOnboarding();
        }
    }
#endif

    /// <summary>
    /// Applies persisted appearance preferences before any view is created:
    /// theme palette, poster size (poster width / grid density) and whether
    /// metadata is shown under artwork. StaticResource lookups happen when a
    /// view loads, so overriding them here is enough.
    /// </summary>
    private void ApplyAppearance()
    {
        var general = Settings.Current.General;
        var display = Settings.Current.Display;

        var useLight = general.Theme == ThemeMode.Light ||
                       (general.Theme == ThemeMode.System && SystemUsesLightTheme());
        if (useLight)
        {
            try
            {
                Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("Themes/LightTheme.xaml", UriKind.Relative)
                });
                Logger.Info("Startup", "Light appearance applied.");
            }
            catch (Exception ex)
            {
                Logger.Warning("Startup", "Could not apply the light theme: " + ex.Message);
            }
        }

        Resources["PosterTileWidth"] = Math.Clamp(
            display.PosterWidth / Math.Max(1, display.GridDensity), 90, 320);
        Resources["MediaMetadataVisibility"] = display.ShowMetadata
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyCulture()
    {
        try
        {
            var culture = new System.Globalization.CultureInfo(Settings.Current.General.Language);
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
            Logger.Info("Startup", $"Culture set to {culture.Name}.");
        }
        catch (Exception ex)
        {
            Logger.Warning("Startup", $"Unknown language '{Settings.Current.General.Language}', using the system culture: {ex.Message}");
        }
    }

    private static bool SystemUsesLightTheme()    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task RestoreSessionAsync()
    {
        // If a standalone local server was already created, start its background
        // engine immediately and prefer its saved profile so the app opens Home
        // directly, skipping the startup connection wizard.
        if (Server.Config.Initialized)
        {
            try
            {
                Logger.Info("Startup", "Local server is configured; starting background engine.");
                Server.Start();
                var localProfile = Settings.Current.Profiles.FirstOrDefault(p => p.IsLocalServer);
                if (localProfile is not null && Settings.Current.RememberCredentials && localProfile.RememberCredentials)
                {
                    Settings.SetActiveProfile(localProfile.Id);
                    Logger.Info("Startup", $"Using local standalone server profile '{localProfile.Name}'.");
                }
            }
            catch (Exception ex)
            {
                Logger.Warning("Server", "Could not start local server on startup: " + ex.Message);
            }
        }

        var active = Settings.ActiveProfile
                     ?? Settings.Current.Profiles.FirstOrDefault(p => p.IsDefault)
                     ?? Settings.Current.Profiles.FirstOrDefault();
        if (active is null)
        {
            // True first launch: show the dedicated welcome onboarding.
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.BeginOnboarding();
            return;
        }

        if (!Settings.Current.RememberCredentials)
        {
            // Nothing secret may remain stored in this mode: keep the profile
            // visible and ask for the credential again instead of onboarding.
            Settings.ClearAllProfileCredentials();
            Settings.ClearConnectSession();
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.BeginReauthenticate(active, "Credential storage is disabled. Enter your password to reconnect to your saved server.");
            return;
        }
        if (!active.RememberCredentials)
        {
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.BeginReauthenticate(active, "This account is not set to remember credentials. Enter your password to reconnect.");
            return;
        }

        try
        {
            var result = await Connection.RestoreAsync();
            if (result.Success)
            {
                await MainVm.OnConnectedAsync();
                return;
            }

            Logger.Info("Startup", $"No session restored: issue={result.Issue} error={result.Error ?? "authentication required"}");
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.BeginRestoreProblem(active, result);
        }
        catch (Exception ex)
        {
            Logger.Error("Startup", "Session restore failed", ex);
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.BeginRestoreProblem(active, new AuthResult
            {
                Success = false,
                Issue = AuthIssue.NetworkError,
                Error = ex.Message
            });
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("Unhandled", "UI thread exception", e.Exception);
    }

    private void OnDomainUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            Logger.Error("Unhandled", "Unhandled exception (app terminating: " + e.IsTerminating + ")", ex);
        else
            Logger.Error("Unhandled", "Unhandled exception: " + e.ExceptionObject);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logger.Error("Unhandled", "Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Logger.Info("Startup", $"Application exiting with code {e.ApplicationExitCode}.");
        try { Services.PictureInPictureService.PrepareShutdown(); }
        catch { /* already gone */ }
        // Stop accepting remote-control connections cleanly before the process exits.
        try
        {
            Server?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Warning("Server", $"Standalone server shutdown failed: {ex.Message}");
        }
        try
        {
            var remote = MainVm?.Remote;
            if (remote is not null)
                Task.Run(() => remote.ShutdownAsync()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Logger.Warning("Remote", $"Remote server shutdown failed: {ex.Message}");
        }
        // Persist the final playback position and give queued reports a bounded
        // opportunity to reach Emby. Unacknowledged rows remain in SQLite for
        // replay on the next connection.
        try
        {
            var playback = Connection?.Playback;
            if (playback is not null)
            {
                Task.Run(() => playback.StopAsync()).Wait(TimeSpan.FromSeconds(5));
                Task.Run(() => playback.FlushPendingReportsAsync(TimeSpan.FromSeconds(2)))
                    .Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning("Playback", $"Playback stop during shutdown: {ex.Message}");
        }
        try
        {
            var remaining = Settings?.PlaybackQueue.GetPendingCount() ?? 0;
            if (remaining > 0)
                Logger.Warning("Playback", $"{remaining} playback report(s) remain queued for retry after restart.");
        }
        catch { /* diagnostics best effort */ }
#if DEV_BUILD
        try { _demoServer?.Dispose(); } catch { /* already gone */ }
        _demoServer = null;
#endif
        _videoEngine?.Dispose();
        _audioEngine?.Dispose();
        Connection?.Dispose();
        base.OnExit(e);
    }
}
