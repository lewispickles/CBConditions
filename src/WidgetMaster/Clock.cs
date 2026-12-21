namespace WidgetMaster;

/// <summary>Local time. Dev aid: set WIDGETMASTER_NOW (e.g. 2026-12-22T10:00) to start the app at another date.</summary>
public static class Clock
{
    static readonly TimeSpan Offset =
        DateTime.TryParse(Environment.GetEnvironmentVariable("WIDGETMASTER_NOW"), System.Globalization.CultureInfo.InvariantCulture, out var t)
            ? t - DateTime.Now : TimeSpan.Zero;

    public static DateTime Now => DateTime.Now + Offset;
    public static DateOnly Today => DateOnly.FromDateTime(Now);
}
