using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Emby.ApiClient.Model;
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
    private readonly AppPlaybackFacade _playback;
    private readonly PlaybackEngineRouter _router;
    private readonly LibVlcEngine _engine;
    private readonly MainViewModel _main;
    private readonly AppLogger _logger;

    private BaseItemDto? _item;
    private string _title = "Video player";
    private string _subtitle = string.Empty;
    private string _errorText = string.Empty;
    private string _playbackInfo = string.Empty;
    private long _positionTicks;
    private long _durationTicks;
    private int _volume = 80;
    private bool _isMuted;
    private bool _isLoading;
    private bool _isPlaying;
    private bool _isFullscreen;
    private int _selectedAudio = -1;
    private int _selectedSubtitle = -1;

    public VideoPlayerViewModel(AppPlaybackFacade playback, PlaybackEngineRouter router,
        LibVlcEngine engine, MainViewModel main, AppLogger logger)
    {
        _playback = playback;
        _router = router;
        _engine = engine;
        _main = main;
        _logger = logger;
        engine.UiStatusChanged += OnStatus;
        playback.Message += (_, message) => ErrorText = message;

        TogglePlayCommand = new RelayCommand(_ => _ = TogglePlayAsync());
        StopCommand = new RelayCommand(_ => _ = StopAsync());
        SeekCommand = new RelayCommand(p => Seek(p));
        VolumeCommand = new RelayCommand(p => SetVolume(p));
        MuteCommand = new RelayCommand(_ => _ = ToggleMuteAsync());
        FullscreenCommand = new RelayCommand(_ => IsFullscreen = !IsFullscreen);
        BackCommand = new RelayCommand(_ => _ = CloseAsync());
        SelectAudioCommand = new RelayCommand(p => _ = SelectAudioAsync(p));
        SelectSubtitleCommand = new RelayCommand(p => _ = SelectSubtitleAsync(p));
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

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string ErrorText { get => _errorText; set => Set(ref _errorText, value); }
    public string PlaybackInfo { get => _playbackInfo; set => Set(ref _playbackInfo, value); }
    public long PositionTicks { get => _positionTicks; set => Set(ref _positionTicks, value); }
    public long DurationTicks { get => _durationTicks; set => Set(ref _durationTicks, value); }
    public double PositionFraction => DurationTicks > 0 ? Math.Clamp((double)PositionTicks / DurationTicks, 0, 1) : 0;
    public string PositionText => TimeSpan.FromTicks(PositionTicks).ToString(@"hh\:mm\:ss");
    public string DurationText => TimeSpan.FromTicks(DurationTicks).ToString(@"hh\:mm\:ss");
    public void SeekFromFraction(double value)
    {
        if (DurationTicks > 0) _ = SeekAsync((long)(DurationTicks * Math.Clamp(value, 0, 1)));
    }
    private Task SeekAsync(long ticks) => _playback.SeekAsync(ticks);
    public int Volume { get => _volume; set => Set(ref _volume, value); }
    public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public bool IsPlaying
    {
        get => _isPlaying;
        set { if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseLabel)); }
    }
    public string PlayPauseLabel => IsPlaying ? "❚❚  Pause" : "▶  Play";
    public double VolumeFraction => Volume / 100.0;
    public bool IsFullscreen { get => _isFullscreen; set => Set(ref _isFullscreen, value); }
    public int SelectedAudioIndex { get => _selectedAudio; set { if (Set(ref _selectedAudio, value)) _ = SelectAudioAsync(value); } }
    public int SelectedSubtitleIndex { get => _selectedSubtitle; set { if (Set(ref _selectedSubtitle, value)) _ = SelectSubtitleAsync(value); } }

    public ObservableCollection<TrackOption> AudioTracks { get; } = new();
    public ObservableCollection<TrackOption> SubtitleTracks { get; } = new();

    public async Task OpenAsync(BaseItemDto item, bool forceTranscode = false)
    {
        IsLoading = true;
        ErrorText = string.Empty;
        _item = item;
        Title = item.Name ?? "Video";
        Subtitle = string.Join(" · ", new[] { item.Type, item.ProductionYear?.ToString() }.Where(s => !string.IsNullOrWhiteSpace(s)));
        _router.SetActive(_engine);
        try
        {
            var ok = await _playback.StartWithOptionsAsync(item, null, null, null, null, forceTranscode);
            if (!ok)
            {
                ErrorText = "The video could not be started. Check the server stream and playback settings.";
                IsLoading = false;
                return;
            }
            var source = _playback.ActiveSource;
            if (source is not null)
            {
                var video = source.VideoTrack;
                PlaybackInfo = string.Join(" · ", new[]
                {
                    source.IsTranscode ? "Transcode" : "Direct stream",
                    video is null ? string.Empty : $"{video.Width}x{video.Height}",
                    video?.FrameRate is { } fps ? $"{fps:0.00} fps" : string.Empty,
                    video?.Codec ?? string.Empty,
                    source.AudioTracks.FirstOrDefault()?.Codec ?? string.Empty,
                    source.BitrateKbps is { } b ? $"{b} kbps" : string.Empty
                }.Where(s => !string.IsNullOrWhiteSpace(s)));

                AudioTracks.Clear();
                AudioTracks.Add(new TrackOption { Index = -1, Name = "None" });
                foreach (var track in source.AudioTracks)
                    AudioTracks.Add(new TrackOption { Index = track.Index, Name = string.IsNullOrWhiteSpace(track.DisplayTitle) ? $"{track.Codec} ({track.Language})" : track.DisplayTitle });
                SubtitleTracks.Clear();
                SubtitleTracks.Add(new TrackOption { Index = -1, Name = "Off" });
                foreach (var track in source.SubtitleTracks)
                    SubtitleTracks.Add(new TrackOption { Index = track.Index, Name = string.IsNullOrWhiteSpace(track.DisplayTitle) ? $"{track.Codec} ({track.Language})" : track.DisplayTitle });
                _selectedAudio = source.AudioTracks.FirstOrDefault(t => t.IsDefault)?.Index ?? source.AudioTracks.FirstOrDefault()?.Index ?? -1;
                _selectedSubtitle = source.SubtitleTracks.FirstOrDefault(t => t.IsDefault)?.Index ?? -1;
                OnPropertyChanged(nameof(SelectedAudioIndex));
                OnPropertyChanged(nameof(SelectedSubtitleIndex));
            }
            await SetVolumeAsync(_main.Settings.Current.Playback.DefaultVolume);
            IsPlaying = true;
        }
        catch (Exception ex)
        {
            _logger.Error("Playback", "Video player failed.", ex);
            ErrorText = ex.Message;
        }
        finally { IsLoading = false; }
    }

    private void OnStatus(object? sender, PlaybackStatusSnapshot status)
    {
        void Apply()
        {
            PositionTicks = status.PositionTicks;
            DurationTicks = status.DurationTicks;
            OnPropertyChanged(nameof(PositionFraction));
            OnPropertyChanged(nameof(PositionText));
            OnPropertyChanged(nameof(DurationText));
            IsPlaying = status.State is PlaybackStateKind.Playing or PlaybackStateKind.Opening;
            if (status.State is PlaybackStateKind.Completed or PlaybackStateKind.Stopped)
                IsPlaying = false;
        }
        if (Application.Current?.Dispatcher.CheckAccess() == true) Apply();
        else Application.Current?.Dispatcher.Invoke(Apply);
    }

    private async Task TogglePlayAsync()
    {
        if (IsPlaying) await _playback.SetPausedAsync(true);
        else await _playback.SetPausedAsync(false);
        IsPlaying = !IsPlaying || _engine.IsPlaying;
    }

    private void Seek(object? parameter)
    {
        if (parameter is null || DurationTicks <= 0) return;
        var fraction = Convert.ToDouble(parameter);
        _ = _playback.SeekAsync((long)(DurationTicks * Math.Clamp(fraction, 0, 1)));
    }

    public void SetVolumeFraction(double fraction)
    {
        Volume = Math.Clamp((int)(fraction * 100), 0, 100);
        _ = _playback.SetVolumeAsync(Volume, IsMuted);
    }

    private void SetVolume(object? parameter)
    {
        if (parameter is null) return;
        Volume = Math.Clamp((int)(Convert.ToDouble(parameter) * 100), 0, 100);
        _ = _playback.SetVolumeAsync(Volume, IsMuted);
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

    public async Task StopAsync()
    {
        await _playback.StopAsync();
        IsPlaying = false;
        PositionTicks = 0;
    }

    public async Task CloseAsync()
    {
        await StopAsync();
        IsFullscreen = false;
        _router.SetActive(null);
        _main.Navigate(_item is null ? AppPage.Details : AppPage.Details);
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
        playback.Message += (_, message) => ErrorText = message;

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
        void Apply()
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
        }
        if (Application.Current?.Dispatcher.CheckAccess() == true) Apply();
        else Application.Current?.Dispatcher.Invoke(Apply);
    }

    public async Task StopAsync()
    {
        await _playback.StopAsync();
        IsPlaying = false;
        PositionTicks = 0;
    }
}
