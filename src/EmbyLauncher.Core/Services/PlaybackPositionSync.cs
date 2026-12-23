namespace EmbyLauncher.Core.Services;

/// <summary>
/// Percentage-based position math used when moving between videos of
/// different durations. The current playback fraction is preserved:
/// <c>newPosition = (position / duration) * newDuration</c>.
/// </summary>
public static class PlaybackPositionSync
{
    private const long OneSecondTicks = 10_000_000;

    /// <summary>Capture the current playback fraction in the 0..1 range.</summary>
    public static double CaptureFraction(long positionTicks, long durationTicks)
    {
        if (durationTicks <= 0 || positionTicks <= 0) return 0;
        if (positionTicks >= durationTicks) return 1;
        return Math.Clamp((double)positionTicks / durationTicks, 0, 1);
    }

    /// <summary>Normalize a captured or externally supplied fraction.</summary>
    public static double NormalizeFraction(double fraction)
    {
        if (double.IsNaN(fraction) || double.IsInfinity(fraction)) return 0;
        return Math.Clamp(fraction, 0, 1);
    }

    /// <summary>
    /// Convert a playback fraction into a position for the new duration.
    /// Returns 0 when the new duration is unknown.
    /// </summary>
    public static long CalculateTargetTicks(double fraction, long newDurationTicks)
    {
        if (newDurationTicks <= 0) return 0;
        return (long)Math.Round(NormalizeFraction(fraction) * newDurationTicks);
    }

    /// <summary>
    /// Keep a target position inside the seekable range. A small guard before
    /// the end prevents a carried-over 100% position from seeking directly to
    /// the end of the new media and firing a false completion.
    /// </summary>
    public static long ClampSeekTarget(long targetTicks, long durationTicks)
    {
        if (durationTicks <= 0 || targetTicks <= 0) return 0;
        var margin = Math.Min(OneSecondTicks, durationTicks / 10);
        var maximum = Math.Max(0, durationTicks - margin);
        return Math.Clamp(targetTicks, 0, maximum);
    }

    /// <summary>Full calculation for a single previous/next navigation.</summary>
    public static long CalculateSeekTarget(long currentPositionTicks, long currentDurationTicks,
        long newDurationTicks)
    {
        if (currentDurationTicks <= 0 || newDurationTicks <= 0) return 0;
        var fraction = CaptureFraction(currentPositionTicks, currentDurationTicks);
        return ClampSeekTarget(CalculateTargetTicks(fraction, newDurationTicks), newDurationTicks);
    }
}
