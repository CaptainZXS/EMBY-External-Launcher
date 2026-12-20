using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class VideoPlayerView : UserControl
{
    private readonly VideoPlayerViewModel _vm;
    private readonly DispatcherTimer _hideTimer;
    private bool _seeking;
    private bool _adjustingVolume;
    private bool _mouseOverControls;
    private bool _controlsVisible = true;
    private bool _syncingChapter;
    private bool _pipWasActive;

    public VideoPlayerView(VideoPlayerViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _hideTimer.Tick += (_, _) => HideControlsIfIdle();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _pipWasActive = _vm.IsPictureInPictureActive;
        if (_pipWasActive) DetachVideoSurface();
        else VideoSurface.MediaPlayer = _vm.MediaPlayer;
        OverlayRoot.Focus();
        Focus();
        ShowChrome(animate: false);
        KickHideTimer();
        SyncChapterSelection();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hideTimer.Stop();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        if (_seeking) _vm.CancelScrub();
        if (_adjustingVolume) _vm.SetVolumeFraction(_vm.VolumeFraction);
        _seeking = false;
        _adjustingVolume = false;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoPlayerViewModel.IsPictureInPictureActive))
        {
            if (_vm.IsPictureInPictureActive)
            {
                _pipWasActive = true;
                DetachVideoSurface();
            }
            else if (_pipWasActive)
            {
                _pipWasActive = false;
                ReattachVideoSurface();
            }
        }
        if (e.PropertyName is nameof(VideoPlayerViewModel.CurrentChapterIndex) or nameof(VideoPlayerViewModel.HasChapters))
            SyncChapterSelection();
        if (e.PropertyName is nameof(VideoPlayerViewModel.IsPlaying) or nameof(VideoPlayerViewModel.IsPaused)
            or nameof(VideoPlayerViewModel.HasError) or nameof(VideoPlayerViewModel.ShowLoading))
        {
            if (_vm.HasError || _vm.ShowLoading || !_vm.IsPlaying || _vm.IsPaused) ShowChrome();
            KickHideTimer();
        }
    }

    /// <summary>Release the native video handle while the PiP window renders the same MediaPlayer.</summary>
    private void DetachVideoSurface()
    {
        try { VideoSurface.MediaPlayer = null; }
        catch (Exception ex) { App.Logger?.Debug("Player", $"PiP video detach skipped: {ex.Message}"); }
    }

    /// <summary>Re-attach the shared MediaPlayer to the in-app player after PiP closes.</summary>
    private void ReattachVideoSurface()
    {
        try
        {
            VideoSurface.MediaPlayer = null;
            VideoSurface.MediaPlayer = _vm.MediaPlayer;
        }
        catch (Exception ex)
        {
            App.Logger?.Warning("Player", $"Video surface reattach after PiP failed: {ex.Message}");
        }
    }

    private void KickHideTimer()
    {
        _hideTimer.Stop();
        if (_vm.IsPlaying && !_vm.IsPaused && !_mouseOverControls && !_seeking && !_adjustingVolume)
            _hideTimer.Start();
    }

    private void ShowChrome(bool animate = true)
    {
        _controlsVisible = true;
        ControlsPanel.IsHitTestVisible = true;
        TopBar.IsHitTestVisible = true;
        if (animate)
        {
            var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(120));
            ControlsPanel.BeginAnimation(OpacityProperty, fade);
            TopBar.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            ControlsPanel.BeginAnimation(OpacityProperty, null);
            TopBar.BeginAnimation(OpacityProperty, null);
            ControlsPanel.Opacity = 1;
            TopBar.Opacity = 1;
        }
        OverlayRoot.Cursor = Cursors.Arrow;
        Cursor = Cursors.Arrow;
    }

    private void HideControlsIfIdle()
    {
        if (_mouseOverControls || _seeking || _adjustingVolume || _vm.HasError || _vm.ShowLoading) return;
        if (!_vm.IsPlaying || _vm.IsPaused) return;
        _hideTimer.Stop();
        if (!_controlsVisible) return;

        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (_mouseOverControls || _seeking || _adjustingVolume || !_vm.IsPlaying || _vm.IsPaused) return;
            _controlsVisible = false;
            ControlsPanel.IsHitTestVisible = false;
            TopBar.IsHitTestVisible = false;
            OverlayRoot.Cursor = Cursors.None;
            Cursor = Cursors.None;
        };
        ControlsPanel.BeginAnimation(OpacityProperty, fade);
        TopBar.BeginAnimation(OpacityProperty, fade);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        ShowChrome();
        KickHideTimer();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
        Focus();
        OverlayRoot.Focus();
        ShowChrome();
        KickHideTimer();
        if (e.ClickCount == 2 && _vm is not null)
        {
            _vm.IsFullscreen = !_vm.IsFullscreen;
            e.Handled = true;
        }
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider or TextBox or ComboBox or ComboBoxItem) return true;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source)
                     ?? System.Windows.LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnControlsMouseEnter(object sender, MouseEventArgs e)
    {
        _mouseOverControls = true;
        _hideTimer.Stop();
        ShowChrome();
    }

    private void OnControlsMouseLeave(object sender, MouseEventArgs e)
    {
        _mouseOverControls = false;
        KickHideTimer();
    }

    // ------------------------------------------------------------ timeline

    private void OnSeekMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.CanSeek || _vm.DurationTicks <= 0) return;
        _seeking = true;
        _hideTimer.Stop();
        var captured = SeekBar.CaptureMouse();
        App.Logger?.Debug("Player", $"Seek down captured={captured} pos={e.GetPosition(SeekBar)}");
        _vm.BeginScrub();
        UpdateSeekFromMouse(e.GetPosition(SeekBar));
        e.Handled = true;
    }

    private void OnSeekMouseMove(object sender, MouseEventArgs e)
    {
        if (!_seeking) return;
        UpdateSeekFromMouse(e.GetPosition(SeekBar));
        e.Handled = true;
    }

    private void OnSeekMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        App.Logger?.Debug("Player", "Seek up");
        UpdateSeekFromMouse(e.GetPosition(SeekBar));
        EndSeek();
        if (SeekBar.IsMouseCaptured) SeekBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnSeekLostCapture(object sender, MouseEventArgs e)
    {
        App.Logger?.Debug("Player", $"Seek lost capture seeking={_seeking}");
        if (_seeking) EndSeek();
    }

    private void UpdateSeekFromMouse(Point position)
    {
        var width = Math.Max(1, SeekBar.ActualWidth);
        _vm.ScrubTo(Math.Clamp(position.X / width, 0, 1));
    }

    private void EndSeek()
    {
        if (!_seeking) return;
        _seeking = false;
        var fraction = _vm.PositionFraction;
        App.Logger?.Debug("Player", $"Commit seek fraction={fraction:0.###}");
        _ = _vm.CommitScrubAsync();
        KickHideTimer();
    }

    // -------------------------------------------------------------- volume

    private void OnVolumeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.HasAudio) return;
        _adjustingVolume = true;
        _hideTimer.Stop();
        var captured = VolumeBar.CaptureMouse();
        App.Logger?.Debug("Player", $"Volume down captured={captured} pos={e.GetPosition(VolumeBar)}");
        UpdateVolumeFromMouse(e.GetPosition(VolumeBar));
        e.Handled = true;
    }

    private void OnVolumeMouseMove(object sender, MouseEventArgs e)
    {
        if (!_adjustingVolume) return;
        UpdateVolumeFromMouse(e.GetPosition(VolumeBar));
        e.Handled = true;
    }

    private void OnVolumeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_adjustingVolume) return;
        App.Logger?.Debug("Player", "Volume up");
        UpdateVolumeFromMouse(e.GetPosition(VolumeBar));
        EndVolume();
        if (VolumeBar.IsMouseCaptured) VolumeBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnVolumeLostCapture(object sender, MouseEventArgs e)
    {
        App.Logger?.Debug("Player", $"Volume lost capture adjusting={_adjustingVolume}");
        if (_adjustingVolume) EndVolume();
    }

    private void UpdateVolumeFromMouse(Point position)
    {
        var fraction = Math.Clamp(position.X / Math.Max(1, VolumeBar.ActualWidth), 0, 1);
        _vm.SetVolumePreview(fraction);
    }

    private void EndVolume()
    {
        if (!_adjustingVolume) return;
        _adjustingVolume = false;
        App.Logger?.Debug("Player", $"Commit volume fraction={_vm.VolumeFraction:0.###}");
        _ = _vm.CommitVolumeFractionAsync(_vm.VolumeFraction);
        KickHideTimer();
    }

    // ------------------------------------------------------------- chapters

    private void OnChapterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingChapter || ChaptersBox.SelectedIndex < 0) return;
        _ = _vm.GoToChapterAsync(ChaptersBox.SelectedIndex);
    }

    private void SyncChapterSelection()
    {
        if (_syncingChapter) return;
        _syncingChapter = true;
        try
        {
            ChaptersBox.SelectedIndex = _vm.HasChapters ? _vm.CurrentChapterIndex : -1;
        }
        finally { _syncingChapter = false; }
    }

    // -------------------------------------------------------------- keyboard

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.OriginalSource is ComboBox combo && combo.IsDropDownOpen) return;

        if (e.Key == Key.Escape)
        {
            if (_vm.IsFullscreen) _vm.IsFullscreen = false;
            else await _vm.CloseAsync();
            e.Handled = true;
            return;
        }

        if (e.OriginalSource is ButtonBase && e.Key is Key.Space or Key.Enter) return;
        if (e.OriginalSource is ComboBox && e.Key is Key.Space or Key.Up or Key.Down) return;

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                _vm.TogglePlayCommand.Execute(null);
                break;
            case Key.Left:
                if (ctrl) _vm.PreviousVideoCommand.Execute(null);
                else _ = _vm.SeekRelativeTicksAsync(-TimeSpan.FromSeconds(10).Ticks);
                break;
            case Key.Right:
                if (ctrl) _vm.NextVideoCommand.Execute(null);
                else _ = _vm.SeekRelativeTicksAsync(TimeSpan.FromSeconds(10).Ticks);
                break;
            case Key.Up:
                _vm.NudgeVolume(5);
                break;
            case Key.Down:
                _vm.NudgeVolume(-5);
                break;
            case Key.M:
                _vm.MuteCommand.Execute(null);
                break;
            case Key.F:
                _vm.IsFullscreen = !_vm.IsFullscreen;
                break;
            case Key.PageUp:
                _vm.PreviousChapterCommand.Execute(null);
                break;
            case Key.PageDown:
                _vm.NextChapterCommand.Execute(null);
                break;
            case Key.OemOpenBrackets:
                _vm.AdjustPlaybackRate(-1);
                break;
            case Key.OemCloseBrackets:
                _vm.AdjustPlaybackRate(1);
                break;
            default:
                return;
        }
        e.Handled = true;
        ShowChrome();
        KickHideTimer();
    }
}
