using System.ComponentModel;
using System.Windows;
using EmbyLauncher.App.Services;

namespace EmbyLauncher.App;

public partial class MainWindow : Window
{
    private bool _enforcingFullscreen;
    private IntPtr _hwnd;

    public MainWindow()
    {
        InitializeComponent();
        WindowStyle = WindowStyle.None;
        MinWidth = 960;
        MinHeight = 600;
        var savedWindow = App.Settings?.Current.Window;
        var startMaximized = savedWindow?.IsMaximized ?? true;
        ResizeMode = startMaximized ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = startMaximized ? WindowState.Maximized : WindowState.Normal;
        ApplySavedWindowBounds(savedWindow);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
    }

    private void ApplySavedWindowBounds(EmbyLauncher.Core.Models.WindowSettings? window)
    {
        if (window is null || window.IsMaximized) return;
        if (window.Width is > 400 and < 10000) Width = window.Width.Value;
        if (window.Height is > 300 and < 10000) Height = window.Height.Value;
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
        if (window.Left is { } left && window.Top is { } top &&
            left < virtualRight - 100 && left + Width > virtualLeft + 100 &&
            top < virtualBottom - 100 && top + Height > virtualTop + 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (_hwnd != IntPtr.Zero)
        {
            var source = System.Windows.Interop.HwndSource.FromHwnd(_hwnd);
            source?.AddHook(MonitorService.WindowProc);
        }

        // Restore the last used monitor where practical. When the user chose a
        // normal window in Settings, preserve the saved bounds; otherwise use
        // the established fullscreen behavior.
        var preferred = App.Settings?.Current.General.PreferredMonitorDevice;
        MonitorService.MoveToMonitor(this, preferred);
        var startMaximized = App.Settings?.Current.Window.IsMaximized ?? true;
        if (startMaximized)
            WindowState = WindowState.Maximized;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var startMaximized = App.Settings?.Current.Window.IsMaximized ?? true;
        ResizeMode = startMaximized ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (startMaximized) WindowState = WindowState.Maximized;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // Keep the fullscreen contract only while "Start maximized" is enabled;
        // otherwise preserve resizable normal windows.
        if (_enforcingFullscreen || WindowState != WindowState.Normal) return;
        if (App.Settings?.Current.Window.IsMaximized != true) return;
        _enforcingFullscreen = true;
        try { WindowState = WindowState.Maximized; }
        finally { _enforcingFullscreen = false; }
    }

    /// <summary>Applies the "confirm before closing" preference from Settings → General.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (App.Settings?.Current.General.ConfirmBeforeExit == true)
        {
            var result = MessageBox.Show(
                "Close Emby External Launcher?", "Confirm exit",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        else
        {
            base.OnClosing(e);
            if (e.Cancel) return;
        }

        // Remember monitor and window layout for the next launch.
        try
        {
            if (App.Settings is not null)
            {
                var windowSettings = App.Settings.Current.Window;
                var changed = false;
                if (_hwnd != IntPtr.Zero)
                {
                    var device = MonitorService.GetMonitorDevice(_hwnd);
                    if (!string.IsNullOrWhiteSpace(device) &&
                        !string.Equals(App.Settings.Current.General.PreferredMonitorDevice, device,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        App.Settings.Current.General.PreferredMonitorDevice = device;
                        changed = true;
                    }
                }
                if (WindowState == WindowState.Normal)
                {
                    if (!windowSettings.Left.HasValue || Math.Abs(windowSettings.Left.Value - Left) > 0.5)
                    { windowSettings.Left = Left; changed = true; }
                    if (!windowSettings.Top.HasValue || Math.Abs(windowSettings.Top.Value - Top) > 0.5)
                    { windowSettings.Top = Top; changed = true; }
                    if (Math.Abs((windowSettings.Width ?? 0) - ActualWidth) > 0.5)
                    { windowSettings.Width = ActualWidth; changed = true; }
                    if (Math.Abs((windowSettings.Height ?? 0) - ActualHeight) > 0.35)
                    { windowSettings.Height = ActualHeight; changed = true; }
                    if (windowSettings.IsMaximized) { windowSettings.IsMaximized = false; changed = true; }
                }
                else if (WindowState == WindowState.Maximized && !windowSettings.IsMaximized)
                {
                    // Keep an explicit "start normal" choice; save normal bounds
                    // from the current restore rectangle for the next launch.
                    var bounds = RestoreBounds;
                    if (!bounds.IsEmpty && bounds.Width > 100 && bounds.Height > 100)
                    {
                        windowSettings.Left = bounds.Left;
                        windowSettings.Top = bounds.Top;
                        windowSettings.Width = bounds.Width;
                        windowSettings.Height = bounds.Height;
                        changed = true;
                    }
                }
                if (changed)
                {
                    var save = App.Settings.Save();
                    if (!save.Success)
                        App.Logger?.Warning("Window", "Could not save window layout: " + save.Error);
                }
            }
        }
        catch { /* window layout preference is best-effort */ }

        // Best-effort clean playback stop report before the window disappears.
        try
        {
            var playback = App.Connection?.Playback;
            if (playback?.Session?.HasSession == true)
                Task.Run(() => playback.StopAsync()).Wait(TimeSpan.FromSeconds(2));
        }
        catch { /* shutdown must continue */ }

        if (App.Settings?.Current.General.ConfirmBeforeExit == true)
            base.OnClosing(e);
    }
}
