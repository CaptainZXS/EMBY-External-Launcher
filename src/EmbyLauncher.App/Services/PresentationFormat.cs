using EmbyLauncher.Core.Models;

namespace EmbyLauncher.App.Services;

/// <summary>
/// Applies the user's date/time format preferences everywhere the UI shows a
/// timestamp. Configured once at startup from <see cref="GeneralSettings"/>.
/// </summary>
public static class PresentationFormat
{
    private static string _date = "yyyy-MM-dd";
    private static string _time = "HH:mm";

    public static void Configure(GeneralSettings general)
    {
        _date = string.IsNullOrWhiteSpace(general.DateFormat) ? "yyyy-MM-dd" : general.DateFormat;
        _time = string.IsNullOrWhiteSpace(general.TimeFormat) ? "HH:mm" : general.TimeFormat;
    }

    public static string Date(DateTime value) => value.ToString(_date);
    public static string Time(DateTime value) => value.ToString(_time);
    public static string DateTime(DateTime value) => Date(value) + " " + Time(value);
    public static string Date(DateTimeOffset value) => Date(value.LocalDateTime);
    public static string Time(DateTimeOffset value) => Time(value.LocalDateTime);
    public static string DateTime(DateTimeOffset value) => DateTime(value.LocalDateTime);
}
