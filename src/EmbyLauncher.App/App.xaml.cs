using System.Windows;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.App.Views;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App;

public partial class App : Application
{
    public static List<object> Views { get; } = new();
    public static AppLogger Logger { get; private set; } = null!;
    public static SettingsManager Settings { get; private set; } = null!;
    public static ConnectionManager Connection { get; private set; } = null!;
    public static MainViewModel MainVm { get; private set; } = null!;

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
        Connection = new ConnectionManager(Settings, Logger)
        {
            UiContext = Logger.UiContext
        };

        Views.Add(new SetupView());
        Views.Add(new DashboardView());
        Views.Add(new LibraryView());
        Views.Add(new DetailsView());
        Views.Add(new ServerView());
        Views.Add(new PlayersView());
        Views.Add(new DiagnosticsView());

        MainVm = new MainViewModel(
            Logger, Settings, Connection,
            Views.OfType<SetupView>().First(),
            Views.OfType<DashboardView>().First(),
            Views.OfType<LibraryView>().First(),
            Views.OfType<DetailsView>().First(),
            Views.OfType<ServerView>().First(),
            Views.OfType<PlayersView>().First(),
            Views.OfType<DiagnosticsView>().First());

        var window = new MainWindow { DataContext = MainVm };
        MainWindow = window;
        window.Show();

        _ = RestoreSessionAsync();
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
        Connection?.Dispose();
        base.OnExit(e);
    }
}
