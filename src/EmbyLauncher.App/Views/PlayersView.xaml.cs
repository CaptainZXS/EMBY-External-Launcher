using System.Windows;
using System.Windows.Controls;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class PlayersView : UserControl
{
    private bool _syncingPassword;

    public PlayersView()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncPasswordFromViewModel();
        DataContextChanged += (_, _) => SyncPasswordFromViewModel();
    }

    private void SyncPasswordFromViewModel()
    {
        if (DataContext is not PlayersViewModel vm) return;
        _syncingPassword = true;
        try
        {
            var value = vm.Players.VlcHttpPassword ?? string.Empty;
            if (!string.Equals(VlcPasswordBox.Password, value, StringComparison.Ordinal))
                VlcPasswordBox.Password = value;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void VlcPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword || DataContext is not PlayersViewModel vm) return;
        vm.Players.VlcHttpPassword = VlcPasswordBox.Password;
    }
}
