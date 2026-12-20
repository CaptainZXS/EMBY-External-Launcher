using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace EmbyLauncher.App.Controls;

/// <summary>
/// A single-line title that stays still when it fits and marquees smoothly when
/// it overflows. The animation is purely a RenderTransform (no layout changes),
/// pauses at both ends, stops while an ancestor is scrolling, and is torn down
/// when the element leaves the visual tree.
/// </summary>
public sealed class MarqueeTextBlock : TextBlock
{
    public static readonly DependencyProperty IsMarqueeEnabledProperty =
        DependencyProperty.Register(nameof(IsMarqueeEnabled), typeof(bool), typeof(MarqueeTextBlock),
            new PropertyMetadata(true, OnMarqueeEnabledChanged));

    private const double PixelsPerSecond = 42.0;
    private const double EdgePauseSeconds = 1.1;

    private readonly DispatcherTimer _scrollRestartTimer;
    private readonly List<ScrollViewer> _scrollViewers = new();
    private TranslateTransform? _transform;
    private bool _loaded;
    private bool _animating;
    private bool _isScrolling;
    private bool _evaluatePending;

    public MarqueeTextBlock()
    {
        ClipToBounds = true;
        TextWrapping = TextWrapping.NoWrap;
        TextTrimming = TextTrimming.CharacterEllipsis;
        _scrollRestartTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _scrollRestartTimer.Tick += (_, _) =>
        {
            _scrollRestartTimer.Stop();
            _isScrolling = false;
            ScheduleEvaluate();
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => ScheduleEvaluate();
        DataContextChanged += (_, _) => ScheduleEvaluate();
        // TextBlock seals OnPropertyChanged; observe the Text DP via its descriptor.
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(TextProperty, typeof(TextBlock))
            .AddValueChanged(this, (_, _) => { if (IsLoaded) ScheduleEvaluate(); });
    }

    public bool IsMarqueeEnabled
    {
        get => (bool)GetValue(IsMarqueeEnabledProperty);
        set => SetValue(IsMarqueeEnabledProperty, value);
    }

    private static void OnMarqueeEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarqueeTextBlock marquee) marquee.ScheduleEvaluate();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        AttachScrollViewers();
        ScheduleEvaluate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _scrollRestartTimer.Stop();
        DetachScrollViewers();
        StopAnimation();
    }

    private void AttachScrollViewers()
    {
        DetachScrollViewers();
        DependencyObject? current = this;
        while (current is not null)
        {
            current = VisualTreeHelper.GetParent(current);
            if (current is ScrollViewer viewer)
            {
                _scrollViewers.Add(viewer);
                viewer.ScrollChanged += OnScrollChanged;
            }
        }
    }

    private void DetachScrollViewers()
    {
        foreach (var viewer in _scrollViewers)
            viewer.ScrollChanged -= OnScrollChanged;
        _scrollViewers.Clear();
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _isScrolling = true;
        StopAnimation();
        _scrollRestartTimer.Stop();
        _scrollRestartTimer.Start();
    }

    private void ScheduleEvaluate()
    {
        if (_evaluatePending) return;
        _evaluatePending = true;
        var dispatcher = Dispatcher;
        if (dispatcher is null) { _evaluatePending = false; return; }
        dispatcher.BeginInvoke(new Action(() =>
        {
            _evaluatePending = false;
            Evaluate();
        }), DispatcherPriority.Loaded);
    }

    private void Evaluate()
    {
        if (!_loaded || _isScrolling || !IsVisible || !IsMarqueeEnabled)
        {
            StopAnimation();
            return;
        }
        var available = ActualWidth;
        if (available <= 1 || string.IsNullOrEmpty(Text))
        {
            StopAnimation();
            return;
        }

        double textWidth;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var formatted = new FormattedText(
                Text, CultureInfo.CurrentUICulture, FlowDirection,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                FontSize, Foreground, dpi);
            textWidth = formatted.WidthIncludingTrailingWhitespace;
        }
        catch
        {
            StopAnimation();
            return;
        }

        if (textWidth <= available + 0.5)
        {
            StopAnimation();
            return;
        }

        var overflow = textWidth - available + 6;
        _transform ??= new TranslateTransform();
        if (!ReferenceEquals(RenderTransform, _transform)) RenderTransform = _transform;
        RenderTransformOrigin = new Point(0, 0.5);
        TextTrimming = TextTrimming.None;

        var moveSeconds = Math.Clamp(overflow / PixelsPerSecond, 1.6, 14.0);
        var move = TimeSpan.FromSeconds(moveSeconds);
        var pause = TimeSpan.FromSeconds(EdgePauseSeconds);
        var total = TimeSpan.FromSeconds(pause.TotalSeconds * 2 + move.TotalSeconds * 2);

        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(total),
            RepeatBehavior = RepeatBehavior.Forever,
            FillBehavior = FillBehavior.HoldEnd
        };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(pause)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(pause + move)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(-overflow, KeyTime.FromTimeSpan(pause + move + pause)));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(total)));

        _transform.BeginAnimation(TranslateTransform.XProperty, animation, HandoffBehavior.SnapshotAndReplace);
        _animating = true;
    }

    private void StopAnimation()
    {
        if (_transform is not null)
        {
            _transform.BeginAnimation(TranslateTransform.XProperty, null);
            _transform.X = 0;
        }
        if (_animating || RenderTransform is not null)
        {
            RenderTransform = null;
            TextTrimming = TextTrimming.CharacterEllipsis;
        }
        _animating = false;
    }
}
