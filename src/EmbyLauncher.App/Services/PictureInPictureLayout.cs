using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Pure Picture-in-Picture rules: pin (topmost) behavior, window sizing that
/// preserves the video's aspect ratio, and screen-edge placement. Kept free of
/// WPF window state so the rules can be verified in code-level tests.
/// </summary>
public static class PictureInPictureLayout
{
    public const double PreferredWidth = 460;
    public const double MinWidth = 280;
    public const double MaxWidth = 720;
    public const double DefaultAspectRatio = 16.0 / 9.0;
    public const double EdgeMargin = 18;

    public static double NormalizeAspectRatio(double aspectRatio) =>
        double.IsFinite(aspectRatio) && aspectRatio is >= 0.25 and <= 4.0
            ? aspectRatio
            : DefaultAspectRatio;

    public static bool ShouldStayOnTop(PipPinMode mode, bool isPlaying, bool isPaused) => mode switch
    {
        PipPinMode.Always => true,
        PipPinMode.Never => false,
        PipPinMode.WhilePlaying => isPlaying && !isPaused,
        _ => true
    };

    public static PipPinMode NextPinMode(PipPinMode mode) => mode switch
    {
        PipPinMode.Always => PipPinMode.Never,
        PipPinMode.Never => PipPinMode.WhilePlaying,
        _ => PipPinMode.Always
    };

    public static string PinModeLabel(PipPinMode mode) => mode switch
    {
        PipPinMode.Always => "Pin: Always on top",
        PipPinMode.Never => "Pin: Never on top",
        PipPinMode.WhilePlaying => "Pin: While playing",
        _ => "Pin: Always on top"
    };

    public static (double Width, double Height) ComputeSize(double aspectRatio, double workAreaWidth,
        double workAreaHeight)
    {
        var ratio = NormalizeAspectRatio(aspectRatio);
        var areaW = Math.Max(320, workAreaWidth);
        var areaH = Math.Max(240, workAreaHeight);
        var width = Math.Clamp(Math.Min(PreferredWidth, areaW * 0.42), MinWidth, Math.Min(MaxWidth, areaW - EdgeMargin * 2));
        var height = width / ratio;
        var maxHeight = Math.Max(160, areaH * 0.62);
        if (height > maxHeight)
        {
            height = maxHeight;
            width = height * ratio;
        }
        if (width < MinWidth)
        {
            width = Math.Min(MinWidth, areaW - EdgeMargin * 2);
            height = width / ratio;
        }
        return (Math.Round(width), Math.Round(height));
    }

    public static (double Left, double Top) ComputeInitialPosition(double width, double height,
        double workAreaLeft, double workAreaTop, double workAreaWidth, double workAreaHeight,
        double margin = EdgeMargin)
    {
        var maxLeft = workAreaLeft + Math.Max(0, workAreaWidth - width - margin);
        var maxTop = workAreaTop + Math.Max(0, workAreaHeight - height - margin);
        var left = Math.Clamp(workAreaLeft + workAreaWidth - width - margin, workAreaLeft, maxLeft);
        var top = Math.Clamp(workAreaTop + workAreaHeight - height - margin, workAreaTop, maxTop);
        return (Math.Round(left), Math.Round(top));
    }
}
