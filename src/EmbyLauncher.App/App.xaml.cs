using System.Windows;
using System.Windows.Threading;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.App.Views;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App;

public partial class App : Application
{
    public static List<object> Views { get; } = new();
    public static AppLogger Logger { get; private set; } = null!;
    public static SettingsManager Settings { get; private set; } = null!;
    public static ConnectionManager Connection { get; private set; } = null!;
    public static MainViewModel MainVm { get; private set; } = null!;
    public static string? PlaybackInitializationError { get; private set; }
    private static LibVlcEngine? _videoEngine;
    private static LibVlcEngine? _audioEngine;
    private static VideoPlayerViewModel? _videoViewModel;

#if DEBUG
    private const bool IsDebugBuild = true;
#else
    private const bool IsDebugBuild = false;
#endif

    public App()
    {
        // Create the logger before any UI resource is loaded so startup
        // failures can be recorded in artifacts\debug\logs\launcher.log.
        Logger = new AppLogger();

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
        Logger.Info("Startup", $"OS: {Environment.OSVersion} | .NET {Environment.Version} | {(Environment.Is64BitProcess ? "64-bit" : "32-bit")} process");

        Settings = new SettingsManager(Logger);
        ApplyAppearance();
        ApplyCulture();
        PresentationFormat.Configure(Settings.Current.General);
        Logger.Info("Startup", "Creating connection manager...");
        Connection = new ConnectionManager(Settings, Logger)
        {
            UiContext = Logger.UiContext
        };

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
            Views.OfType<RemoteView>().First());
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
        _ = RestoreSessionAsync();
    }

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
        if (Settings.ActiveProfile is null) return;

        if (!Settings.Current.RememberCredentials)
        {
            // Nothing secret is stored in this mode: keep the profile visible
            // and ask for the credential again instead of pretending to restore.
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.Reload();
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

            Logger.Info("Startup", "No session restored: " + (result.Error ?? "authentication required"));
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.Reload();
        }
        catch (Exception ex)
        {
            Logger.Error("Startup", "Session restore failed", ex);
            MainVm.Navigate(AppPage.Setup);
            MainVm.Setup.Reload();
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
            var remote = MainVm?.Remote;
            if (remote is not null)
                Task.Run(() => remote.ShutdownAsync()).Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Logger.Warning("Remote", $"Remote server shutdown failed: {ex.Message}");
        }
        // Send the Emby playback stop report before the API client is disposed.
        try
        {
            var playback = Connection?.Playback;
            if (playback is not null)
            {
                Task.Run(() => playback.StopAsync()).Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch (Exception ex)
        {
            Logger.Warning("Playback", $"Playback stop during shutdown: {ex.Message}");
        }
        _videoEngine?.Dispose();
        _audioEngine?.Dispose();
        Connection?.Dispose();
        base.OnExit(e);
    }
}
