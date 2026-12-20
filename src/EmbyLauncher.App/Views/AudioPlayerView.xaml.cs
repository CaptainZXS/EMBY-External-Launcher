using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class AudioPlayerView : UserControl
{
    private readonly AudioPlayerViewModel _vm;

    public AudioPlayerView(AudioPlayerViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;
    }

    private void OnSeekCompleted(object sender, RoutedEventArgs e)
    {
        if (sender is Slider slider) _vm.SeekFromFraction(slider.Value);
    }

    private void OnSeekPreviewUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider slider) _vm.SeekFromFraction(slider.Value);
    }

    private void OnVolumePreviewUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider slider) _vm.SetVolumeFraction(slider.Value);
    }

    private void OnQueueSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || QueueList.SelectedIndex < 0) return;
        if (QueueList.SelectedIndex != _vm.CurrentIndex)
            _vm.PlayTrackCommand.Execute(QueueList.SelectedIndex);
    }
}
