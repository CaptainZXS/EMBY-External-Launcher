using System.ComponentModel;
using System.Windows;

namespace EmbyLauncher.App;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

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
        base.OnClosing(e);
    }
}
