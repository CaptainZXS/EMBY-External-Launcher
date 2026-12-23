using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class DashboardView : UserControl
{
    private bool _restoringScroll;

    public DashboardView()
    {
        InitializeComponent();
        HomeScrollViewer.ScrollChanged += OnHomeScrollChanged;
        Loaded += (_, _) => RestoreScrollIfRequested();
    }

    private void OnHomeScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_restoringScroll) return;
        if (Math.Abs(e.VerticalChange) < 0.01 && Math.Abs(e.ExtentHeightChange) < 0.01) return;
        if (DataContext is DashboardViewModel vm)
            vm.UpdateHomeScroll(HomeScrollViewer.VerticalOffset);
    }

    private void RestoreScrollIfRequested()
    {
        if (DataContext is not DashboardViewModel vm) return;
        var offset = vm.ConsumeHomeScrollRestore();
        if (offset is not > 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsLoaded) return;
            _restoringScroll = true;
            try
            {
                HomeScrollViewer.UpdateLayout();
                HomeScrollViewer.ScrollToVerticalOffset(
                    Math.Clamp(offset.Value, 0, HomeScrollViewer.ScrollableHeight));
            }
            finally
            {
                _restoringScroll = false;
            }
        }));
    }

    /// <summary>
    /// One vertical wheel owner for the Home page. Nested horizontal media
    /// rows and individual tiles must never swallow the wheel event, so every
    /// section remains reachable with natural vertical scrolling.
    /// </summary>
    private void OnHomePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || e.Delta == 0) return;
        var delta = -e.Delta * 0.5;
        var target = Math.Clamp(viewer.VerticalOffset + delta, 0, viewer.ScrollableHeight);
        viewer.ScrollToVerticalOffset(target);
        e.Handled = true;
    }
}
