using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EmbyLauncher.App.ViewModels;
using EmbyLauncher.Core.Models;
using EmbyLauncher.Core.Remote;
using EmbyLauncher.Core.Services;

namespace EmbyLauncher.App.Services.Remote;

/// <summary>
/// Bridges the Core Emby Remote protocol to the launcher's real in-app
/// playback implementation. It never keeps a simulated player state: status
/// comes from PlaybackManager/VideoPlayerViewModel/AudioPlayerViewModel and
/// commands invoke the same playback methods as the on-screen controls.
/// </summary>
public sealed class EmbyRemotePlaybackController : IRemotePlaybackController
{
    private readonly MainViewModel _main;

    public EmbyRemotePlaybackController(MainViewModel main) => _main = main;

    public Task<RemotePlaybackState> GetStateAsync(CancellationToken ct = default) =>
        RunOnUiAsync(BuildState);

    public Task<RemoteCommandResult> ExecuteAsync(string commandId, CancellationToken ct = default) =>
        RunOnUiAsync(() => ExecuteOnUiAsync(commandId, ct));

    private static Task<T> RunOnUiAsync<T>(Func<T> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return Task.FromResult(action());
        return dispatcher.InvokeAsync(action).Task;
    }

    private static Task<T> RunOnUiAsync<T>(Func<Task<T>> action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) return action();
        return dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    private RemotePlaybackState BuildState()
    {
        var playback = _main.Connection.Playback;
        var session = playback?.Session;
        var item = playback?.CurrentItem ?? session?.CurrentItem;
        var hasMedia = item is not null && session?.HasSession == true;
        var state = new RemotePlaybackState
        {
            HasMedia = hasMedia,
            ItemId = item?.Id,
            Title = item?.Name ?? string.Empty,
            Subtitle = item is null ? string.Empty : BuildSubtitle(item),
            MediaType = item?.MediaType ?? item?.Type,
            IsAudio = string.Equals(item?.MediaType, "Audio", StringComparison.OrdinalIgnoreCase),
            IsPaused = session?.IsPaused == true,
            IsPlaying = hasMedia && session?.IsPaused != true && (playback?.IsPlaying ?? false),
            CanSeek = playback?.ActiveSource?.CanSeek ?? true,
            PositionTicks = session?.PositionTicks ?? 0,
            DurationTicks = session?.RunTimeTicks is > 0
                ? session.RunTimeTicks
                : item?.RunTimeTicks ?? 0,
            Volume = session?.VolumeLevel ?? (int)Math.Round(
                Math.Clamp(_main.Settings.Current.Playback.DefaultVolume, 0f, 1f) * 100),
            IsMuted = session?.IsMuted ?? false,
            AudioStreamIndex = session?.AudioStreamIndex,
            SubtitleStreamIndex = session?.SubtitleStreamIndex,
            ChapterTitle = string.Equals(stateMediaType(item), "Audio", StringComparison.OrdinalIgnoreCase) ||
                           playback?.IsExternalPlayback == true
                ? string.Empty
                : _main.VideoPlayerVm?.CurrentChapterTitle ?? string.Empty
        };
        if (!hasMedia)
        {
            state.PositionTicks = 0;
            state.DurationTicks = 0;
            state.IsPlaying = false;
            state.IsPaused = false;
            state.IsAudio = false;
            state.ChapterTitle = string.Empty;
            state.AudioStreamIndex = null;
            state.SubtitleStreamIndex = null;
        }
        state.State = !hasMedia ? "idle" : state.IsPaused ? "paused" : state.IsPlaying ? "playing" : "stopped";
        return state;
    }

    private static string? stateMediaType(BaseItemDto? item) => item?.MediaType;

