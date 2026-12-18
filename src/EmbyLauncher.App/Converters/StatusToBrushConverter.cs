using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace EmbyLauncher.App.Converters;

/// <summary>
/// Maps a semantic status kind ("ok", "warn", "error", "accent", "muted") to
/// the matching theme brush, so view models stay free of WPF types.
/// </summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = (value as string)?.ToLowerInvariant() switch
        {
            "ok" or "success" or "connected" => "SuccessBrush",
            "warn" or "warning" or "auth" => "Accent2Brush",
            "error" or "fail" => "ErrorBrush",
            "accent" or "info" => "AccentBrush",
            _ => "MutedBrush"
        };
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
