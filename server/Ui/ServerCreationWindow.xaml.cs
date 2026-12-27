using System.Windows;

namespace EmbyLauncher.Server.Ui;

public partial class ServerCreationWindow : Window
{
    public ServerCreationWindow(ServerCreationViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        PasswordBox.PasswordChanged += (_, _) =>
            ((ServerCreationViewModel)DataContext!).Password = PasswordBox.Password;
        ConfirmBox.PasswordChanged += (_, _) =>
            ((ServerCreationViewModel)DataContext!).ConfirmPassword = ConfirmBox.Password;
    }
}
