using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class LibraryView : UserControl
{
    // Must match the ScrollViewer Padding in LibraryView.xaml: 26 px gutters
    // on both sides and 118 px bottom clearance for the floating nav pill.
    private const double HorizontalPadding = 52;
    private const double BottomClearance = 118;

    private LibraryViewModel? _vm;
    private bool _restoringScroll;

    public LibraryView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AttachViewModel(DataContext as LibraryViewModel);
            ReportViewportSize();
            RestoreScrollIfRequested();
        };
        Unloaded += (_, _) => DetachViewModel();
        DataContextChanged += (_, _) =>
        {
            AttachViewModel(DataContext as LibraryViewModel);
            ReportViewportSize();
            RestoreScrollIfRequested();
        };
        LibraryScrollViewer.ScrollChanged += OnLibraryScrollChanged;
    }

    private void AttachViewModel(LibraryViewModel? vm)
    {
        if (ReferenceEquals(_vm, vm)) return;
        DetachViewModel();
        _vm = vm;
        if (_vm is not null) _vm.ScrollRestoreRequested += OnScrollRestoreRequested;
    }

    private void DetachViewModel()
    {
        if (_vm is not null) _vm.ScrollRestoreRequested -= OnScrollRestoreRequested;
        _vm = null;
    }

    private void OnScrollRestoreRequested(object? sender, double offset)
    {
        // Defer until the new items have been laid out so the offset is valid.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsLoaded) return;
            _restoringScroll = true;
            try
            {
                LibraryScrollViewer.ScrollToVerticalOffset(0);
                LibraryScrollViewer.UpdateLayout();
                var target = Math.Clamp(offset, 0, LibraryScrollViewer.ScrollableHeight);
                LibraryScrollViewer.ScrollToVerticalOffset(target);
            }
            finally
            {
                _restoringScroll = false;
            }
        }));
    }

    private void RestoreScrollIfRequested()
    {
        if (_vm is null) return;
        // The view model requests a restore when items are published; when the
        // user returns to an already-populated page, re-apply the remembered offset.
        if (LibraryScrollViewer.ActualHeight > 0 && _vm.Items.Count > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var state = _vm.CaptureNavState();
                if (state.ScrollOffset > 0)
                    OnScrollRestoreRequested(_vm, state.ScrollOffset);
            }));
    }

    private void OnLibraryScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_restoringScroll) return;
        if (Math.Abs(e.VerticalChange) < 0.01 && Math.Abs(e.ExtentHeightChange) < 0.01) return;
        _vm?.UpdateScrollOffset(LibraryScrollViewer.VerticalOffset);
    }

    /// <summary>
    /// The ScrollViewer is the single owner of the Library viewport. Reporting
    /// its size lets the grid calculate the exact number of columns and tile
    /// size for the available width (sidebar collapsed/expanded, window size).
    /// </summary>
    private void OnLibraryScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is LibraryViewModel vm)
            vm.UpdateViewport(Math.Max(0, e.NewSize.Width - HorizontalPadding),
                Math.Max(0, e.NewSize.Height - BottomClearance));
    }

    private void ReportViewportSize()
    {
        if (DataContext is LibraryViewModel vm &&
            LibraryScrollViewer.ActualWidth > 0 && LibraryScrollViewer.ActualHeight > 0)
        {
            vm.UpdateViewport(Math.Max(0, LibraryScrollViewer.ActualWidth - HorizontalPadding),
                Math.Max(0, LibraryScrollViewer.ActualHeight - BottomClearance));
        }
    }

    /// <summary>
    /// One vertical scrolling owner for the Library content. Handles the mouse
    /// wheel explicitly so scrolling works over artwork, titles and empty space
    /// regardless of child hit-testing, and never scrolls horizontally.
    /// </summary>
    private void OnLibraryPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || e.Delta == 0) return;
        var delta = -e.Delta * 0.5; // 120-unit notch = 60 px
        var target = Math.Clamp(viewer.VerticalOffset + delta, 0, viewer.ScrollableHeight);
        viewer.ScrollToVerticalOffset(target);
        e.Handled = true;
    }
}
