using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class MiniPlayerView : UserControl
{
    public MiniPlayerView()
    {
        InitializeComponent();
    }

    private void OnSeekPreviewUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ViewModels.AudioPlayerViewModel vm && sender is Slider slider)
            vm.SeekFromFraction(slider.Value);
    }

    private void OnExpand(object sender, RoutedEventArgs e) => App.MainVm?.Navigate(AppPage.AudioPlayer);
}
