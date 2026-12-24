using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using Emby.ApiClient.Model;
using EmbyLauncher.App.Services;
using EmbyLauncher.App.Services.Internal;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Services;
using LibVLCSharp.Shared;
using RepeatMode = EmbyLauncher.Core.Models.RepeatMode;

namespace EmbyLauncher.App.ViewModels;

internal static class ArtistNames
{
    public static string Get(BaseItemDto item)
    {
        var names = (item.Artists ?? new List<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (names.Count == 0 && item.AlbumArtists is not null)
            names.AddRange(item.AlbumArtists.Select(a => a.Name).Where(n => !string.IsNullOrWhiteSpace(n)));
        return string.Join(", ", names);
    }
}

public sealed class TrackOption
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public override string ToString() => Name;
}

public sealed class ChapterOption
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public long StartTicks { get; set; }
    public string Timestamp { get; set; } = string.Empty;
    public string Display => string.IsNullOrWhiteSpace(Name)
        ? $"{Index + 1}. Chapter {Index + 1}  [{Timestamp}]"
        : $"{Index + 1}. {Name}  [{Timestamp}]";
    public override string ToString() => Display;
}

public sealed class QueueVideoOption
{
    public BaseItemDto Item { get; }
    public string Name => string.IsNullOrWhiteSpace(Item.Name) ? "(untitled)" : Item.Name!;
    public string DurationText => Item.RunTimeTicks is { } ticks && ticks > 0
        ? TimeSpan.FromTicks(ticks).ToString(@"hh\:mm\:ss") : "--:--";
    public string Meta => string.Join(" · ", new[]
    {
        Item.Type ?? string.Empty,
        DurationText,
        IsCurrent ? "Now playing" : string.Empty
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool IsCurrent { get; }

    public QueueVideoOption(BaseItemDto item, bool isCurrent)
    {
        Item = item;
        IsCurrent = isCurrent;
    }
}

public sealed class QueueTrack
{
    public BaseItemDto Item { get; }
    public string Title => Item.Name ?? "Untitled";
    public string Artist => ArtistNames.Get(Item);
    public string Duration => Item.RunTimeTicks is { } ticks
        ? TimeSpan.FromTicks(ticks).ToString(@"mm\:ss") : "--:--";
    public string? ImagePath { get; set; }

    public QueueTrack(BaseItemDto item) => Item = item;
}

/// <summary>Controls the dedicated in-app video player.</summary>
public sealed class VideoPlayerViewModel : ObservableObject
{
    private static readonly string[] RateLabels = { "0.5x", "0.75x", "1x", "1.25x", "1.5x", "2x" };

    private readonly AppPlaybackFacade _playback;
    private readonly PlaybackEngineRouter _router;
    private readonly LibVlcEngine _engine;
    private readonly MainViewModel _main;
    private readonly AppLogger _logger;

    private BaseItemDto? _item;
    private readonly List<BaseItemDto> _queue = new();
    private List<BaseItemDto>? _seriesEpisodes;
    private string? _seriesEpisodesKey;
    private string? _contextFolderId;
    private string? _contextFolderName;
    private readonly List<PlaybackChapter> _chapters = new();

    private string _title = "Video player";
    private string _subtitle = string.Empty;
    private string _errorText = string.Empty;
    private bool _hasError;
    private bool _canRetry;
    private PlaybackErrorInfo? _lastError;
    private string _playbackInfo = string.Empty;
    private long _positionTicks;
    private long _durationTicks;
    private bool _canSeek = true;
    private int _volume;
    private int _volumeBeforeMute;
    private bool _isMuted;
    private bool _hasAudio = true;
    private bool _isLoading;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _isFullscreen;
    private int _selectedAudio = -1;
    private int _selectedSubtitle = -1;
    private bool _isScrubbing;
    private double _scrubFraction;
    private int _currentChapterIndex = -1;
    private string _selectedPlaybackRate = "1x";
    private bool _isOpening;
    private long _openStatusEpoch;
    private bool _isAdvancing;
    private bool _lastForceTranscode;
    private PlaybackSource? _lastSource;
    private bool _nextVideoAvailable;
    private bool _previousVideoAvailable;
    private bool _isPictureInPictureActive;
    private BaseItemDto? _nextAdjacent;
    private BaseItemDto? _previousAdjacent;
    private bool _isFilterPanelOpen;
    private string _queueFilterText = string.Empty;
    private int _adjacentVersion;
    private bool _canLazyResolveQueue;

    public VideoPlayerViewModel(AppPlaybackFacade playback, PlaybackEngineRouter router,
        LibVlcEngine engine, MainViewModel main, AppLogger logger)
    {
        _playback = playback;
        _router = router;
        _engine = engine;
        _main = main;
        _logger = logger;
        _volume = (int)Math.Round(Math.Clamp(main.Settings.Current.Playback.DefaultVolume, 0f, 1f) * 100);
        _volume = Math.Clamp(_volume, 0, 100);
        _volumeBeforeMute = _volume > 0 ? _volume : 80;

        engine.UiStatusChanged += OnStatus;
        playback.Message += OnPlaybackMessage;

        TogglePlayCommand = new RelayCommand(_ => _ = TogglePlayAsync());
        StopCommand = new RelayCommand(_ => _ = StopAndCloseAsync());
        SeekCommand = new RelayCommand(p => Seek(p));
        VolumeCommand = new RelayCommand(p => SetVolume(p));
        MuteCommand = new RelayCommand(_ => _ = ToggleMuteAsync());
        FullscreenCommand = new RelayCommand(_ => IsFullscreen = !IsFullscreen);
        BackCommand = new RelayCommand(_ => _ = CloseAsync());
        SelectAudioCommand = new RelayCommand(p => _ = SelectAudioAsync(p));
        SelectSubtitleCommand = new RelayCommand(p => _ = SelectSubtitleAsync(p));
        PreviousVideoCommand = new RelayCommand(_ => _ = NavigateAdjacentAsync(-1), _ => CanPreviousVideo && !IsAdvancing);
        NextVideoCommand = new RelayCommand(_ => _ = NavigateAdjacentAsync(1), _ => CanNextVideo && !IsAdvancing);
        PreviousChapterCommand = new RelayCommand(_ => _ = PreviousChapterAsync(), _ => CanPreviousChapter);
        NextChapterCommand = new RelayCommand(_ => _ = NextChapterAsync(), _ => CanNextChapter);
        RetryCommand = new RelayCommand(_ => _ = RetryAsync(), _ => CanRetry);
        PictureInPictureCommand = new RelayCommand(_ => PictureInPictureService.Toggle(this),
            _ => IsPictureInPictureAvailable);
        ClearQueueFilterCommand = new RelayCommand(_ => QueueFilterText = string.Empty);
        PlayFilteredItemCommand = new RelayCommand(p => _ = PlayFromFilteredAsync(p));
        ToggleFilterPanelCommand = new RelayCommand(_ => IsFilterPanelOpen = !IsFilterPanelOpen);
    }

    public MediaPlayer MediaPlayer => _engine.Player;
    public ICommand TogglePlayCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand SeekCommand { get; }
    public ICommand VolumeCommand { get; }
    public ICommand MuteCommand { get; }
    public ICommand FullscreenCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand SelectAudioCommand { get; }
    public ICommand SelectSubtitleCommand { get; }
    public RelayCommand PreviousVideoCommand { get; }
    public RelayCommand NextVideoCommand { get; }
    public RelayCommand PreviousChapterCommand { get; }
    public RelayCommand NextChapterCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand PictureInPictureCommand { get; }
    public RelayCommand ClearQueueFilterCommand { get; }
    public RelayCommand PlayFilteredItemCommand { get; }
    public RelayCommand ToggleFilterPanelCommand { get; }

    public string Title { get => _title; set => Set(ref _title, value); }
    public BaseItemDto? CurrentItem => _item;
    public bool HasMedia => _item is not null;

    /// <summary>Name of the folder/series context that Previous/Next navigates through.</summary>
    public string PlaybackContextName => _contextFolderName ?? string.Empty;
    public string PlaybackContextToolTip => string.IsNullOrWhiteSpace(PlaybackContextName)
        ? "Previous / next video in this folder"
        : $"Previous / next video in {PlaybackContextName}";
    public string PlaybackContextDisplayName => string.IsNullOrWhiteSpace(_contextFolderName)
        ? "current folder" : _contextFolderName;

    /// <summary>
    /// PiP belongs to the built-in player only. When playback is handed off to
    /// an external player (PotPlayer, VLC, etc.) that player owns its window, so
    /// Picture-in-Picture is unavailable and its button is hidden.
    /// </summary>
    public bool IsPictureInPictureAvailable =>
        HasMedia && _main.Connection?.Playback?.IsExternalPlayback != true;

    public bool IsPictureInPictureActive
    {
        get => _isPictureInPictureActive;
        internal set
        {
            if (!Set(ref _isPictureInPictureActive, value)) return;
            OnPropertyChanged(nameof(PictureInPictureButtonLabel));
        }
    }

    public string PictureInPictureButtonLabel => IsPictureInPictureActive ? "Exit PiP" : "PiP";

    /// <summary>Real source aspect ratio (width / height), used by the PiP window.</summary>
    public double VideoAspectRatio
    {
        get
        {
            var track = _lastSource?.VideoTrack;
            if (track?.Width is > 0 && track.Height is > 0)
                return (double)track.Width.Value / track.Height.Value;
            var stream = _item?.MediaSources?.FirstOrDefault()?.MediaStreams?
                .FirstOrDefault(s => s.Type == MediaStreamType.Video && s.Width is > 0 && s.Height is > 0);
            if (stream?.Width is > 0 && stream.Height is > 0)
                return (double)stream.Width.Value / stream.Height.Value;
            return 16.0 / 9.0;
        }
    }

    /// <summary>True while a Previous/Next switch is opening; input is ignored to prevent overlap.</summary>
    public bool IsAdvancing
    {
        get => _isAdvancing;
        private set
        {
            if (!Set(ref _isAdvancing, value)) return;
            PreviousVideoCommand.RaiseCanExecuteChanged();
            NextVideoCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(IsBusySwitching));
        }
    }
    public bool IsBusySwitching => IsAdvancing || ShowLoading;

    private bool _isSettingsPanelOpen;
    private readonly WheelNavigationAccumulator _wheelAccumulator = new();

    /// <summary>True while the immersive settings panel or inline filter is open (auto-hide suspended).</summary>
    public bool HasOpenMenu => _isSettingsPanelOpen || IsFilterPanelOpen;

    /// <summary>Immersive settings panel overlay (audio, subtitles, speed, Timeline Sync, queue, chapters).</summary>
    public bool IsSettingsPanelOpen
    {
        get => _isSettingsPanelOpen;
        set
        {
            if (!Set(ref _isSettingsPanelOpen, value)) return;
            OnPropertyChanged(nameof(HasOpenMenu));
        }
    }

    /// <summary>Shows the stream/codec summary in the settings panel when enabled in Settings → Playback.</summary>
    public bool ShowPlayerControlsInfo => _main.Settings.Current.Playback.ShowPlayerControlsInfo;

    public void CloseMenus()
    {
        IsSettingsPanelOpen = false;
        IsFilterPanelOpen = false;
    }

    /// <summary>
    /// Mouse-wheel video navigation. Returns true when the wheel event was
    /// consumed (including accumulation between notches); false when wheel
    /// navigation is disabled so the caller can let the event bubble.
    /// </summary>
    public bool TryNavigateWithWheel(int delta)
    {
        if (delta == 0 || _item is null) return false;
        var prefs = _main.Settings.Current.Playback;
        if (!prefs.WheelNavigationEnabled) return false;
        if (IsSettingsPanelOpen || IsFilterPanelOpen || _isOpening || IsAdvancing) return true;

        var direction = _wheelAccumulator.Push(delta, prefs.WheelDirection,
            prefs.WheelSensitivity, DateTime.UtcNow);
        if (direction == 0) return true;

        if (direction > 0)
        {
            if (CanNextVideo) NextVideoCommand.Execute(null);
        }
        else if (CanPreviousVideo)
        {
            PreviousVideoCommand.Execute(null);
        }
        return true;
    }

    /// <summary>
    /// Configurable keyboard video navigation (Settings → Playback). Returns
    /// true when the gesture matched and was handled. Chapter navigation is
    /// intentionally independent and remains on PageUp / PageDown.
    /// </summary>
    public bool TryHandleNavigationShortcut(System.Windows.Input.Key key,
        System.Windows.Input.ModifierKeys modifiers)
    {
        var prefs = _main.Settings.Current.Playback;
        if (!prefs.PlayerKeyboardNavigationEnabled) return false;
        if (ShortcutService.TryParseGesture(prefs.PreviousVideoShortcut, out var previous) &&
            previous.Key == key && previous.Modifiers == modifiers)
        {
            if (CanPreviousVideo) PreviousVideoCommand.Execute(null);
            return true;
        }
        if (ShortcutService.TryParseGesture(prefs.NextVideoShortcut, out var next) &&
            next.Key == key && next.Modifiers == modifiers)
        {
            if (CanNextVideo) NextVideoCommand.Execute(null);
            return true;
        }
        return false;
    }

    public string PlayPauseGlyph => !IsPlaying || IsPaused ? "▶" : "⏸";
    public string MuteGlyph => IsMuted || Volume == 0 ? "🔇" : "🔊";

    /// <summary>Re-evaluate PiP availability after external playback was requested.</summary>
    public void NotifyExternalPlaybackChanged()
    {
        OnPropertyChanged(nameof(IsPictureInPictureAvailable));
        PictureInPictureCommand.RaiseCanExecuteChanged();
        if (!IsPictureInPictureAvailable && IsPictureInPictureActive)
            PictureInPictureService.Close();
    }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string ErrorText
    {
        get => _errorText;
        set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); }
    }
    public bool HasError => _hasError && !string.IsNullOrWhiteSpace(_errorText);
    public bool CanRetry
    {
        get => _canRetry;
        private set { if (Set(ref _canRetry, value)) RetryCommand.RaiseCanExecuteChanged(); }
    }
    public string PlaybackInfo { get => _playbackInfo; set => Set(ref _playbackInfo, value); }

    public long PositionTicks
    {
        get => _positionTicks;
        private set
        {
            if (!Set(ref _positionTicks, value)) return;
            RaisePositionProperties();
            UpdateChapterTracking();
        }
    }
    public long DurationTicks
    {
        get => _durationTicks;
        private set
        {
            if (!Set(ref _durationTicks, value)) return;
            RaisePositionProperties();
            UpdateChapterTracking();
        }
    }
    public bool CanSeek { get => _canSeek; private set => Set(ref _canSeek, value); }

    public double PositionFraction => _isScrubbing
        ? _scrubFraction
        : DurationTicks > 0 ? Math.Clamp((double)PositionTicks / DurationTicks, 0, 1) : 0;
    public string PositionText => TimeSpan.FromTicks(Math.Max(0, PositionTicks)).ToString(@"hh\:mm\:ss");
    public string DurationText => DurationTicks > 0
        ? TimeSpan.FromTicks(DurationTicks).ToString(@"hh\:mm\:ss")
        : "--:--";
    public string SeekPreviewText => _isScrubbing
        ? TimeSpan.FromTicks((long)(DurationTicks * Math.Clamp(_scrubFraction, 0, 1))).ToString(@"hh\:mm\:ss")
        : string.Empty;
    public bool IsSeekPreviewVisible => _isScrubbing;

    private void RaisePositionProperties()
    {
        OnPropertyChanged(nameof(PositionFraction));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(SeekPreviewText));
        OnPropertyChanged(nameof(IsSeekPreviewVisible));
        OnPropertyChanged(nameof(NextVideoStartText));
        OnPropertyChanged(nameof(PreviousVideoStartText));
        OnPropertyChanged(nameof(NextVideoOverlayToolTip));
        OnPropertyChanged(nameof(PreviousVideoOverlayToolTip));
        OnPropertyChanged(nameof(HasNextPreview));
        OnPropertyChanged(nameof(HasPreviousPreview));
        OnPropertyChanged(nameof(TimelineSyncHelperText));
    }

    // ---------------------------------------------- timeline sync / preview

    /// <summary>
    /// Whether the current playback percentage is preserved when switching
    /// videos (persisted as Playback.TimelineSync). Changing it takes effect on
    /// the next Previous/Next switch immediately.
    /// </summary>
    public bool IsTimelineSyncEnabled
    {
        get => _main.Settings.Current.Playback.TimelineSync;
        set
        {
            if (_main.Settings.Current.Playback.TimelineSync == value) return;
            var previous = _main.Settings.Current.Playback.TimelineSync;
            _main.Settings.Current.Playback.TimelineSync = value;
            var save = _main.Settings.Save();
            if (!save.Success)
            {
                _main.Settings.Current.Playback.TimelineSync = previous;
                _logger.Warning("Playback", "Could not save Timeline Sync preference: " + save.Error);
                _main.ShowToast("Could not save Timeline Sync preference.");
                OnPropertyChanged();
                return;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(TimelineSyncStateText));
            OnPropertyChanged(nameof(TimelineSyncButtonText));
            OnPropertyChanged(nameof(TimelineSyncHelperText));
            OnPropertyChanged(nameof(NextVideoStartText));
            OnPropertyChanged(nameof(PreviousVideoStartText));
            OnPropertyChanged(nameof(NextVideoOverlayToolTip));
            OnPropertyChanged(nameof(PreviousVideoOverlayToolTip));
            OnPropertyChanged(nameof(HasNextPreview));
            OnPropertyChanged(nameof(HasPreviousPreview));
            OnPropertyChanged(nameof(FilterButtonLabel));
            OnPropertyChanged(nameof(TimelineSyncButtonText));
        }
    }
    public string TimelineSyncStateText => IsTimelineSyncEnabled ? "On" : "Off";
    public string TimelineSyncButtonText => $"Timeline Sync · {TimelineSyncStateText}";
    public string TimelineSyncHelperText => IsTimelineSyncEnabled
        ? "Preserves current playback % when switching videos"
        : "Next/Previous start at normal start or resume position";

    private long NextTargetTicks => _nextAdjacent is null
        ? 0
        : PlaybackPositionSync.ClampSeekTarget(
            PlaybackPositionSync.CalculateTargetTicks(
                PlaybackPositionSync.CaptureFraction(PositionTicks, DurationTicks),
                _nextAdjacent.RunTimeTicks ?? 0),
            _nextAdjacent.RunTimeTicks ?? 0);

    private long PreviousTargetTicks => _previousAdjacent is null
        ? 0
        : PlaybackPositionSync.ClampSeekTarget(
            PlaybackPositionSync.CalculateTargetTicks(
                PlaybackPositionSync.CaptureFraction(PositionTicks, DurationTicks),
                _previousAdjacent.RunTimeTicks ?? 0),
            _previousAdjacent.RunTimeTicks ?? 0);

    private static string FormatSyncTime(long ticks) =>
        TimeSpan.FromTicks(Math.Max(0, ticks)).ToString(@"hh\:mm\:ss");

    /// <summary>Live calculated start time of the next video when Timeline Sync is on.</summary>
    public string NextVideoStartText
    {
        get
        {
            if (_nextAdjacent is null) return string.Empty;
            if (!IsTimelineSyncEnabled) return "Next starts normally";
            var target = NextTargetTicks;
            if (target <= 0) return "Next at start";
            var percent = (int)Math.Round(PositionFraction * 100);
            return $"Next starts at {FormatSyncTime(target)} · {percent}%";
        }
    }

    public string PreviousVideoStartText
    {
        get
        {
            if (_previousAdjacent is null) return string.Empty;
            if (!IsTimelineSyncEnabled) return "Previous starts normally";
            var target = PreviousTargetTicks;
            if (target <= 0) return "Previous at start";
            var percent = (int)Math.Round(PositionFraction * 100);
            return $"Previous starts at {FormatSyncTime(target)} · {percent}%";
        }
    }

    public string NextVideoOverlayToolTip
    {
        get
        {
            var baseText = string.IsNullOrWhiteSpace(PlaybackContextToolTip)
                ? "Next video (Ctrl+Right)" : PlaybackContextToolTip + " (Ctrl+Right)";
            var preview = NextVideoStartText;
            return string.IsNullOrWhiteSpace(preview) ? baseText : baseText + "\n" + preview;
        }
    }
    public bool HasNextPreview => !string.IsNullOrWhiteSpace(NextVideoStartText);
    public bool HasPreviousPreview => !string.IsNullOrWhiteSpace(PreviousVideoStartText);

    public string PreviousVideoOverlayToolTip
    {
        get
        {
            var baseText = string.IsNullOrWhiteSpace(PlaybackContextToolTip)
                ? "Previous video (Ctrl+Left)" : PlaybackContextToolTip + " (Ctrl+Left)";
            var preview = PreviousVideoStartText;
            return string.IsNullOrWhiteSpace(preview) ? baseText : baseText + "\n" + preview;
        }
    }

    private void RefreshAdjacentPreview()
    {
        OnPropertyChanged(nameof(NextVideoStartText));
        OnPropertyChanged(nameof(PreviousVideoStartText));
        OnPropertyChanged(nameof(NextVideoOverlayToolTip));
        OnPropertyChanged(nameof(PreviousVideoOverlayToolTip));
        OnPropertyChanged(nameof(HasNextPreview));
        OnPropertyChanged(nameof(HasPreviousPreview));
    }

    // ---------------------------------------------- queue filter panel

    public bool IsFilterPanelOpen
    {
        get => _isFilterPanelOpen;
        set
        {
            if (!Set(ref _isFilterPanelOpen, value)) return;
            OnPropertyChanged(nameof(FilterButtonLabel));
            OnPropertyChanged(nameof(FilterPanelVisibility));
            OnPropertyChanged(nameof(HasOpenMenu));
        }
    }
    public string FilterButtonLabel => IsFilterPanelOpen ? "Filter ▲" : "Filter ▼";
    public System.Windows.Visibility FilterPanelVisibility =>
        IsFilterPanelOpen ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string QueueFilterText
    {
        get => _queueFilterText;
        set
        {
            if (!Set(ref _queueFilterText, value ?? string.Empty)) return;
            RefreshFilteredQueue();
            // The filter narrows the actual navigation queue, so Previous/Next
            // availability and Timeline Sync previews follow the filtered view.
            _ = UpdateAdjacentStateAsync();
        }
    }

    public ObservableCollection<QueueVideoOption> FilteredQueue { get; } = new();
    public int QueueFilterMatchCount => FilteredQueue.Count;
    public bool HasQueueFilter => !string.IsNullOrWhiteSpace(QueueFilterText);
    public string QueueFilterSummary => _queue.Count == 0
        ? "No folder context"
        : HasQueueFilter
            ? $"{FilteredQueue.Count} of {_queue.Count} in {PlaybackContextDisplayName} match"
            : $"{_queue.Count} video(s) in {PlaybackContextDisplayName}";

    private void RefreshFilteredQueue()
    {
        FilteredQueue.Clear();
        foreach (var item in PlaybackOrdering.FilterByTitle(_queue, QueueFilterText))
        {
            var isCurrent = _item is not null && SameItemId(item.Id, _item.Id);
            FilteredQueue.Add(new QueueVideoOption(item, isCurrent));
        }
        OnPropertyChanged(nameof(QueueFilterMatchCount));
        OnPropertyChanged(nameof(HasQueueFilter));
        OnPropertyChanged(nameof(QueueFilterSummary));
        OnPropertyChanged(nameof(PlaybackContextDisplayName));
    }

    private Task PlayFromFilteredAsync(object? parameter)
    {
        var item = parameter switch
        {
            QueueVideoOption option => option.Item,
            BaseItemDto dto => dto,
            _ => null
        };
        return item is null ? Task.CompletedTask : PlayFromFilteredQueueAsync(item);
    }

    /// <summary>Select an item from the filter panel and play it without resetting the folder context.</summary>
    public async Task PlayFromFilteredQueueAsync(BaseItemDto item)
    {
        if (item is null || _item is null) return;
        if (string.Equals(item.Id, _item.Id, StringComparison.OrdinalIgnoreCase)) return;
        if (IsAdvancing) return;
        IsAdvancing = true;
        try
        {
            double? fraction = IsTimelineSyncEnabled ? CaptureCurrentProgressFraction() : null;
            await OpenInternalAsync(item, false, null, preserveQueue: true, startFraction: fraction);
        }
        finally { IsAdvancing = false; }
    }

    public void BeginScrub()
    {
        if (!CanSeek || DurationTicks <= 0) return;
        _isScrubbing = true;
        _scrubFraction = Math.Clamp((double)PositionTicks / DurationTicks, 0, 1);
        RaisePositionProperties();
    }

    public void ScrubTo(double fraction)
    {
        if (!_isScrubbing) return;
        _scrubFraction = Math.Clamp(fraction, 0, 1);
        OnPropertyChanged(nameof(PositionFraction));
        OnPropertyChanged(nameof(SeekPreviewText));
    }

    public async Task CommitScrubAsync()
    {
        if (!_isScrubbing) return;
        var target = DurationTicks > 0 ? (long)(DurationTicks * Math.Clamp(_scrubFraction, 0, 1)) : 0;
        _isScrubbing = false;
        _positionTicks = target;
        RaisePositionProperties();
        UpdateChapterTracking();
        await _playback.SeekAsync(target);
    }

    public void CancelScrub()
    {
        if (!_isScrubbing) return;
        _isScrubbing = false;
        RaisePositionProperties();
    }

    public void SeekFromFraction(double value)
    {
        if (DurationTicks > 0) _ = SeekAsync((long)(DurationTicks * Math.Clamp(value, 0, 1)));
    }

    public async Task SeekRelativeTicksAsync(long deltaTicks)
    {
        if (DurationTicks <= 0) return;
        var target = Math.Clamp(PositionTicks + deltaTicks, 0, DurationTicks);
        await SeekAsync(target);
    }

    private Task SeekAsync(long ticks) => _playback.SeekAsync(Math.Max(0, ticks));

    public int Volume
    {
        get => _volume;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (!Set(ref _volume, clamped)) return;
            OnPropertyChanged(nameof(VolumeFraction));
            OnPropertyChanged(nameof(VolumeText));
            OnPropertyChanged(nameof(MuteGlyph));
        }
    }
    public double VolumeFraction => Volume / 100.0;
    public string VolumeText => $"{Volume}%";
    public bool IsMuted
    {
        get => _isMuted;
        set { if (Set(ref _isMuted, value)) { OnPropertyChanged(nameof(MuteLabel)); OnPropertyChanged(nameof(MuteGlyph)); } }
    }
    public string MuteLabel => IsMuted ? "Unmute" : "Mute";
    public bool HasAudio { get => _hasAudio; private set => Set(ref _hasAudio, value); }

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (!Set(ref _isLoading, value)) return;
            OnPropertyChanged(nameof(ShowLoading));
            OnPropertyChanged(nameof(ShowCenterPlay));
            OnPropertyChanged(nameof(ShowPausedPlay));
            OnPropertyChanged(nameof(IsBusySwitching));
        }
    }
    public bool ShowLoading => IsLoading && !HasError;
    /// <summary>
    /// Accessible centre play control: only shown while paused (never during
    /// playback). Transient play/pause feedback is handled by the view overlay.
    /// </summary>
    public bool ShowCenterPlay => !ShowLoading && !HasError && HasMedia && (IsPaused || !IsPlaying);
    public bool ShowPausedPlay => ShowCenterPlay;
    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (!Set(ref _isPlaying, value)) return;
            OnPropertyChanged(nameof(PlayPauseLabel));
            OnPropertyChanged(nameof(PlayPauseGlyph));
            OnPropertyChanged(nameof(ShowCenterPlay));
            OnPropertyChanged(nameof(ShowPausedPlay));
            OnPropertyChanged(nameof(IsBusySwitching));
        }
    }
    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (!Set(ref _isPaused, value)) return;
            OnPropertyChanged(nameof(PlayPauseLabel));
            OnPropertyChanged(nameof(PlayPauseGlyph));
            OnPropertyChanged(nameof(ShowCenterPlay));
            OnPropertyChanged(nameof(ShowPausedPlay));
        }
    }
    public string PlayPauseLabel => !IsPlaying || IsPaused ? "Play" : "Pause";
    public bool IsFullscreen
    {
        get => _isFullscreen;
        set
        {
            if (!Set(ref _isFullscreen, value)) return;
            OnPropertyChanged(nameof(FullscreenLabel));
            _main.SetPlayerImmersive(value);
        }
    }
    public string FullscreenLabel => IsFullscreen ? "Exit fullscreen" : "Fullscreen";

    public int SelectedAudioIndex
    {
        get => _selectedAudio;
        set { if (Set(ref _selectedAudio, value)) _ = SelectAudioAsync(value); }
    }
    public int SelectedSubtitleIndex
    {
        get => _selectedSubtitle;
        set { if (Set(ref _selectedSubtitle, value)) _ = SelectSubtitleAsync(value); }
    }

    public ObservableCollection<TrackOption> AudioTracks { get; } = new();
    public ObservableCollection<TrackOption> SubtitleTracks { get; } = new();
    public ObservableCollection<ChapterOption> Chapters { get; } = new();

    public bool HasChapters => Chapters.Count > 0;
    public int CurrentChapterIndex
    {
        get => _currentChapterIndex;
        private set
        {
            if (!Set(ref _currentChapterIndex, value)) return;
            OnPropertyChanged(nameof(CurrentChapterTitle));
            OnPropertyChanged(nameof(CurrentChapterText));
            UpdateChapterCommandStates();
        }
    }
    public string CurrentChapterTitle
    {
        get
        {
            if (_currentChapterIndex < 0 || _currentChapterIndex >= _chapters.Count) return string.Empty;
            return _chapters[_currentChapterIndex].Name;
        }
    }
    public string CurrentChapterText
    {
        get
        {
            if (_chapters.Count == 0) return string.Empty;
            var index = Math.Clamp(_currentChapterIndex, 0, _chapters.Count - 1);
            var name = _chapters[index].Name;
            var title = string.IsNullOrWhiteSpace(name) ? $"Chapter {index + 1}" : name;
            var time = FormatTime(_chapters[index].StartTicks);
            return $"Chapter {index + 1}/{_chapters.Count} · {title} · {time}";
        }
    }
    public bool CanPreviousChapter { get => _previousChapterAvailable; private set { if (Set(ref _previousChapterAvailable, value)) PreviousChapterCommand.RaiseCanExecuteChanged(); } }
    private bool _previousChapterAvailable;
    public bool CanNextChapter { get => _nextChapterAvailable; private set { if (Set(ref _nextChapterAvailable, value)) NextChapterCommand.RaiseCanExecuteChanged(); } }
    private bool _nextChapterAvailable;

    public bool CanPreviousVideo
    {
        get => _previousVideoAvailable;
        private set { if (Set(ref _previousVideoAvailable, value)) PreviousVideoCommand.RaiseCanExecuteChanged(); }
    }
    public bool CanNextVideo
    {
        get => _nextVideoAvailable;
        private set { if (Set(ref _nextVideoAvailable, value)) NextVideoCommand.RaiseCanExecuteChanged(); }
    }

    public string[] PlaybackRates => RateLabels;
    public string SelectedPlaybackRate
    {
        get => _selectedPlaybackRate;
        set
        {
            if (value is null || !Set(ref _selectedPlaybackRate, value)) return;
            _ = ApplyPlaybackRateAsync(value);
        }
    }

    public Task OpenAsync(BaseItemDto item, bool forceTranscode = false,
        IReadOnlyList<BaseItemDto>? queue = null, BaseItemDto? contextFolder = null) =>
        OpenInternalAsync(item, forceTranscode, queue, preserveQueue: false, contextFolder: contextFolder);

    private async Task OpenInternalAsync(BaseItemDto item, bool forceTranscode,
        IReadOnlyList<BaseItemDto>? queue, bool preserveQueue, double? startFraction = null,
        BaseItemDto? contextFolder = null)
    {
        if (_isOpening) return;
        IsAdvancing = true;
        _isOpening = true;
        // Ignore status snapshots from the media that was open before this
        // attempt; only snapshots with a newer engine epoch describe the
        // media currently being opened.
        _openStatusEpoch = _engine.Epoch;
        ClearError();
        IsLoading = true;
        IsPlaying = false;
        IsPaused = false;
        PositionTicks = 0;
        _lastForceTranscode = forceTranscode;
        _lastSource = null;
        try
        {
            BaseItemDto full = item;
            var api = _main.Connection.Api;
            if (api is not null && !string.IsNullOrWhiteSpace(item.Id))
            {
                try
                {
                    full = await api.GetItemWithFieldsAsync(item.Id) ?? item;
                }
                catch (UnauthorizedException ex)
                {
                    SetError(PlaybackErrorClassifier.FromException(ex));
                    return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.Warning("Playback", $"Full item details unavailable for '{item.Name}': {ex.Message}");
                }
            }

            _item = full;
            _nextAdjacent = null;
            _previousAdjacent = null;
            OnPropertyChanged(nameof(HasMedia));
            OnPropertyChanged(nameof(IsPictureInPictureAvailable));
            OnPropertyChanged(nameof(VideoAspectRatio));
            RefreshAdjacentPreview();
            PictureInPictureCommand.RaiseCanExecuteChanged();
            if (!preserveQueue)
            {
                _queue.Clear();
                var normalized = PlaybackQueueNavigator.NormalizeVideoQueue(queue, full);
                if (normalized.Count == 0) normalized.Add(full);
                _queue.AddRange(normalized);
                _contextFolderId = contextFolder?.Id ?? full.ParentId;
                _contextFolderName = contextFolder?.Name;
                OnPropertyChanged(nameof(PlaybackContextName));
                OnPropertyChanged(nameof(PlaybackContextToolTip));
                OnPropertyChanged(nameof(PlaybackContextDisplayName));
                RefreshFilteredQueue();
            }
            if (!string.IsNullOrWhiteSpace(full.SeriesId) && full.SeriesId != _seriesEpisodesKey)
            {
                _seriesEpisodes = null;
                _seriesEpisodesKey = null;
            }

            Title = full.Name ?? "Video";
            Subtitle = BuildSubtitle(full);
            DurationTicks = full.RunTimeTicks ?? 0;
            LoadChapters(full);

            _router.SetActive(_engine);
            if (_main.CurrentPage == AppPage.VideoPlayer)
            {
                IsFullscreen = true;
                _main.SetPlayerImmersive(true);
            }

            var ok = await _playback.StartWithOptionsAsync(full,
                startFraction.HasValue ? 0 : null, null, null, null, forceTranscode,
                startFraction: startFraction);
            if (!ok)
            {
                if (!HasError)
                    SetError(new PlaybackErrorInfo(PlaybackErrorKind.MediaUnavailable,
                        "The media could not be started. The Emby server may not have a playable source for this item.", true));
                // Keep Previous/Next usable from a failed target by restoring
                // the adjacent flags/previews against the preserved queue.
                if (!preserveQueue && string.IsNullOrWhiteSpace(PlaybackContextName))
                    await ResolvePlaybackQueueAsync(full, queue, contextFolder);
                await UpdateAdjacentStateAsync();
                return;
            }

            var source = _playback.ActiveSource;
            _lastSource = source;
            if (source is not null)
            {
                PopulateSourceInfo(source);
                if (Chapters.Count == 0 && source.Chapters.Count > 0)
                    PopulateChapters(source.Chapters);
            }

            await ApplyVolumeAsync(Volume, IsMuted, persist: false);
            IsLoading = false;
            IsPaused = false;
            IsPlaying = true;
            if (!preserveQueue)
                await ResolvePlaybackQueueAsync(full, queue, contextFolder);
            await UpdateAdjacentStateAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Video player failed.", ex);
            SetError(PlaybackErrorClassifier.FromException(ex));
        }
        finally
        {
            _isOpening = false;
            IsAdvancing = false;
            // Never leave the loading veil stuck if the open ended without a
            // status snapshot (failure, cancellation, or early return).
            IsLoading = false;
            OnPropertyChanged(nameof(IsBusySwitching));
        }
    }

    private static string BuildSubtitle(BaseItemDto item)
    {
        var parts = new List<string>();
        if (string.Equals(item.Type, "Episode", StringComparison.OrdinalIgnoreCase) &&
            item.ParentIndexNumber.HasValue && item.IndexNumber.HasValue)
            parts.Add($"S{item.ParentIndexNumber:00}E{item.IndexNumber:00}");
        if (!string.IsNullOrWhiteSpace(item.SeriesName) &&
            string.Equals(item.Type, "Episode", StringComparison.OrdinalIgnoreCase))
            parts.Add(item.SeriesName!);
        if (!string.IsNullOrWhiteSpace(item.Type)) parts.Add(item.Type!);
        if (item.ProductionYear.HasValue) parts.Add(item.ProductionYear.Value.ToString(CultureInfo.InvariantCulture));
        return string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private void PopulateSourceInfo(PlaybackSource source)
    {
        var video = source.VideoTrack;
        PlaybackInfo = string.Join(" · ", new[]
        {
            source.IsTranscode ? "Transcode" : source.Method == PlayMethod.DirectPlay ? "Direct play" : "Direct stream",
            video is null ? string.Empty : $"{video.Width}x{video.Height}",
            video?.FrameRate is { } fps ? $"{fps:0.00} fps" : string.Empty,
            video?.Codec ?? string.Empty,
            source.AudioTracks.FirstOrDefault()?.Codec ?? string.Empty,
            source.BitrateKbps is { } b ? $"{b} kbps" : string.Empty
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        AudioTracks.Clear();
        AudioTracks.Add(new TrackOption { Index = -1, Name = "None" });
        foreach (var track in source.AudioTracks)
            AudioTracks.Add(new TrackOption
            {
                Index = track.Index,
                Name = string.IsNullOrWhiteSpace(track.DisplayTitle)
                    ? $"{track.Codec} ({track.Language})"
                    : track.DisplayTitle
            });
        SubtitleTracks.Clear();
        SubtitleTracks.Add(new TrackOption { Index = -1, Name = "Off" });
        foreach (var track in source.SubtitleTracks)
            SubtitleTracks.Add(new TrackOption
            {
                Index = track.Index,
                Name = string.IsNullOrWhiteSpace(track.DisplayTitle)
                    ? $"{track.Codec} ({track.Language})"
                    : track.DisplayTitle
            });

        _selectedAudio = source.DefaultAudioIndex
                         ?? source.AudioTracks.FirstOrDefault(t => t.IsDefault)?.Index
                         ?? source.AudioTracks.FirstOrDefault()?.Index ?? -1;
        _selectedSubtitle = source.DefaultSubtitleIndex
                            ?? source.SubtitleTracks.FirstOrDefault(t => t.IsDefault)?.Index ?? -1;
        OnPropertyChanged(nameof(SelectedAudioIndex));
        OnPropertyChanged(nameof(SelectedSubtitleIndex));
        HasAudio = source.AudioTracks.Count > 0;
        CanSeek = source.CanSeek;
        if (source.RunTimeTicks > 0 && DurationTicks <= 0) DurationTicks = source.RunTimeTicks;
        OnPropertyChanged(nameof(VideoAspectRatio));
    }

    private void LoadChapters(BaseItemDto item)
    {
        _chapters.Clear();
        Chapters.Clear();
        if (item.Chapters is { Count: > 0 })
        {
            var mapped = item.Chapters.Select((chapter, index) => new PlaybackChapter
            {
                Index = chapter.ChapterIndex ?? index,
                Name = chapter.Name ?? string.Empty,
                StartTicks = chapter.StartPositionTicks ?? -1
            });
            PopulateChapters(mapped);
        }
        CurrentChapterIndex = -1;
        UpdateChapterTracking();
    }

    private void PopulateChapters(IEnumerable<PlaybackChapter> chapters)
    {
        _chapters.Clear();
        Chapters.Clear();
        _chapters.AddRange(PlaybackChapterNavigator.Normalize(chapters));
        foreach (var chapter in _chapters)
        {
            Chapters.Add(new ChapterOption
            {
                Index = chapter.Index,
                Name = chapter.Name,
                StartTicks = chapter.StartTicks,
                Timestamp = FormatTime(chapter.StartTicks)
            });
        }
        OnPropertyChanged(nameof(HasChapters));
        UpdateChapterTracking();
    }

    private void UpdateChapterTracking()
    {
        if (_chapters.Count == 0)
        {
            if (_currentChapterIndex != -1) CurrentChapterIndex = -1;
            CanPreviousChapter = false;
            CanNextChapter = false;
            return;
        }
        var index = PlaybackChapterNavigator.CurrentIndex(_chapters, PositionTicks);
        if (index != _currentChapterIndex) CurrentChapterIndex = index;
        UpdateChapterCommandStates();
    }

    private void UpdateChapterCommandStates()
    {
        if (_chapters.Count == 0)
        {
            CanPreviousChapter = false;
            CanNextChapter = false;
            return;
        }
        CanPreviousChapter = PlaybackChapterNavigator.Previous(_chapters, PositionTicks).HasValue;
        CanNextChapter = PlaybackChapterNavigator.Next(_chapters, PositionTicks).HasValue;
    }

    public async Task PreviousChapterAsync()
    {
        var target = PlaybackChapterNavigator.Previous(_chapters, PositionTicks);
        if (target.HasValue) await SeekAsync(target.Value);
    }

    public async Task NextChapterAsync()
    {
        var target = PlaybackChapterNavigator.Next(_chapters, PositionTicks);
        if (target.HasValue) await SeekAsync(target.Value);
    }

    public async Task GoToChapterAsync(int chapterListIndex)
    {
        if (chapterListIndex < 0 || chapterListIndex >= _chapters.Count) return;
        await SeekAsync(_chapters[chapterListIndex].StartTicks);
    }

    private static string FormatTime(long ticks)
    {
        var time = TimeSpan.FromTicks(Math.Max(0, ticks));
        return time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss")
            : time.ToString(@"mm\:ss");
    }

    private void OnPlaybackMessage(object? sender, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        RunOnUi(() =>
        {
            // The resolver/engine messages are already user-facing; only keep
            // the first concrete error for the current playback attempt.
            if (HasError) return;
            SetError(PlaybackErrorClassifier.EngineMessage(message));
            IsLoading = false;
        });
    }

    private void SetError(PlaybackErrorInfo info)
    {
        RunOnUi(() =>
        {
            _lastError = info;
            ErrorText = info.Message;
            _hasError = true;
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(ShowLoading));
            OnPropertyChanged(nameof(ShowCenterPlay));
            OnPropertyChanged(nameof(ShowPausedPlay));
            CanRetry = info.IsRetryable;
            IsLoading = false;
        });
    }

    private void ClearError()
    {
        _lastError = null;
        _hasError = false;
        ErrorText = string.Empty;
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowCenterPlay));
        OnPropertyChanged(nameof(ShowPausedPlay));
        CanRetry = false;
    }

    private async Task RetryAsync()
    {
        if (_item is null) return;
        var forceTranscode = _lastError?.IsTranscodeWorthTrying == true &&
                             _lastSource is not { IsTranscode: true };
        await OpenInternalAsync(_item, forceTranscode, null, preserveQueue: true);
    }

    private void OnStatus(object? sender, PlaybackStatusSnapshot status)
    {
        // Ignore snapshots emitted for the previous media while a switch is in
        // progress. Custom engines without epoch tracking report 0 and keep
        // the previous behavior.
        if (_isOpening && status.EngineEpoch > 0 && status.EngineEpoch <= _openStatusEpoch)
            return;
        RunOnUi(() =>
        {
            if (status.DurationTicks > 0) DurationTicks = status.DurationTicks;
            if (!_isScrubbing) PositionTicks = Math.Max(0, status.PositionTicks);
            IsPlaying = status.State is PlaybackStateKind.Playing or PlaybackStateKind.Opening;
            IsPaused = status.State == PlaybackStateKind.Paused;
            CanSeek = status.CanSeek;
            if (status.VolumeLevel >= 0 && Math.Abs(status.VolumeLevel - Volume) >= 0)
                Volume = status.VolumeLevel;
            IsMuted = status.IsMuted;
            if (status.State == PlaybackStateKind.Playing)
            {
                IsLoading = false;
                if (_hasError && _lastError?.Kind is PlaybackErrorKind.StreamOpenFailed
                        or PlaybackErrorKind.UnsupportedMedia or PlaybackErrorKind.NetworkInterrupted)
                    ClearError();
            }
            else if (status.State == PlaybackStateKind.Failed)
            {
                IsLoading = false;
                IsPlaying = false;
            }
            else if (status.State is PlaybackStateKind.Stopped or PlaybackStateKind.Completed)
            {
                IsLoading = false;
                IsPlaying = false;
                IsPaused = false;
            }
            UpdateChapterTracking();
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public async Task TogglePlayAsync()
    {
        if (_item is null) return;
        if (IsPaused)
        {
            await _playback.SetPausedAsync(false);
            IsPaused = false;
            IsPlaying = true;
        }
        else if (IsPlaying)
        {
            await _playback.SetPausedAsync(true);
            IsPaused = true;
        }
        else
        {
            // Stopped or completed: restart the current item.
            await OpenInternalAsync(_item, _lastForceTranscode, null, preserveQueue: true);
        }
        UpdateChapterTracking();
    }

    public Task GoPreviousVideoAsync() => NavigateAdjacentAsync(-1);
    public Task GoNextVideoAsync() => NavigateAdjacentAsync(1);

    /// <summary>Cycle to the next real audio stream (used by the remote control service).</summary>
    public async Task CycleAudioTrackAsync()
    {
        var tracks = AudioTracks.Where(t => t.Index >= 0).ToList();
        if (tracks.Count <= 1) return;
        var current = tracks.FindIndex(t => t.Index == SelectedAudioIndex);
        var next = tracks[(current + 1 + tracks.Count) % tracks.Count];
        await SelectAudioAsync(next.Index);
    }

    /// <summary>Cycle through subtitle tracks, including Off, for remote control.</summary>
    public async Task CycleSubtitleTrackAsync()
    {
        var tracks = SubtitleTracks.ToList();
        if (tracks.Count <= 1) return;
        var current = tracks.FindIndex(t => t.Index == SelectedSubtitleIndex);
        var next = tracks[(current + 1 + tracks.Count) % tracks.Count];
        await SelectSubtitleAsync(next.Index);
    }

    private void Seek(object? parameter)
    {
        if (parameter is null || DurationTicks <= 0) return;
        var fraction = Convert.ToDouble(parameter);
        _ = _playback.SeekAsync((long)(DurationTicks * Math.Clamp(fraction, 0, 1)));
    }

    public void SetVolumeFraction(double fraction) => _ = CommitVolumeFractionAsync(fraction);

    /// <summary>Live slider movement: update the engine without spamming the server.</summary>
    public void SetVolumePreview(double fraction)
    {
        var level = Math.Clamp((int)Math.Round(Math.Clamp(fraction, 0, 1) * 100), 0, 100);
        Volume = level;
        _ = _playback.SetVolumeLiveAsync(level, IsMuted);
    }

    public Task CommitVolumeFractionAsync(double fraction) =>
        ApplyVolumeAsync(Math.Clamp((int)Math.Round(Math.Clamp(fraction, 0, 1) * 100), 0, 100), IsMuted, persist: true);

    private void SetVolume(object? parameter)
    {
        if (parameter is null) return;
        _ = CommitVolumeFractionAsync(Convert.ToDouble(parameter));
    }

    public void NudgeVolume(int deltaPercent)
    {
        var level = Math.Clamp(Volume + deltaPercent, 0, 100);
        _ = ApplyVolumeAsync(level, IsMuted, persist: true);
    }

    private async Task ApplyVolumeAsync(int level, bool muted, bool persist)
    {
        level = Math.Clamp(level, 0, 100);
        Volume = level;
        IsMuted = muted;
        await _playback.SetVolumeAsync(level, muted);
        if (persist)
        {
            var normalized = level / 100f;
            if (Math.Abs(_main.Settings.Current.Playback.DefaultVolume - normalized) > 0.001f)
            {
                _main.Settings.Current.Playback.DefaultVolume = normalized;
                var save = _main.Settings.Save();
                if (!save.Success)
                {
                    _main.Logger.Warning("Playback", "Could not save default volume: " + save.Error);
                    _main.ShowToast("Could not save the default volume.");
                }
            }
        }
    }

    private async Task ToggleMuteAsync()
    {
        var nextMuted = !IsMuted;
        var targetVolume = Volume;
        if (!nextMuted && targetVolume == 0)
            targetVolume = _volumeBeforeMute > 0 ? _volumeBeforeMute : 80;
        if (nextMuted && Volume > 0) _volumeBeforeMute = Volume;
        await ApplyVolumeAsync(targetVolume, nextMuted, persist: false);
    }

    private async Task SelectAudioAsync(object? parameter)
    {
        if (parameter is null || !int.TryParse(parameter.ToString(), out var index)) return;
        _selectedAudio = index;
        OnPropertyChanged(nameof(SelectedAudioIndex));
        await _playback.SelectAudioTrackAsync(index);
    }

    private async Task SelectSubtitleAsync(object? parameter)
    {
        if (parameter is null || !int.TryParse(parameter.ToString(), out var index)) return;
        _selectedSubtitle = index;
        OnPropertyChanged(nameof(SelectedSubtitleIndex));
        await _playback.SelectSubtitleTrackAsync(index);
    }

    private async Task ApplyPlaybackRateAsync(string label)
    {
        var parsed = label.Trim().TrimEnd('x', 'X');
        if (!float.TryParse(parsed, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)) return;
        var ok = await _playback.SetRateAsync(rate);
        if (!ok)
        {
            // Restore the previous label if the engine rejected the rate.
            _logger.Debug("Playback", $"Playback rate {rate} was not accepted by the engine.");
        }
    }

    public void AdjustPlaybackRate(int direction)
    {
        var index = Array.IndexOf(RateLabels, _selectedPlaybackRate);
        if (index < 0) index = 2;
        index = Math.Clamp(index + direction, 0, RateLabels.Length - 1);
        SelectedPlaybackRate = RateLabels[index];
    }

    private static bool SameItemId(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolve the ordered playback context. A caller-supplied queue (from
    /// Home, Library, search, a collection or a folder, already filtered and
    /// ordered with Sequential / Random / Date Edited) is authoritative and is
    /// preserved exactly. Only when no queue was supplied does the player fall
    /// back to resolving the series episodes or folder from Emby.
    /// </summary>
    private async Task ResolvePlaybackQueueAsync(BaseItemDto full,
        IReadOnlyList<BaseItemDto>? suppliedQueue, BaseItemDto? contextFolder)
    {
        _canLazyResolveQueue = false;
        if (PlaybackQueueNavigator.TryPreserveSuppliedQueue(suppliedQueue, full, out var preserved))
        {
            _canLazyResolveQueue = false;
            _queue.Clear();
            _queue.AddRange(preserved);
            var contextName = contextFolder?.Name;
            if (string.IsNullOrWhiteSpace(contextName) &&
                string.Equals(full.Type, "Episode", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(full.SeriesName))
                contextName = full.SeriesName;
            NotifyQueueChanged(contextFolder?.Id ?? full.ParentId, contextName);
            _logger.Info("Playback",
                $"Playback context: {preserved.Count} item(s) preserved from the launch queue" +
                (string.IsNullOrWhiteSpace(contextName) ? "." : $" ('{contextName}')."));
            return;
        }

        var api = _main.Connection.Api;
        var folderId = !string.IsNullOrWhiteSpace(contextFolder?.Id)
            ? contextFolder!.Id
            : full.ParentId;
        var folderName = contextFolder?.Name;

        try
        {
            if (api is not null && string.Equals(full.Type, "Episode", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(full.SeriesId))
            {
                if (_seriesEpisodes is null || _seriesEpisodesKey != full.SeriesId)
                {
                    var result = await api.GetSeriesEpisodesAsync(full.SeriesId!);
                    _seriesEpisodes = result?.Items ?? new List<BaseItemDto>();
                    _seriesEpisodesKey = full.SeriesId;
                }
                if (_seriesEpisodes.Any(e => SameItemId(e.Id, full.Id)))
                {
                    var episodes = PlaybackQueueNavigator.NormalizeVideoQueue(_seriesEpisodes, full);
                    _canLazyResolveQueue = false;
                    _queue.Clear();
                    _queue.AddRange(episodes);
                    NotifyQueueChanged("series:" + full.SeriesId, full.SeriesName ?? folderName);
                    _logger.Info("Playback",
                        $"Playback context: {episodes.Count} episode(s) from series '{_contextFolderName}'.");
                    return;
                }
            }

            if (api is not null && !string.IsNullOrWhiteSpace(folderId))
            {
                // Prefer the exact folder the video belongs to. If the video is
                // nested deeper (for example inside a subfolder of a library),
                // fall back to a bounded recursive query under the same parent.
                foreach (var recursive in new[] { false, true })
                {
                    var query = new ItemQuery
                    {
                        ParentId = folderId,
                        Recursive = recursive,
                        Limit = 1000,
                        SortBy = string.Equals(full.Type, "Episode", StringComparison.OrdinalIgnoreCase)
                            ? "ParentIndexNumber,IndexNumber" : "SortName",
                        SortOrder = "Ascending"
                    };
                    if (recursive) query.IncludeItemTypes = "Movie,Episode,Video,MusicVideo";
                    var result = await api.GetItemsAsync(query);
                    var raw = result?.Items ?? new List<BaseItemDto>();
                    if (!raw.Any(c => SameItemId(c.Id, full.Id))) continue;
                    var children = PlaybackQueueNavigator.NormalizeVideoQueue(raw, full);
                    _canLazyResolveQueue = false;
                    _queue.Clear();
                    _queue.AddRange(children);
                    NotifyQueueChanged(folderId, string.IsNullOrWhiteSpace(_contextFolderName)
                        ? folderName : _contextFolderName);
                    _logger.Info("Playback",
                        $"Playback context: {children.Count} video(s) from folder '{_contextFolderName ?? folderId}'.");
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("Playback", $"Could not resolve surrounding video folder context: {ex.Message}");
        }

        // Folder lookup failed or returned a different collection: keep the
        // normalized caller queue (already applied) so navigation still works.
        if (_queue.Count == 0)
        {
            var fallback = PlaybackQueueNavigator.NormalizeVideoQueue(suppliedQueue, full);
            if (fallback.Count == 0) fallback.Add(full);
            _queue.AddRange(fallback);
        }
        // Server folder/series resolution failed for an unsupplied single-item
        // context: retry lazily on the next Previous/Next request. A supplied
        // queue (even a one-item filtered collection) is never replaced.
        _canLazyResolveQueue = suppliedQueue is null && _queue.Count <= 1;
        OnPropertyChanged(nameof(PlaybackContextName));
        OnPropertyChanged(nameof(PlaybackContextToolTip));
        OnPropertyChanged(nameof(PlaybackContextDisplayName));
        RefreshFilteredQueue();
    }

    private void NotifyQueueChanged(string? contextId, string? contextName)
    {
        _contextFolderId = contextId;
        _contextFolderName = contextName;
        OnPropertyChanged(nameof(PlaybackContextName));
        OnPropertyChanged(nameof(PlaybackContextToolTip));
        OnPropertyChanged(nameof(PlaybackContextDisplayName));
        RefreshFilteredQueue();
    }

    private async Task<BaseItemDto?> FindAdjacentAsync(int delta)
    {
        if (_item is null) return null;

        // The maintained ordered queue is authoritative. At its boundary there
        // is no neighbour; do not silently jump to another collection. The
        // in-player title filter narrows the queue used for navigation while
        // preserving the original ordering.
        if (_queue.Count > 0 && _queue.Any(i => SameItemId(i.Id, _item.Id)))
        {
            var adjacent = PlaybackQueueNavigator.Navigate(_queue, _item.Id, delta,
                HasQueueFilter ? QueueFilterText : null);
            if (adjacent is not null) return adjacent;
            if (HasQueueFilter) return null;
            if (_queue.Count > 1) return null;
        }

        // A single-item context may be a queue that could not resolve initially
        // (for example a remote command opened the player directly). Resolve it
        // lazily and retry before reporting no neighbour. Never resolve while a
        // filter view is active, because that would replace the queue.
        if (_canLazyResolveQueue && !HasQueueFilter && _queue.Count <= 1)
        {
            await ResolvePlaybackQueueAsync(_item, null, null);
            if (_queue.Count > 1)
                return PlaybackQueueNavigator.Adjacent(_queue, _item.Id, delta);
        }

        return null;
    }

    private async Task UpdateAdjacentStateAsync()
    {
        var version = ++_adjacentVersion;
        var next = await FindAdjacentAsync(1);
        if (version != _adjacentVersion) return;
        var previous = await FindAdjacentAsync(-1);
        if (version != _adjacentVersion) return;
        _nextAdjacent = next;
        _previousAdjacent = previous;
        CanNextVideo = _nextAdjacent is not null;
        CanPreviousVideo = _previousAdjacent is not null;
        RefreshAdjacentPreview();
        RefreshFilteredQueue();
    }

    private async Task NavigateAdjacentAsync(int delta)
    {
        if (_isAdvancing || _isOpening || _item is null) return;
        IsAdvancing = true;
        try
        {
            var target = await FindAdjacentAsync(delta);
            if (target is null) return;

            // Capture the current playback percentage immediately before the
            // switch so the destination starts at the equivalent point. When
            // Timeline Sync is off the destination uses its normal start/resume
            // position (startFraction is null).
            var fraction = IsTimelineSyncEnabled ? CaptureCurrentProgressFraction() : null;
            await OpenInternalAsync(target, false, null, preserveQueue: true, startFraction: fraction);
        }
        finally { IsAdvancing = false; }
    }

    /// <summary>
    /// The current position as a 0..1 fraction of the current duration, or
    /// null when the duration is unknown and no percentage can be preserved.
    /// </summary>
    private double? CaptureCurrentProgressFraction()
    {
        try
        {
            var snapshot = _engine.Snapshot();
            if (snapshot.DurationTicks > 0)
                return PlaybackPositionSync.CaptureFraction(snapshot.PositionTicks, snapshot.DurationTicks);
        }
        catch (Exception ex)
        {
            _logger.Debug("Playback", $"Progress capture fell back to UI state: {ex.Message}");
        }
        if (DurationTicks <= 0) return null;
        return PlaybackPositionSync.CaptureFraction(PositionTicks, DurationTicks);
    }

    public async Task StopAsync()
    {
        await _playback.StopAsync();
        IsPlaying = false;
        IsPaused = false;
        PositionTicks = 0;
        UpdateChapterTracking();
    }

    public async Task StopAndCloseAsync()
    {
        if (IsPictureInPictureActive) PictureInPictureService.Close();
        await StopAsync();
        IsFullscreen = false;
        _router.SetActive(null);
        await _main.GoBackAsync();
    }

    public async Task CloseAsync()
    {
        if (IsPictureInPictureActive) PictureInPictureService.Close();
        await StopAsync();
        IsFullscreen = false;
        _router.SetActive(null);
        await _main.GoBackAsync();
    }
}

/// <summary>Controls music playback, queue, shuffle and repeat.</summary>
public sealed class AudioPlayerViewModel : ObservableObject
{
    private readonly AppPlaybackFacade _playback;
    private readonly PlaybackEngineRouter _router;
    private readonly LibVlcEngine _engine;
    private readonly MainViewModel _main;
    private readonly AppLogger _logger;

    private string _title = "No track selected";
    private string _artist = string.Empty;
    private string _album = string.Empty;
    private string? _artworkPath;
    private string _errorText = string.Empty;
    private long _positionTicks;
    private long _durationTicks;
    private int _volume = 80;
    private bool _isMuted;
    private bool _isPlaying;
    private bool _shuffle;
    private RepeatMode _repeat;
    private int _currentIndex = -1;
    private readonly Random _random = new();

    public AudioPlayerViewModel(AppPlaybackFacade playback, PlaybackEngineRouter router,
        LibVlcEngine engine, MainViewModel main, AppLogger logger)
    {
        _playback = playback;
        _router = router;
        _engine = engine;
        _main = main;
        _logger = logger;
        _shuffle = main.Settings.Current.Playback.Shuffle;
        _repeat = main.Settings.Current.Playback.Repeat;
        engine.UiStatusChanged += OnStatus;
        playback.Message += (_, message) => RunOnUi(() => ErrorText = message);

        ToggleCommand = new RelayCommand(_ => _ = ToggleAsync());
        NextCommand = new RelayCommand(_ => _ = NextAsync());
        PreviousCommand = new RelayCommand(_ => _ = PreviousAsync());
        SeekCommand = new RelayCommand(p => _ = SeekAsync(p));
        VolumeCommand = new RelayCommand(p => SetVolume(p));
        MuteCommand = new RelayCommand(_ => _ = ToggleMuteAsync());
        PlayTrackCommand = new RelayCommand(p => _ = PlayIndexAsync(Convert.ToInt32(p)));
        ShuffleCommand = new RelayCommand(_ => ToggleShuffle());
        RepeatCommand = new RelayCommand(_ => CycleRepeat());
        StopCommand = new RelayCommand(_ => _ = StopAsync());
    }

    public ICommand ToggleCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand SeekCommand { get; }
    public ICommand VolumeCommand { get; }
    public ICommand MuteCommand { get; }
    public ICommand PlayTrackCommand { get; }
    public ICommand ShuffleCommand { get; }
    public ICommand RepeatCommand { get; }
    public ICommand StopCommand { get; }

    public ObservableCollection<QueueTrack> Queue { get; } = new();
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Artist { get => _artist; set => Set(ref _artist, value); }
    public string Album { get => _album; set => Set(ref _album, value); }
    public string? ArtworkPath { get => _artworkPath; set => Set(ref _artworkPath, value); }
    public string ErrorText { get => _errorText; set => Set(ref _errorText, value); }
    public long PositionTicks { get => _positionTicks; set => Set(ref _positionTicks, value); }
    public long DurationTicks { get => _durationTicks; set => Set(ref _durationTicks, value); }
    public double PositionFraction => DurationTicks > 0 ? Math.Clamp((double)PositionTicks / DurationTicks, 0, 1) : 0;
    public string PositionText => TimeSpan.FromTicks(PositionTicks).ToString(@"hh\:mm\:ss");
    public string DurationText => TimeSpan.FromTicks(DurationTicks).ToString(@"hh\:mm\:ss");
    public void SeekFromFraction(double value)
    {
        if (DurationTicks > 0) _ = _playback.SeekAsync((long)(DurationTicks * Math.Clamp(value, 0, 1)));
    }
    public int Volume
    {
        get => _volume;
        set { if (Set(ref _volume, value)) OnPropertyChanged(nameof(VolumeFraction)); }
    }
    public double VolumeFraction => Volume / 100.0;
    public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    public bool IsPlaying
    {
        get => _isPlaying;
        set { if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseLabel)); }
    }
    public string PlayPauseLabel => IsPlaying ? "❚❚  Pause" : "▶  Play";
    public bool Shuffle { get => _shuffle; set => Set(ref _shuffle, value); }
    public RepeatMode Repeat { get => _repeat; set => Set(ref _repeat, value); }
    public int CurrentIndex { get => _currentIndex; set => Set(ref _currentIndex, value); }
    public bool IsMiniPlayerVisible => Queue.Count > 0 && _main.Settings.Current.Playback.ShowMiniPlayer;
    public bool HasActiveQueue => Queue.Count > 0 && CurrentIndex >= 0 && CurrentIndex < Queue.Count;

    /// <summary>Remote-control entry points that operate on the real audio queue.</summary>
    public Task TogglePlaybackAsync() => ToggleAsync();
    public Task NextTrackAsync() => NextAsync();
    public Task PreviousTrackAsync() => PreviousAsync();

    public async Task OpenQueueAsync(IReadOnlyList<BaseItemDto> tracks, int startIndex = 0)
    {
        Queue.Clear();
        foreach (var track in tracks) Queue.Add(new QueueTrack(track));
        if (Queue.Count == 0) return;
        _router.SetActive(_engine);
        await SetVolumeAsync(_main.Settings.Current.Playback.DefaultVolume);
        await PlayIndexAsync(Math.Clamp(startIndex, 0, Queue.Count - 1));
        OnPropertyChanged(nameof(IsMiniPlayerVisible));
    }

    private async Task PlayIndexAsync(int index)
    {
        if (index < 0 || index >= Queue.Count) return;
        CurrentIndex = index;
        var item = Queue[index].Item;
        Title = item.Name ?? "Track";
        Artist = ArtistNames.Get(item);
        Album = item.Album ?? string.Empty;
        ArtworkPath = null;
        DurationTicks = item.RunTimeTicks ?? 0;
        ErrorText = string.Empty;
        var ok = await _playback.StartWithOptionsAsync(item, null, null, null, null, false);
        if (!ok) ErrorText = "The track could not be played. Check the Emby stream URL.";
        IsPlaying = ok;
        OnPropertyChanged(nameof(CurrentIndex));

        // Artwork is loaded independently so a failed image never blocks audio.
        _ = LoadArtworkAsync(item, Queue[index]);
    }

    private async Task LoadArtworkAsync(BaseItemDto item, QueueTrack target)
    {
        try
        {
            var api = _main.Connection.Api;
            if (api is null) return;
            var cache = ImageCacheFactory.Create(api, _main);
            var path = await cache.GetImageAsync(item, "Primary", 300);
            if (!string.IsNullOrWhiteSpace(path)) target.ImagePath = path;
            if (ReferenceEquals(target, Queue.ElementAtOrDefault(CurrentIndex))) ArtworkPath = path;
        }
        catch (Exception ex) { _logger.Debug("Audio", $"Artwork unavailable: {ex.Message}"); }
    }

    private async Task ToggleAsync()
    {
        if (Queue.Count == 0) return;
        if (IsPlaying) await _playback.SetPausedAsync(true);
        else if (_engine.IsPlaying) await _playback.SetPausedAsync(false);
        else await PlayIndexAsync(CurrentIndex < 0 ? 0 : CurrentIndex);
        IsPlaying = _engine.IsPlaying;
    }

    private async Task NextAsync()
    {
        if (Queue.Count == 0) return;
        var next = CurrentIndex + 1;
        if (next >= Queue.Count)
            next = Repeat == RepeatMode.All ? 0 : -1;
        if (next < 0) { await _playback.StopAsync(); IsPlaying = false; return; }
        if (Shuffle && Queue.Count > 1)
        {
            do { next = _random.Next(Queue.Count); } while (next == CurrentIndex);
        }
        await PlayIndexAsync(next);
    }

    private async Task PreviousAsync()
    {
        if (Queue.Count == 0) return;
        if (PositionTicks > 10_000_000_000) { await SeekAsync(0); return; }
        var previous = CurrentIndex - 1;
        if (previous < 0) previous = Repeat == RepeatMode.All ? Queue.Count - 1 : 0;
        await PlayIndexAsync(previous);
    }

    private Task SeekAsync(object? parameter)
    {
        if (parameter is null || DurationTicks <= 0) return Task.CompletedTask;
        return _playback.SeekAsync((long)(DurationTicks * Math.Clamp(Convert.ToDouble(parameter), 0, 1)));
    }

    public void SetVolumeFraction(double fraction)
    {
        Volume = Math.Clamp((int)(fraction * 100), 0, 100);
        _ = _playback.SetVolumeAsync(Volume, IsMuted);
    }

    private void SetVolume(object? parameter)
    {
        if (parameter is null) return;
        SetVolumeFraction(Convert.ToDouble(parameter));
    }

    private async Task ToggleMuteAsync()
    {
        IsMuted = !IsMuted;
        await _playback.SetVolumeAsync(Volume, IsMuted);
    }

    private async Task SetVolumeAsync(float normalized)
    {
        Volume = (int)(Math.Clamp(normalized, 0, 1) * 100);
        await _playback.SetVolumeAsync(Volume, IsMuted);
    }

    private void ToggleShuffle()
    {
        var previous = Shuffle;
        Shuffle = !Shuffle;
        _main.Settings.Current.Playback.Shuffle = Shuffle;
        var save = _main.Settings.Save();
        if (!save.Success)
        {
            Shuffle = previous;
            _main.Settings.Current.Playback.Shuffle = previous;
            _main.Logger.Warning("Playback", "Could not save shuffle preference: " + save.Error);
            _main.ShowToast("Could not save shuffle preference.");
        }
    }

    private void CycleRepeat()
    {
        var previous = Repeat;
        Repeat = Repeat switch
        {
            RepeatMode.None => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.None
        };
        _main.Settings.Current.Playback.Repeat = Repeat;
        var save = _main.Settings.Save();
        if (!save.Success)
        {
            Repeat = previous;
            _main.Settings.Current.Playback.Repeat = previous;
            _main.Logger.Warning("Playback", "Could not save repeat preference: " + save.Error);
            _main.ShowToast("Could not save repeat preference.");
        }
    }

    private void OnStatus(object? sender, PlaybackStatusSnapshot status)
    {
        RunOnUi(() =>
        {
            PositionTicks = status.PositionTicks;
            DurationTicks = status.DurationTicks > 0 ? status.DurationTicks : DurationTicks;
            OnPropertyChanged(nameof(PositionFraction));
            OnPropertyChanged(nameof(PositionText));
            OnPropertyChanged(nameof(DurationText));
            if (status.State is PlaybackStateKind.Completed)
                _ = NextAsync();
            if (status.State is PlaybackStateKind.Stopped or PlaybackStateKind.Completed)
                IsPlaying = false;
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public async Task StopAsync()
    {
        await _playback.StopAsync();
        IsPlaying = false;
        PositionTicks = 0;
    }
}
