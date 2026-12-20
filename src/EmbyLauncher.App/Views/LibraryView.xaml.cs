using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
        Loaded += (_, _) => ReportViewportSize();
        DataContextChanged += (_, _) => ReportViewportSize();
    }

    /// <summary>
    /// The ScrollViewer is the single owner of the Library viewport. Reporting
    /// its size lets the grid calculate the exact number of columns and tile
    /// size for the available width (sidebar collapsed/expanded, window size).
    /// </summary>
    private void OnLibraryScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is LibraryViewModel vm)
            vm.UpdateViewport(e.NewSize.Width, e.NewSize.Height);
    }

    private void ReportViewportSize()
    {
        if (DataContext is LibraryViewModel vm &&
            LibraryScrollViewer.ActualWidth > 0 && LibraryScrollViewer.ActualHeight > 0)
        {
            vm.UpdateViewport(LibraryScrollViewer.ActualWidth, LibraryScrollViewer.ActualHeight);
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
