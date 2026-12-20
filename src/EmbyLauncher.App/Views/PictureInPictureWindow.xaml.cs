using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.Views;

/// <summary>
/// Borderless floating Picture-in-Picture window sharing the in-app player's
/// VideoPlayerViewModel and LibVLC MediaPlayer. All PiP controls call the same
/// commands/scrub/volume methods as VideoPlayerView so playback position,
/// state and Emby session stay synchronized without recreating the player.
/// </summary>
public partial class PictureInPictureWindow : Window
{
    private readonly VideoPlayerViewModel _vm;
    private PipPinMode _pinMode;
    private bool _seeking;
    private bool _adjustingVolume;
    private bool _pointerDown;
    private bool _dragMoved;
    private Point _pressPoint;

    public PictureInPictureWindow(VideoPlayerViewModel vm, PipPinMode pinMode)
    {
        InitializeComponent();
        _vm = vm;
        _pinMode = pinMode;
        DataContext = vm;
        _vm.PropertyChanged += OnVmPropertyChanged;
        UpdatePinModeUi();
        UpdateTopmost();
    }

    public PipPinMode PinMode => _pinMode;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyAspectSize(place: true);
        UpdateTopmost();
        UpdatePinModeUi();
        Activate();
        Focus();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _vm.PropertyChanged -= OnVmPropertyChanged;
        if (_seeking) _vm.CancelScrub();
        if (_adjustingVolume) _vm.SetVolumeFraction(_vm.VolumeFraction);
        _seeking = false;
        _adjustingVolume = false;
        // Detach this VideoView before the service restores/re-attaches the main player surface.
        try { PipVideoView.MediaPlayer = null; } catch { /* window is closing */ }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VideoPlayerViewModel.IsPlaying) or nameof(VideoPlayerViewModel.IsPaused))
            UpdateTopmost();
        else if (e.PropertyName == nameof(VideoPlayerViewModel.VideoAspectRatio))
            ApplyAspectSize(place: false);
    }

    private void UpdateTopmost()
    {
        Topmost = PictureInPictureLayout.ShouldStayOnTop(_pinMode, _vm.IsPlaying, _vm.IsPaused);
    }

    private void UpdatePinModeUi()
    {
        if (PinModeButton is null) return;
        PinModeButton.Content = PictureInPictureLayout.PinModeLabel(_pinMode);
        PinModeButton.ToolTip = PictureInPictureLayout.PinModeLabel(_pinMode) + " — click to change pin mode";
    }

    private void ApplyAspectSize(bool place)
    {
        var area = SystemParameters.WorkArea;
        var ratio = PictureInPictureLayout.NormalizeAspectRatio(_vm.VideoAspectRatio);
        var (width, height) = PictureInPictureLayout.ComputeSize(ratio, area.Width, area.Height);
        if (!place && !double.IsNaN(Width) && Width >= MinWidth)
        {
            width = Width;
            height = Math.Round(width / ratio);
            var maxHeight = Math.Max(160, area.Height * 0.82);
            if (height > maxHeight)
            {
                height = maxHeight;
                width = Math.Round(height * ratio);
            }
        }
        Width = Math.Max(MinWidth, width);
        Height = Math.Max(MinHeight, height);
        if (place)
        {
            var (left, top) = PictureInPictureLayout.ComputeInitialPosition(
                Width, Height, area.Left, area.Top, area.Width, area.Height);
            Left = left;
            Top = top;
        }
        else
        {
            Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
    }

    private void OnPinModeClick(object sender, RoutedEventArgs e)
    {
        _pinMode = PictureInPictureLayout.NextPinMode(_pinMode);
        PictureInPictureService.SavePinMode(_pinMode);
        UpdatePinModeUi();
        UpdateTopmost();
        App.Logger?.Info("PiP", $"Pin mode changed to {_pinMode}.");
    }

    private void OnReturnClick(object sender, RoutedEventArgs e) => PictureInPictureService.Close();

    // ------------------------------------------------------ video click / drag

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
        _pointerDown = true;
        _dragMoved = false;
        _pressPoint = e.GetPosition(this);
        try { PipOverlay.CaptureMouse(); } catch { /* ignore */ }
        e.Handled = true;
    }

    private void OnOverlayMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pointerDown) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pointerDown = false;
            try { if (PipOverlay.IsMouseCaptured) PipOverlay.ReleaseMouseCapture(); } catch { /* ignore */ }
            return;
        }
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _pressPoint.X) <= 5 && Math.Abs(current.Y - _pressPoint.Y) <= 5) return;
        _pointerDown = false;
        _dragMoved = true;
        try { if (PipOverlay.IsMouseCaptured) PipOverlay.ReleaseMouseCapture(); } catch { /* ignore */ }
        try { DragMove(); } catch { /* mouse released before drag began */ }
        e.Handled = true;
    }

    private void OnOverlayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerDown) return;
        _pointerDown = false;
        try { if (PipOverlay.IsMouseCaptured) PipOverlay.ReleaseMouseCapture(); } catch { /* ignore */ }
        if (!_dragMoved) _vm.TogglePlayCommand.Execute(null);
        _dragMoved = false;
        e.Handled = true;
    }

    private void OnOverlayLostCapture(object sender, MouseEventArgs e)
    {
        _pointerDown = false;
    }

    private void OnControlsSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
        // Chrome area of the glass dock must never toggle play/pause or drag.
        e.Handled = true;
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider or Thumb or TextBox or ComboBox or ComboBoxItem) return true;
            source = System.Windows.Media.VisualTreeHelper.GetParent(source)
                     ?? LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    // ------------------------------------------------------------- timeline

    private void OnSeekMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.CanSeek || _vm.DurationTicks <= 0) return;
        _seeking = true;
        try { PipSeekBar.CaptureMouse(); } catch { /* ignore */ }
        _vm.BeginScrub();
        UpdateSeekFromMouse(e.GetPosition(PipSeekBar));
        e.Handled = true;
    }

    private void OnSeekMouseMove(object sender, MouseEventArgs e)
    {
        if (!_seeking) return;
        UpdateSeekFromMouse(e.GetPosition(PipSeekBar));
        e.Handled = true;
    }

    private void OnSeekMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        UpdateSeekFromMouse(e.GetPosition(PipSeekBar));
        EndSeek();
        if (PipSeekBar.IsMouseCaptured) PipSeekBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnSeekLostCapture(object sender, MouseEventArgs e)
    {
        if (_seeking) EndSeek();
    }

    private void UpdateSeekFromMouse(Point position)
    {
        var fraction = Math.Clamp(position.X / Math.Max(1, PipSeekBar.ActualWidth), 0, 1);
        _vm.ScrubTo(fraction);
    }

    private void EndSeek()
    {
        if (!_seeking) return;
        _seeking = false;
        _ = _vm.CommitScrubAsync();
    }

    // --------------------------------------------------------------- volume

    private void OnVolumeMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_vm.HasAudio) return;
        _adjustingVolume = true;
        try { PipVolumeBar.CaptureMouse(); } catch { /* ignore */ }
        UpdateVolumeFromMouse(e.GetPosition(PipVolumeBar));
        e.Handled = true;
    }

    private void OnVolumeMouseMove(object sender, MouseEventArgs e)
    {
        if (!_adjustingVolume) return;
        UpdateVolumeFromMouse(e.GetPosition(PipVolumeBar));
        e.Handled = true;
    }

    private void OnVolumeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_adjustingVolume) return;
        UpdateVolumeFromMouse(e.GetPosition(PipVolumeBar));
        EndVolume();
        if (PipVolumeBar.IsMouseCaptured) PipVolumeBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnVolumeLostCapture(object sender, MouseEventArgs e)
    {
        if (_adjustingVolume) EndVolume();
    }

    private void UpdateVolumeFromMouse(Point position)
    {
        var fraction = Math.Clamp(position.X / Math.Max(1, PipVolumeBar.ActualWidth), 0, 1);
        _vm.SetVolumePreview(fraction);
    }

    private void EndVolume()
    {
        if (!_adjustingVolume) return;
        _adjustingVolume = false;
        _ = _vm.CommitVolumeFractionAsync(_vm.VolumeFraction);
    }

    // -------------------------------------------------------------- keyboard

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                PictureInPictureService.Close();
                break;
            case Key.Space:
            case Key.K:
                _vm.TogglePlayCommand.Execute(null);
                break;
            case Key.Left:
                _ = _vm.SeekRelativeTicksAsync(-TimeSpan.FromSeconds(10).Ticks);
                break;
            case Key.Right:
                _ = _vm.SeekRelativeTicksAsync(TimeSpan.FromSeconds(10).Ticks);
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
            default:
                return;
        }
        e.Handled = true;
    }
}
