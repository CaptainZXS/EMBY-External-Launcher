using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EmbyLauncher.App.ViewModels;

namespace EmbyLauncher.App.Views;

public partial class VideoPlayerView : UserControl
{
    private static readonly TimeSpan AutoHideDelay = TimeSpan.FromMilliseconds(2600);
    private const double VolumeSliderWidth = 112;

    private readonly VideoPlayerViewModel _vm;
    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _feedbackTimer;
    private readonly DispatcherTimer _clickTimer;
    private bool _seeking;
    private bool _adjustingVolume;
    private bool _volumeExpanded;
    private bool _mouseOverControls;
    private bool _controlsVisible = true;
    private int _chromeVersion;
    private int _feedbackVersion;
    private bool _syncingChapter;
    private bool _pipWasActive;
    private bool _lastPlaying;
    private bool _lastPaused;
    private bool _subscribed;

    public VideoPlayerView(VideoPlayerViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;

        _hideTimer = new DispatcherTimer { Interval = AutoHideDelay };
        _hideTimer.Tick += (_, _) => HideControlsIfIdle();

        _feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        _feedbackTimer.Tick += (_, _) => HidePlaybackFeedback();

        _clickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _clickTimer.Tick += async (_, _) => await OnVideoSingleClickAsync();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _subscribed = true;
        }
        _pipWasActive = _vm.IsPictureInPictureActive;
        if (_pipWasActive) DetachVideoSurface();
        else VideoSurface.MediaPlayer = _vm.MediaPlayer;
        _lastPlaying = _vm.IsPlaying && !_vm.IsPaused;
        _lastPaused = _vm.IsPaused;
        PlaybackFeedback.Visibility = Visibility.Collapsed;
        PlaybackFeedback.Opacity = 0;
        CenterPlayButton.Opacity = 1;
        OverlayRoot.Focus();
        Focus();
        UpdateFrameLayout();
        ShowChrome(animate: false);
        KickHideTimer();
        SyncChapterSelection();
        UpdateChapterMarkers();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hideTimer.Stop();
        _feedbackTimer.Stop();
        _clickTimer.Stop();
        if (_subscribed)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _subscribed = false;
        }
        if (_seeking) _vm.CancelScrub();
        if (_adjustingVolume) _vm.SetVolumeFraction(_vm.VolumeFraction);
        _seeking = false;
        _adjustingVolume = false;
        SettingsPanel.BeginAnimation(OpacityProperty, null);
        SettingsPanel.Visibility = Visibility.Collapsed;
        _vm.CloseMenus();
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

        if (e.PropertyName is nameof(VideoPlayerViewModel.CurrentChapterIndex)
            or nameof(VideoPlayerViewModel.HasChapters)
            or nameof(VideoPlayerViewModel.DurationTicks))
        {
            SyncChapterSelection();
            UpdateChapterMarkers();
        }

        if (e.PropertyName == nameof(VideoPlayerViewModel.IsSettingsPanelOpen))
        {
            if (_vm.IsSettingsPanelOpen) AnimateSettingsPanelIn();
            else AnimateSettingsPanelOut();
        }

        if (e.PropertyName is nameof(VideoPlayerViewModel.IsSettingsPanelOpen)
            or nameof(VideoPlayerViewModel.IsFilterPanelOpen)
            or nameof(VideoPlayerViewModel.HasOpenMenu))
        {
            // An open settings panel/filter suspends auto-hide until dismissed.
            if (_vm.HasOpenMenu)
            {
                _hideTimer.Stop();
                ShowChrome();
            }
            else
            {
                KickHideTimer();
            }
        }

        if (e.PropertyName == nameof(VideoPlayerViewModel.ShowLoading))
            AnimateTransitionVeil(_vm.ShowLoading ? 1 : 0, _vm.ShowLoading ? 160 : 260);

        if (e.PropertyName is nameof(VideoPlayerViewModel.IsPlaying) or nameof(VideoPlayerViewModel.IsPaused))
        {
            UpdatePlaybackFeedback();
            SyncChromeToPlaybackState();
            return;
        }

        if (e.PropertyName is nameof(VideoPlayerViewModel.HasError)
            or nameof(VideoPlayerViewModel.ShowLoading)
            or nameof(VideoPlayerViewModel.ShowPausedPlay))
        {
            SyncChromeToPlaybackState();
        }
    }

    // ------------------------------------------------------ edge-to-edge stage

    private void OnPlayerSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFrameLayout();

    /// <summary>
    /// The player occupies the entire application window. No margins, borders,
    /// rounded mask or fixed 16:9 frame are applied; LibVLC renders the video
    /// inside this surface preserving its own aspect ratio.
    /// </summary>
    private void UpdateFrameLayout()
    {
        VideoFrame.Width = double.NaN;
        VideoFrame.Height = double.NaN;
        VideoFrame.HorizontalAlignment = HorizontalAlignment.Stretch;
        VideoFrame.VerticalAlignment = VerticalAlignment.Stretch;
        VideoFrame.Margin = new Thickness(0);
        VideoSurface.Width = double.NaN;
        VideoSurface.Height = double.NaN;
        VideoSurface.HorizontalAlignment = HorizontalAlignment.Stretch;
        VideoSurface.VerticalAlignment = VerticalAlignment.Stretch;
        VideoSurface.Margin = new Thickness(0);
    }

    // ------------------------------------------------------ settings panel animation

    private void AnimateSettingsPanelIn()
    {
        _hideTimer.Stop();
        ShowChrome();
        SettingsPanel.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SettingsPanel.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        SettingsPanelTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(26, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
    }

    private void AnimateSettingsPanelOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_vm.IsSettingsPanelOpen) return;
            SettingsPanel.BeginAnimation(OpacityProperty, null);
            SettingsPanelTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SettingsPanel.Opacity = 0;
            SettingsPanel.Visibility = Visibility.Collapsed;
        };
        SettingsPanel.BeginAnimation(OpacityProperty, fade);
        SettingsPanelTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, 22, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
    }

    private void OnSettingsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSettingsPanelOpen)
        {
            _vm.IsSettingsPanelOpen = false;
            ShowChrome();
            KickHideTimer();
            return;
        }
        _vm.IsSettingsPanelOpen = true;
        ScrollSettingsTo(null);
        ShowChrome();
    }

    private void OnAudioButtonClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsSettingsPanelOpen) _vm.IsSettingsPanelOpen = true;
        ScrollSettingsTo(AudioTrackList);
        ShowChrome();
    }

    private void OnSubtitlesButtonClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsSettingsPanelOpen) _vm.IsSettingsPanelOpen = true;
        ScrollSettingsTo(SubtitleTrackList);
        ShowChrome();
    }

    private void OnCloseSettingsClick(object sender, RoutedEventArgs e)
    {
        _vm.IsSettingsPanelOpen = false;
        ShowChrome();
        KickHideTimer();
    }

    private void ScrollSettingsTo(FrameworkElement? target)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_vm.IsSettingsPanelOpen) return;
            if (target is null) SettingsScroll.ScrollToTop();
            else target.BringIntoView();
        }));
    }

    private void CloseSettingsPanelIfOpen()
    {
        if (_vm.HasOpenMenu) _vm.CloseMenus();
    }

    // ------------------------------------------------------ chapter markers

    private void OnSeekHostSizeChanged(object sender, SizeChangedEventArgs e) => UpdateChapterMarkers();

    private void UpdateChapterMarkers()
    {
        ChapterMarkersCanvas.Children.Clear();
        if (_vm.DurationTicks <= 0 || _vm.Chapters.Count == 0) return;
        var width = SeekHost.ActualWidth;
        if (width <= 1) return;
        ChapterMarkersCanvas.Width = width;
        foreach (var chapter in _vm.Chapters)
        {
            var ticks = chapter.StartTicks;
            if (ticks <= 0 || ticks >= _vm.DurationTicks) continue;
            var x = Math.Clamp(ticks / (double)_vm.DurationTicks * width, 0, width);
            var tick = new Border
            {
                Width = 2,
                Height = 10,
                CornerRadius = new CornerRadius(1),
                Background = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(tick, x - 1);
            Canvas.SetTop(tick, 9);
            ChapterMarkersCanvas.Children.Add(tick);
        }
    }

    // ------------------------------------------------------ play/pause feedback

    private void SyncChromeToPlaybackState()
    {
        if (_vm.HasError || _vm.ShowLoading || _vm.IsPaused || !_vm.IsPlaying)
        {
            _hideTimer.Stop();
            ShowChrome();
            return;
        }
        ShowChrome();
        KickHideTimer();
    }

    private void UpdatePlaybackFeedback()
    {
        var playing = _vm.IsPlaying && !_vm.IsPaused && !_vm.ShowLoading && !_vm.HasError;
        var paused = _vm.IsPaused && !_vm.ShowLoading && !_vm.HasError;
        if (playing && !_lastPlaying)
            ShowPlaybackFeedback("▶");
        else if (paused && !_lastPaused)
            ShowPlaybackFeedback("⏸");
        _lastPlaying = playing;
        _lastPaused = paused;
    }

    /// <summary>Brief animated play/pause confirmation that fades away automatically.</summary>
    private void ShowPlaybackFeedback(string glyph)
    {
        _feedbackVersion++;
        var version = _feedbackVersion;
        PlaybackFeedbackGlyph.Text = glyph;
        _feedbackTimer.Stop();
        PlaybackFeedback.Visibility = Visibility.Visible;
        CenterPlayButton.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PlaybackFeedback.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(90)) { EasingFunction = ease });
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.86, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.86, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });

        _feedbackTimer.Interval = TimeSpan.FromMilliseconds(520);
        if (version == _feedbackVersion) _feedbackTimer.Start();
    }

    private void HidePlaybackFeedback()
    {
        _feedbackTimer.Stop();
        var version = _feedbackVersion;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (version != _feedbackVersion) return;
            PlaybackFeedback.Visibility = Visibility.Collapsed;
            PlaybackFeedback.BeginAnimation(OpacityProperty, null);
            PlaybackFeedback.Opacity = 0;
            CenterPlayButton.Opacity = 1;
        };
        PlaybackFeedback.BeginAnimation(OpacityProperty, fade);
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1, 1.05, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        PlaybackFeedbackScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1, 1.05, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
    }

    /// <summary>Fade the full-screen veil so previous/next changes feel continuous.</summary>
    private void AnimateTransitionVeil(double targetOpacity, int milliseconds)
    {
        var animation = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
        };
        TransitionVeil.BeginAnimation(OpacityProperty, animation);
    }

    // ------------------------------------------------------ queue filter / PiP

    private void OnFilteredQueueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;
        if (FilteredQueueBox.SelectedItem is QueueVideoOption option)
        {
            _vm.PlayFilteredItemCommand.Execute(option);
            e.Handled = true;
        }
    }

    private async void OnFilteredQueueKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || FilteredQueueBox.SelectedItem is not QueueVideoOption option) return;
        await _vm.PlayFromFilteredQueueAsync(option.Item);
        e.Handled = true;
    }

    private void DetachVideoSurface()
    {
        try { VideoSurface.MediaPlayer = null; }
        catch (Exception ex) { App.Logger?.Debug("Player", $"PiP video detach skipped: {ex.Message}"); }
    }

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

    // ------------------------------------------------------ auto-hide chrome

    private bool ShouldKeepChromeVisible() =>
        _mouseOverControls || _seeking || _adjustingVolume || _volumeExpanded ||
        _vm.HasError || _vm.ShowLoading || _vm.HasOpenMenu || _vm.IsFilterPanelOpen ||
        _vm.IsPaused || !_vm.IsPlaying;

    private void KickHideTimer()
    {
        _hideTimer.Stop();
        if (ShouldKeepChromeVisible()) return;
        if (!_controlsVisible) return;
        _hideTimer.Start();
    }

    private void ShowChrome(bool animate = true)
    {
        if (_controlsVisible && animate)
        {
            // Already visible: never restart the fade (prevents flicker on mouse move).
            return;
        }

        _chromeVersion++;
        _controlsVisible = true;
        ControlsPanel.IsHitTestVisible = true;
        TopBar.IsHitTestVisible = true;
        OverlayRoot.Cursor = Cursors.Arrow;
        Cursor = Cursors.Arrow;

        if (animate)
        {
            var fade = new DoubleAnimation(1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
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
    }

    private void HideControlsIfIdle()
    {
        _hideTimer.Stop();
        if (ShouldKeepChromeVisible()) return;
        if (!_controlsVisible) return;

        var fadeVersion = _chromeVersion;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (fadeVersion != _chromeVersion) return;
            if (ShouldKeepChromeVisible()) return;
            if (!_controlsVisible) return;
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
        if (!_controlsVisible) ShowChrome();
        if (!_controlsVisible) return;
        KickHideTimer();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var origin = e.OriginalSource as DependencyObject;
        if (IsInteractiveSource(origin)) return;
        Focus();
        OverlayRoot.Focus();

        // Clicks on the settings panel surface itself never close it or toggle playback.
        if (IsDescendantOf(origin, SettingsPanel)) return;

        if (_vm.HasOpenMenu)
        {
            CloseSettingsPanelIfOpen();
            ShowChrome();
            KickHideTimer();
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            _clickTimer.Stop();
            _vm.IsFullscreen = !_vm.IsFullscreen;
            ShowChrome();
            KickHideTimer();
            e.Handled = true;
            return;
        }

        ShowChrome();
        KickHideTimer();
        if (_vm.HasMedia && !_vm.ShowLoading && !_vm.HasError)
        {
            // Short delay lets a double-click toggle fullscreen without also toggling playback.
            _clickTimer.Stop();
            _clickTimer.Start();
        }
        e.Handled = true;
    }

    private async Task OnVideoSingleClickAsync()
    {
        _clickTimer.Stop();
        if (_vm.HasMedia && !_vm.ShowLoading && !_vm.HasError)
            await _vm.TogglePlayAsync();
        ShowChrome();
        KickHideTimer();
    }

    // ------------------------------------------------------ invisible edge navigation

    private void OnPreviousEdgeClick(object sender, RoutedEventArgs e)
    {
        HandleEdgeNavigation(-1);
        e.Handled = true;
    }

    private void OnNextEdgeClick(object sender, RoutedEventArgs e)
    {
        HandleEdgeNavigation(1);
        e.Handled = true;
    }

    private void HandleEdgeNavigation(int delta)
    {
        // Edge zones never interrupt an open settings panel, loading state,
        // an error overlay or an in-flight switch. They reuse the same ordered
        // queue + Timeline Sync path as wheel and keyboard navigation.
        if (_vm.HasOpenMenu || _vm.ShowLoading || _vm.HasError || _vm.IsAdvancing) return;
        if (delta < 0 && !_vm.CanPreviousVideo) return;
        if (delta > 0 && !_vm.CanNextVideo) return;
        ShowChrome();
        KickHideTimer();
        if (delta < 0) _vm.PreviousVideoCommand.Execute(null);
        else _vm.NextVideoCommand.Execute(null);
    }

    private static bool IsDescendantOf(DependencyObject? source, DependencyObject ancestor)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, ancestor)) return true;
            source = VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider or TextBox or ComboBox or ComboBoxItem or ListBoxItem or ScrollViewer)
                return true;
            source = VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source);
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

    // ------------------------------------------------------ mouse wheel video navigation

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        // Never skip video while scrubbing, adjusting volume, using a menu/panel
        // or interacting with any control (timeline, lists, dock buttons).
        if (_seeking || _adjustingVolume || _mouseOverControls || _vm.HasOpenMenu || _vm.IsFilterPanelOpen)
            return;
        if (IsInteractiveSource(e.OriginalSource as DependencyObject)) return;

        if (_vm.TryNavigateWithWheel(e.Delta))
        {
            ShowChrome();
            KickHideTimer();
            e.Handled = true;
        }
    }

    // ------------------------------------------------------ timeline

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

    // ------------------------------------------------------ expandable volume

    private void OnVolumeAreaEnter(object sender, MouseEventArgs e)
    {
        _mouseOverControls = true;
        _hideTimer.Stop();
        ShowChrome();
        ExpandVolume();
    }

    private void OnVolumeAreaLeave(object sender, MouseEventArgs e)
    {
        if (_adjustingVolume) return;
        CollapseVolume();
        KickHideTimer();
    }

    private void ExpandVolume()
    {
        if (_volumeExpanded) return;
        _volumeExpanded = true;
        VolumeBar.IsHitTestVisible = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        VolumeBar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
        VolumeBar.BeginAnimation(WidthProperty,
            new DoubleAnimation(0, VolumeSliderWidth, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
        VolumePercent.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    private void CollapseVolume()
    {
        if (!_volumeExpanded || _adjustingVolume) return;
        _volumeExpanded = false;
        VolumeBar.IsHitTestVisible = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var widthAnimation = new DoubleAnimation(VolumeSliderWidth, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = ease
        };
        widthAnimation.Completed += (_, _) =>
        {
            if (_volumeExpanded) return;
            VolumeBar.BeginAnimation(WidthProperty, null);
            VolumeBar.Width = 0;
            VolumeBar.BeginAnimation(OpacityProperty, null);
            VolumeBar.Opacity = 0;
        };
        VolumeBar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
        VolumeBar.BeginAnimation(WidthProperty, widthAnimation);
        VolumePercent.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
    }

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
        _volumeExpanded = true;
        App.Logger?.Debug("Player", $"Commit volume fraction={_vm.VolumeFraction:0.###}");
        _ = _vm.CommitVolumeFractionAsync(_vm.VolumeFraction);
        if (!VolumeArea.IsMouseOver)
        {
            CollapseVolume();
        }
        KickHideTimer();
    }

    // ------------------------------------------------------ chapters

    private void OnChapterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingChapter || ChaptersBox.SelectedIndex < 0) return;
        _ = _vm.GoToChapterAsync(ChaptersBox.SelectedIndex);
        ShowChrome();
        KickHideTimer();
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

    // ------------------------------------------------------ keyboard

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (e.OriginalSource is ComboBox combo && combo.IsDropDownOpen) return;

        if (e.Key == Key.Escape)
        {
            if (_vm.HasOpenMenu)
            {
                _vm.CloseMenus();
            }
            else if (_vm.IsFullscreen)
            {
                _vm.IsFullscreen = false;
            }
            else
            {
                await _vm.CloseAsync();
            }
            e.Handled = true;
            return;
        }

        // While the settings panel is open, leave keyboard focus to its lists
        // and scroll viewer (Escape closes it).
        if (_vm.IsSettingsPanelOpen) return;

        if (e.OriginalSource is ButtonBase && e.Key is Key.Space or Key.Enter) return;
        if (e.OriginalSource is ComboBox && e.Key is Key.Space or Key.Up or Key.Down) return;

        // Configurable video-level Previous/Next shortcuts (Settings → Playback).
        if (_vm.TryHandleNavigationShortcut(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            ShowChrome();
            KickHideTimer();
            return;
        }

        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        switch (e.Key)
        {
            case Key.Space:
            case Key.K:
                _vm.TogglePlayCommand.Execute(null);
                break;
            case Key.Left:
                if (ctrl || alt) return;
                _ = _vm.SeekRelativeTicksAsync(-TimeSpan.FromSeconds(10).Ticks);
                break;
            case Key.Right:
                if (ctrl || alt) return;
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