    private static string BuildSubtitle(BaseItemDto item)
    {
        if (string.Equals(item.Type, "Episode", StringComparison.OrdinalIgnoreCase))
        {
            var code = item.ParentIndexNumber.HasValue && item.IndexNumber.HasValue
                ? $"S{item.ParentIndexNumber:00}E{item.IndexNumber:00}"
                : string.Empty;
            return string.Join(" · ", new[] { code, item.SeriesName }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        if (string.Equals(item.MediaType, "Audio", StringComparison.OrdinalIgnoreCase))
        {
            return string.Join(" · ", new[] { item.AlbumArtist, item.Album }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        if (string.Equals(item.Type, "Series", StringComparison.OrdinalIgnoreCase) && item.ChildCount is { } seasons)
            return $"{seasons} season{(seasons == 1 ? string.Empty : "s")}";
        if (string.Equals(item.Type, "Season", StringComparison.OrdinalIgnoreCase) && item.ChildCount is { } episodes)
            return $"{episodes} episode{(episodes == 1 ? string.Empty : "s")}";
        if (item.ProductionYear is { } year) return year.ToString();
        return item.Type ?? string.Empty;
    }

    private async Task<RemoteCommandResult> ExecuteOnUiAsync(string commandId, CancellationToken ct)
    {
        var definition = RemoteCommands.Get(commandId);
        if (definition is null)
            return RemoteCommandResult.Fail("UNKNOWN_COMMAND", "Unknown command.");

        var initial = BuildState();
        var playback = _main.Connection.Playback;
        var session = playback?.Session;
        var video = _main.VideoPlayerVm;
        var audio = _main.AudioPlayerVm;
        var isAudio = initial.HasMedia && initial.IsAudio;
        var isVideo = initial.HasMedia && !initial.IsAudio;
        var isExternalVideo = isVideo && playback?.IsExternalPlayback == true;

        RemoteCommandResult Result(RemoteCommandResult? failure = null)
        {
            var state = BuildState();
            return failure ?? RemoteCommandResult.Success(state);
        }

        RemoteCommandResult Fail(string code, string message) =>
            RemoteCommandResult.Fail(code, message, initial);

        try
        {
            switch (commandId)
            {
                case "play.toggle":
                case "play.toggleAlt":
                {
                    if ((isAudio || isExternalVideo) && playback is not null && session is not null)
                    {
                        await playback.SetPausedAsync(!session.IsPaused, ct);
                        return Result();
                    }
                    if (isVideo && video is not null)
                    {
                        await video.TogglePlayAsync();
                        return Result();
                    }
                    if (audio?.HasActiveQueue == true)
                    {
                        await audio.TogglePlaybackAsync();
                        return Result();
                    }
                    if (video?.HasMedia == true)
                    {
                        await video.TogglePlayAsync();
                        return Result();
                    }
                    return Fail("NO_PLAYBACK", "Nothing is playing on the PC.");
                }

                case "play.stop":
                {
                    if (isExternalVideo && playback is not null)
                    {
                        await playback.StopAsync(ct);
                        return Result();
                    }
                    if (isVideo && video is not null)
                    {
                        await video.StopAndCloseAsync();
                        return Result();
                    }
                    if (isAudio && audio is not null)
                    {
                        await audio.StopAsync();
                        return Result();
                    }
                    if (playback is not null && initial.HasMedia)
                    {
                        await playback.StopAsync(ct);
                        return Result();
                    }
                    if (audio?.HasActiveQueue == true)
                    {
                        await audio.StopAsync();
                        return Result();
                    }
                    return Fail("NO_PLAYBACK", "Nothing is playing on the PC.");
                }

                case "play.rewind":
                case "play.rewindArrow":
                    return await SeekRelativeAsync(initial, TimeSpan.FromSeconds(-10).Ticks, ct);
                case "play.fastForward":
                case "play.fastForwardArrow":
                    return await SeekRelativeAsync(initial, TimeSpan.FromSeconds(10).Ticks, ct);
                case "play.skipBackward":
                    return await SeekRelativeAsync(initial, TimeSpan.FromSeconds(-30).Ticks, ct);
                case "play.skipForward":
                    return await SeekRelativeAsync(initial, TimeSpan.FromSeconds(30).Ticks, ct);

                case "play.previous":
                {
                    if (isAudio && audio is not null)
                    {
                        await audio.PreviousTrackAsync();
                        return Result();
                    }
                    if (isExternalVideo && playback is not null)
                    {
                        if (!await playback.CanGoAdjacentAsync(-1, ct))
                            return Fail("NO_ADJACENT_MEDIA", "No previous item is available.");
                        if (!await playback.GoAdjacentAsync(-1, ct))
                            return Fail("PLAYBACK_FAILED", "The external player could not switch to the previous item.");
                        return Result();
                    }
                    if (isVideo && video is not null)
                    {
                        if (!video.CanPreviousVideo)
                            return Fail("NO_ADJACENT_MEDIA", "No previous item is available.");
                        await video.GoPreviousVideoAsync();
                        return Result();
                    }
                    return Fail("NO_PLAYBACK", "Nothing is playing on the PC.");
                }

                case "play.next":
                {
                    if (isAudio && audio is not null)
                    {
                        await audio.NextTrackAsync();
                        return Result();
                    }
                    if (isExternalVideo && playback is not null)
                    {
                        if (!await playback.CanGoAdjacentAsync(1, ct))
                            return Fail("NO_ADJACENT_MEDIA", "No next item is available.");
                        if (!await playback.GoAdjacentAsync(1, ct))
                            return Fail("PLAYBACK_FAILED", "The external player could not switch to the next item.");
                        return Result();
                    }
                    if (isVideo && video is not null)
                    {
                        if (!video.CanNextVideo)
                            return Fail("NO_ADJACENT_MEDIA", "No next item is available.");
                        await video.GoNextVideoAsync();
                        return Result();
                    }
                    return Fail("NO_PLAYBACK", "Nothing is playing on the PC.");
                }

                case "chapter.previous":
                {
                    if (isExternalVideo)
                        return Fail("UNSUPPORTED", "Chapter navigation is not available for external player playback.");
                    if (!isVideo || video is null)
                        return Fail("NO_CHAPTERS", "Chapter navigation is only available for video playback.");
                    if (!video.CanPreviousChapter)
                        return Fail("NO_CHAPTERS", "No previous chapter is available.");
                    await video.PreviousChapterAsync();
                    return Result();
                }

                case "chapter.next":
                {
                    if (isExternalVideo)
                        return Fail("UNSUPPORTED", "Chapter navigation is not available for external player playback.");
                    if (!isVideo || video is null)
                        return Fail("NO_CHAPTERS", "Chapter navigation is only available for video playback.");
                    if (!video.CanNextChapter)
                        return Fail("NO_CHAPTERS", "No next chapter is available.");
                    await video.NextChapterAsync();
                    return Result();
                }

                case "play.audio":
                {
                    if (isExternalVideo)
                        return Fail("UNSUPPORTED", "Audio track selection is not available for external player playback.");
                    if (!isVideo || video is null)
                        return Fail("NO_PLAYBACK", "Video playback is required to change audio tracks.");
                    if (video.AudioTracks.Count(t => t.Index >= 0) <= 1)
                        return Fail("UNSUPPORTED", "No alternate audio tracks are available.");
                    await video.CycleAudioTrackAsync();
                    return Result();
                }

                case "play.subtitle":
                {
                    if (isExternalVideo)
                        return Fail("UNSUPPORTED", "Subtitle selection is not available for external player playback.");
                    if (!isVideo || video is null)
                        return Fail("NO_PLAYBACK", "Video playback is required to change subtitle tracks.");
                    if (video.SubtitleTracks.Count <= 1)
                        return Fail("UNSUPPORTED", "No alternate subtitle tracks are available.");
                    await video.CycleSubtitleTrackAsync();
                    return Result();
                }

                case "play.fullscreen":
                {
                    if (isExternalVideo)
                        return Fail("UNSUPPORTED", "Fullscreen control is not available for external player playback.");
                    if (!isVideo || video is null)
                        return Fail("NO_PLAYBACK", "Video playback is required for fullscreen control.");
                    video.IsFullscreen = !video.IsFullscreen;
                    return Result();
                }

                case "play.selected":
                {
                    var item = _main.Details.Item;
                    if (_main.CurrentPage == AppPage.Details && item is not null && item.IsFolder != true)
                    {
                        await _main.PlayItemAsync(item);
                        return Result();
                    }
                    return Fail("NO_SELECTION", "Open an item's details page on the PC first.");
                }

                case "volume.down":
                case "volume.up":
                case "volume.mute":
                case "volume.muteAlt":
                    return await ChangeVolumeAsync(commandId, initial, playback, ct);

                case "nav.home":
                    _main.Navigate(_main.IsConnected ? AppPage.Dashboard : AppPage.Setup);
                    return Result();

                case "nav.back":
                case "nav.backAlt":
                    return await NavigateBackAsync();

                case "nav.forward":
                    return Fail("UNSUPPORTED", "Forward navigation is not available in the launcher.");

                case "nav.scrollUp":
                case "nav.scrollDown":
                case "nav.end":
                    return ScrollActivePage(commandId, initial);

                default:
                    return Fail("UNSUPPORTED", "This control is not supported by the launcher.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return RemoteCommandResult.Fail("SERVER_SHUTDOWN", "Remote server is shutting down.", initial);
        }
    }

    private async Task<RemoteCommandResult> SeekRelativeAsync(RemotePlaybackState initial, long deltaTicks,
        CancellationToken ct)
    {
        if (!initial.HasMedia || _main.Connection.Playback is null)
            return RemoteCommandResult.Fail("NO_PLAYBACK", "Nothing is playing on the PC.", initial);
        if (!initial.CanSeek || initial.DurationTicks <= 0)
            return RemoteCommandResult.Fail("NOT_SEEKABLE", "This media cannot be seeked.", initial);
        var target = Math.Clamp(initial.PositionTicks + deltaTicks, 0, initial.DurationTicks);
        await _main.Connection.Playback.SeekAsync(target, ct);
        return RemoteCommandResult.Success(BuildState());
    }

    private async Task<RemoteCommandResult> ChangeVolumeAsync(string commandId, RemotePlaybackState initial,
        PlaybackManager? playback, CancellationToken ct)
    {
        if (!initial.HasMedia || playback is null)
            return RemoteCommandResult.Fail("NO_PLAYBACK", "Nothing is playing on the PC.", initial);

        var level = initial.Volume;
        var muted = initial.IsMuted;
        switch (commandId)
        {
            case "volume.down": level = Math.Clamp(level - 5, 0, 100); break;
            case "volume.up": level = Math.Clamp(level + 5, 0, 100); break;
            case "volume.mute":
            case "volume.muteAlt":
                muted = !muted;
                if (!muted && level == 0)
                {
                    var fallback = (int)Math.Round(Math.Clamp(
                        _main.Settings.Current.Playback.DefaultVolume, 0f, 1f) * 100);
                    level = fallback > 0 ? fallback : 80;
                }
                break;
        }

        await playback.SetVolumeAsync(level, muted, ct);
        var normalized = level / 100f;
        if (Math.Abs(_main.Settings.Current.Playback.DefaultVolume - normalized) > 0.001f)
        {
            var previous = _main.Settings.Current.Playback.DefaultVolume;
            _main.Settings.Current.Playback.DefaultVolume = normalized;
            var save = _main.Settings.Save();
            if (!save.Success)
            {
                _main.Settings.Current.Playback.DefaultVolume = previous;
                _main.Logger.Warning("Remote", "Could not save volume preference: " + save.Error);
                return RemoteCommandResult.Fail("STORAGE_ERROR",
                    "The volume changed but the preference could not be saved: " + (save.Error ?? "storage error"),
                    BuildState());
            }
        }
        return RemoteCommandResult.Success(BuildState());
    }

    private async Task<RemoteCommandResult> NavigateBackAsync()
    {
        var current = _main.CurrentPage;
        if (current == AppPage.VideoPlayer && _main.VideoPlayerVm is not null)
        {
            await _main.VideoPlayerVm.CloseAsync();
            return RemoteCommandResult.Success(BuildState());
        }
        if (current == AppPage.Libraries)
        {
            if (_main.Library.CanGoBack)
            {
                _main.Library.BackCommand.Execute(null);
                return RemoteCommandResult.Success(BuildState());
            }
            _main.Navigate(_main.IsConnected ? AppPage.Dashboard : AppPage.Setup);
            return RemoteCommandResult.Success(BuildState());
        }
        if (current == AppPage.Details)
        {
            _main.Navigate(_main.IsConnected ? AppPage.Libraries : AppPage.Setup);
            return RemoteCommandResult.Success(BuildState());
        }
        if (current != AppPage.Dashboard && current != AppPage.Setup)
        {
            _main.Navigate(_main.IsConnected ? AppPage.Dashboard : AppPage.Setup);
            return RemoteCommandResult.Success(BuildState());
        }
        return RemoteCommandResult.Success(BuildState());
    }

    private RemoteCommandResult ScrollActivePage(string commandId, RemotePlaybackState state)
    {
        var window = Application.Current?.MainWindow;
        if (window is null)
            return RemoteCommandResult.Fail("UNSUPPORTED", "No scrollable page is open.", state);

        var candidates = new List<ScrollViewer>();
        CollectScrollViewers(window, candidates);
        var target = candidates
            .Where(s => s.IsVisible && s.ActualWidth > 180 && s.ActualHeight > 140 && s.ScrollableHeight > 0)
            .OrderByDescending(s => s.ActualWidth * s.ActualHeight)
            .FirstOrDefault();
        if (target is null)
            return RemoteCommandResult.Fail("UNSUPPORTED", "No scrollable page is open.", state);

        switch (commandId)
        {
            case "nav.end":
                target.ScrollToVerticalOffset(target.ScrollableHeight);
                break;
            case "nav.scrollUp":
                target.ScrollToVerticalOffset(Math.Max(0, target.VerticalOffset - target.ViewportHeight * 0.85));
                break;
            case "nav.scrollDown":
                target.ScrollToVerticalOffset(Math.Min(target.ScrollableHeight,
                    target.VerticalOffset + target.ViewportHeight * 0.85));
                break;
        }
        return RemoteCommandResult.Success(state);
    }

    private static void CollectScrollViewers(DependencyObject node, List<ScrollViewer> results)
    {
        if (node is ScrollViewer viewer) results.Add(viewer);
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            CollectScrollViewers(VisualTreeHelper.GetChild(node, i), results);
    }
}
