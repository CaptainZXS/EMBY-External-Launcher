using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EmbyLauncher.App.Services;

namespace EmbyLauncher.App;

public partial class MainWindow : Window
{
    private const double ExpandedSidebarWidth = 224;
    private const double CollapsedSidebarWidth = 64;

    private bool _enforcingFullscreen;
    private bool _sidebarHooked;
    private IntPtr _hwnd;
    private object? _hookedDataContext;

    public MainWindow()
    {
        InitializeComponent();
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        StateChanged += OnStateChanged;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (_hwnd != IntPtr.Zero)
        {
            var source = System.Windows.Interop.HwndSource.FromHwnd(_hwnd);
            source?.AddHook(MonitorService.WindowProc);
        }

        // Restore the last used monitor where practical, then maximize to its
        // full bounds (the WM_GETMINMAXINFO hook covers the taskbar area).
        var preferred = App.Settings?.Current.General.PreferredMonitorDevice;
        MonitorService.MoveToMonitor(this, preferred);
        WindowState = WindowState.Maximized;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Maximized;
        HookDataContext();
        SidebarPanel.Width = CurrentSidebarTarget();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        // The application is always fullscreen: never allow a restored/small
        // window. Minimizing remains available as normal Windows behavior.
        if (_enforcingFullscreen || WindowState != WindowState.Normal) return;
        _enforcingFullscreen = true;
        try { WindowState = WindowState.Maximized; }
        finally { _enforcingFullscreen = false; }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        HookDataContext();
        if (IsLoaded) SidebarPanel.Width = CurrentSidebarTarget();
    }

    private void HookDataContext()
    {
        if (DataContext is INotifyPropertyChanged notify)
        {
            if (ReferenceEquals(_hookedDataContext, DataContext) && _sidebarHooked) return;
            if (_hookedDataContext is INotifyPropertyChanged old && _sidebarHooked)
                old.PropertyChanged -= OnViewModelPropertyChanged;
            _hookedDataContext = DataContext;
            notify.PropertyChanged += OnViewModelPropertyChanged;
            _sidebarHooked = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ViewModels.MainViewModel.IsSidebarCollapsed)) return;
        if (Dispatcher.CheckAccess()) AnimateSidebar(CurrentSidebarTarget());
        else Dispatcher.BeginInvoke(() => AnimateSidebar(CurrentSidebarTarget()));
    }

    private double CurrentSidebarTarget() =>
        DataContext is ViewModels.MainViewModel vm && vm.IsSidebarCollapsed
            ? CollapsedSidebarWidth
            : ExpandedSidebarWidth;

    private void AnimateSidebar(double targetWidth)
    {
        if (Math.Abs(SidebarPanel.Width - targetWidth) < 0.5) return;
        var animationsEnabled = App.Settings?.Current.Display.AnimationsEnabled ?? true;
        if (!animationsEnabled)
        {
            SidebarPanel.Width = targetWidth;
            return;
        }
        var animation = new DoubleAnimation(SidebarPanel.Width, targetWidth, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Completed += (_, _) => SidebarPanel.Width = targetWidth;
        SidebarPanel.BeginAnimation(WidthProperty, animation, HandoffBehavior.SnapshotAndReplace);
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

        // Remember the preferred monitor for the next fullscreen launch.
        try
        {
            if (_hwnd != IntPtr.Zero && App.Settings is not null)
            {
                var device = MonitorService.GetMonitorDevice(_hwnd);
                if (!string.IsNullOrWhiteSpace(device) &&
                    !string.Equals(App.Settings.Current.General.PreferredMonitorDevice, device,
                        StringComparison.OrdinalIgnoreCase))
                {
                    App.Settings.Current.General.PreferredMonitorDevice = device;
                    App.Settings.Save();
                }
            }
        }
        catch { /* monitor preference is best-effort */ }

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
