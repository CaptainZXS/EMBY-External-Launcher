namespace EmbyLauncher.Core.Services;

/// <summary>
/// Pure chapter navigation rules shared by the video player and tests.
/// Chapters are ordered by their Emby start position; no chapters are invented.
/// </summary>
public static class PlaybackChapterNavigator
{
    /// <summary>How far into a chapter the user must be before Previous restarts it.</summary>
    public static readonly long RestartThresholdTicks = TimeSpan.FromSeconds(3).Ticks;

    public static List<PlaybackChapter> Normalize(IEnumerable<PlaybackChapter>? chapters)
    {
        if (chapters is null) return new List<PlaybackChapter>();
        var result = chapters
            .Where(c => c.StartTicks >= 0)
            .OrderBy(c => c.StartTicks)
            .ToList();
        for (var i = 0; i < result.Count; i++)
            result[i].Index = i;
        return result;
    }

    /// <summary>Index of the chapter containing <paramref name="positionTicks"/>, or -1.</summary>
    public static int CurrentIndex(IReadOnlyList<PlaybackChapter> chapters, long positionTicks)
    {
        if (chapters.Count == 0) return -1;
        var index = -1;
        for (var i = 0; i < chapters.Count; i++)
        {
            if (chapters[i].StartTicks <= positionTicks) index = i;
            else break;
        }
        // Before the first chapter marker: treat the first chapter as current
        // when its marker is 0 or the media starts before it.
        return index < 0 ? 0 : index;
    }

    /// <summary>Target ticks for the next chapter, or null when at the last chapter.</summary>
    public static long? Next(IReadOnlyList<PlaybackChapter> chapters, long positionTicks)
    {
        if (chapters.Count == 0) return null;
        var current = CurrentIndex(chapters, positionTicks);
        if (current < 0 || current + 1 >= chapters.Count) return null;
        var target = chapters[current + 1].StartTicks;
        return target > positionTicks ? target : null;
    }

    /// <summary>
    /// Target ticks for the previous chapter. If playback has progressed past the
    /// restart threshold inside the current chapter, restart the current chapter;
    /// otherwise jump to the previous chapter (or 0 when there is none).
    /// </summary>
    public static long? Previous(IReadOnlyList<PlaybackChapter> chapters, long positionTicks)
    {
        if (chapters.Count == 0) return null;
        var current = CurrentIndex(chapters, positionTicks);
        if (current < 0) return null;
        var currentStart = chapters[current].StartTicks;
        if (positionTicks - currentStart >= RestartThresholdTicks)
            return currentStart;
        if (current > 0) return chapters[current - 1].StartTicks;
        return positionTicks > 0 ? 0 : null;
    }
}
