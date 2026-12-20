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
    private bool _isAdvancing;
    private bool _lastForceTranscode;
    private PlaybackSource? _lastSource;
    private bool _nextVideoAvailable;
    private bool _previousVideoAvailable;
    private bool _isPictureInPictureActive;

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
        PreviousVideoCommand = new RelayCommand(_ => _ = NavigateAdjacentAsync(-1), _ => CanPreviousVideo);
        NextVideoCommand = new RelayCommand(_ => _ = NavigateAdjacentAsync(1), _ => CanNextVideo);
        PreviousChapterCommand = new RelayCommand(_ => _ = PreviousChapterAsync(), _ => CanPreviousChapter);
        NextChapterCommand = new RelayCommand(_ => _ = NextChapterAsync(), _ => CanNextChapter);
        RetryCommand = new RelayCommand(_ => _ = RetryAsync(), _ => CanRetry);
        PictureInPictureCommand = new RelayCommand(_ => PictureInPictureService.Toggle(this),
            _ => IsPictureInPictureAvailable);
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

    public string Title { get => _title; set => Set(ref _title, value); }
    public BaseItemDto? CurrentItem => _item;
    public bool HasMedia => _item is not null;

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
        }
    }
    public bool ShowLoading => IsLoading && !HasError;
    /// <summary>Central glass play circle is hidden while loading or showing an error.</summary>
    public bool ShowCenterPlay => !ShowLoading && !HasError;
    public bool IsPlaying
    {
        get => _isPlaying;
        set { if (Set(ref _isPlaying, value)) { OnPropertyChanged(nameof(PlayPauseLabel)); OnPropertyChanged(nameof(PlayPauseGlyph)); } }
    }
    public bool IsPaused
    {
        get => _isPaused;
        private set { if (Set(ref _isPaused, value)) { OnPropertyChanged(nameof(PlayPauseLabel)); OnPropertyChanged(nameof(PlayPauseGlyph)); } }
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
        IReadOnlyList<BaseItemDto>? queue = null) =>
        OpenInternalAsync(item, forceTranscode, queue, preserveQueue: false);

    private async Task OpenInternalAsync(BaseItemDto item, bool forceTranscode,
        IReadOnlyList<BaseItemDto>? queue, bool preserveQueue)
    {
        if (_isOpening) return;
        _isOpening = true;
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
            OnPropertyChanged(nameof(HasMedia));
            OnPropertyChanged(nameof(IsPictureInPictureAvailable));
            OnPropertyChanged(nameof(VideoAspectRatio));
            PictureInPictureCommand.RaiseCanExecuteChanged();
            if (!preserveQueue)
            {
                _queue.Clear();
                if (queue is not null) _queue.AddRange(queue);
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
            IsFullscreen = true;
            _main.SetPlayerImmersive(true);

            var ok = await _playback.StartWithOptionsAsync(full, null, null, null, null, forceTranscode);
            if (!ok)
            {
                if (!HasError)
                    SetError(new PlaybackErrorInfo(PlaybackErrorKind.MediaUnavailable,
                        "The media could not be started. The Emby server may not have a playable source for this item.", true));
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
            IsPaused = false;
            IsPlaying = true;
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
                _main.Settings.Save();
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

    private async Task<BaseItemDto?> FindAdjacentAsync(int delta)
    {
        if (_item is null) return null;

        if (string.Equals(_item.Type, "Episode", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(_item.SeriesId))
        {
            var api = _main.Connection.Api;
            if (api is not null)
            {
                try
                {
                    if (_seriesEpisodes is null || _seriesEpisodesKey != _item.SeriesId)
                    {
                        var result = await api.GetSeriesEpisodesAsync(_item.SeriesId!);
                        _seriesEpisodes = result?.Items ?? new List<BaseItemDto>();
                        _seriesEpisodesKey = _item.SeriesId;
                    }
                    var index = _seriesEpisodes.FindIndex(e => e.Id == _item.Id);
                    if (index >= 0)
                        return PlaybackQueueNavigator.Adjacent(_seriesEpisodes, _item.Id, delta);
                }
                catch (Exception ex)
                {
                    _logger.Warning("Playback", $"Episode navigation could not load series episodes: {ex.Message}");
                }
            }
        }

        return PlaybackQueueNavigator.Adjacent(_queue, _item.Id, delta);
    }

    private async Task UpdateAdjacentStateAsync()
    {
        CanNextVideo = await FindAdjacentAsync(1) is not null;
        CanPreviousVideo = await FindAdjacentAsync(-1) is not null;
    }

    private async Task NavigateAdjacentAsync(int delta)
    {
        if (_isAdvancing || _item is null) return;
        _isAdvancing = true;
        try
        {
            var target = await FindAdjacentAsync(delta);
            if (target is null) return;
            await OpenInternalAsync(target, false, null, preserveQueue: true);
        }
        finally { _isAdvancing = false; }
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
        _main.Navigate(_item is null ? AppPage.Dashboard : AppPage.Details);
    }

    public async Task CloseAsync()
    {
        if (IsPictureInPictureActive) PictureInPictureService.Close();
        await StopAsync();
        IsFullscreen = false;
        _router.SetActive(null);
        _main.Navigate(_item is null ? AppPage.Dashboard : AppPage.Details);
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
            var cache = new ImageCache(api, _logger);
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
        Shuffle = !Shuffle;
        _main.Settings.Current.Playback.Shuffle = Shuffle;
        _main.Settings.Save();
    }

    private void CycleRepeat()
    {
        Repeat = Repeat switch
        {
            RepeatMode.None => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.None
        };
        _main.Settings.Current.Playback.Repeat = Repeat;
        _main.Settings.Save();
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
