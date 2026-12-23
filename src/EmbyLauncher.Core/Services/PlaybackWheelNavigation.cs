namespace EmbyLauncher.Core.Services;

/// <summary>
/// Pure decision logic for mouse-wheel video navigation in the internal player.
/// Direction mapping is configurable ("UpPrevious" = wheel up for previous
/// video, wheel down for next) and the sensitivity is the number of notches
/// required per skip.
/// </summary>
public static class PlaybackWheelNavigation
{
    public const string UpPrevious = "UpPrevious";
    public const string UpNext = "UpNext";
    public const int MinimumSensitivity = 1;
    public const int MaximumSensitivity = 5;

    public static int ClampSensitivity(int value) =>
        Math.Clamp(value, MinimumSensitivity, MaximumSensitivity);

    /// <summary>Returns -1 for previous video, +1 for next video, 0 for no movement.</summary>
    public static int DirectionFor(int wheelDelta, string? wheelDirection)
    {
        if (wheelDelta == 0) return 0;
        var upMeansPrevious = !string.Equals(wheelDirection, UpNext, StringComparison.OrdinalIgnoreCase);
        var wheelUp = wheelDelta > 0;
        return wheelUp == upMeansPrevious ? -1 : 1;
    }
}

/// <summary>
/// Accumulates consecutive wheel notches in the same direction so a user can
/// require multiple notches per skip, while reversing direction or pausing
/// resets the partial count.
/// </summary>
public sealed class WheelNavigationAccumulator
{
    private static readonly TimeSpan ResetWindow = TimeSpan.FromMilliseconds(1400);
    private int _direction;
    private int _notches;
    private DateTime _lastUtc = DateTime.MinValue;

    public int PendingNotches => _notches;

    public void Reset()
    {
        _direction = 0;
        _notches = 0;
        _lastUtc = DateTime.MinValue;
    }

    /// <summary>
    /// Registers one wheel event. Returns 0 while still accumulating, or the
    /// navigation direction (-1 previous, +1 next) once the configured number
    /// of notches has been reached.
    /// </summary>
    public int Push(int wheelDelta, string? wheelDirection, int sensitivity, DateTime utcNow)
    {
        var direction = PlaybackWheelNavigation.DirectionFor(wheelDelta, wheelDirection);
        if (direction == 0) return 0;

        if (_direction != direction ||
            (_lastUtc != DateTime.MinValue && utcNow - _lastUtc > ResetWindow))
        {
            _direction = direction;
            _notches = 0;
        }
        _lastUtc = utcNow;
        _notches++;

        var required = PlaybackWheelNavigation.ClampSensitivity(sensitivity);
        if (_notches < required) return 0;

        _notches = 0;
        _direction = 0;
        _lastUtc = DateTime.MinValue;
        return direction;
    }
}
