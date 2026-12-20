using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class VideoPlayerView : UserControl
{
    private readonly VideoPlayerViewModel _vm;
    private readonly DispatcherTimer _hideTimer;
    private Window? _window;
    private WindowStyle _previousStyle;
    private WindowState _previousState;

    public VideoPlayerView(VideoPlayerViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hideTimer.Tick += (_, _) => ControlsPanel.Opacity = 0.12;
        Loaded += OnLoaded;
        Unloaded += (_, _) => { _hideTimer.Stop(); _vm.PropertyChanged -= OnVmPropertyChanged; };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        VideoSurface.MediaPlayer = _vm.MediaPlayer;
        _window = Window.GetWindow(this);
        _vm.PropertyChanged += OnVmPropertyChanged;
        Focus();
        Wake();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoPlayerViewModel.IsFullscreen)) ApplyFullscreen(_vm.IsFullscreen);
    }

    private void Wake()
    {
        ControlsPanel.Opacity = 1;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void OnMouseMove(object sender, MouseEventArgs e) => Wake();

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

    private void OnAudioSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is TrackOption track) _vm.SelectedAudioIndex = track.Index;
    }

    private void OnSubtitleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is TrackOption track) _vm.SelectedSubtitleIndex = track.Index;
    }

    private void ApplyFullscreen(bool fullscreen)
    {
        if (_window is null) return;
        if (fullscreen)
        {
            _previousStyle = _window.WindowStyle;
            _previousState = _window.WindowState;
            _window.WindowStyle = WindowStyle.None;
            _window.WindowState = WindowState.Maximized;
        }
        else
        {
            _window.WindowStyle = _previousStyle;
            _window.WindowState = _previousState;
        }
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox or ComboBox) return; // never override text input
        switch (e.Key)
        {
            case Key.Space:
                _vm.TogglePlayCommand.Execute(null);
                break;
            case Key.Left:
                _vm.SeekFromFraction(_vm.PositionFraction - 0.05);
                break;
            case Key.Right:
                _vm.SeekFromFraction(_vm.PositionFraction + 0.05);
                break;
            case Key.Up:
                _vm.SetVolumeFraction(_vm.VolumeFraction + 0.05);
                break;
            case Key.Down:
                _vm.SetVolumeFraction(_vm.VolumeFraction - 0.05);
                break;
            case Key.F:
                _vm.IsFullscreen = !_vm.IsFullscreen;
                break;
            case Key.M:
                _vm.MuteCommand.Execute(null);
                break;
            case Key.Escape:
                if (_vm.IsFullscreen) _vm.IsFullscreen = false;
                else await _vm.CloseAsync();
                break;
            default: return;
        }
        e.Handled = true;
        Wake();
    }
}
