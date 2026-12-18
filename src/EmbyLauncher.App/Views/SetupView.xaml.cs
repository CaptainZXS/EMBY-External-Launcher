using System.Windows;
using System.Windows.Controls;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class SetupView : UserControl
{
    public SetupView() => InitializeComponent();

    private void PasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SetupViewModel vm)
            vm.Password = ((PasswordBox)sender).Password;
    }
}
