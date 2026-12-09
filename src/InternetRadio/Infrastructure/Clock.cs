namespace InternetRadio.Infrastructure;

/// <summary>
/// How the app shows a time of day: "4:30 PM" (the default) or "16:30", as Settings → Time format says. Everything the
/// app shows goes through here; files meant for other programs (CSV exports, the log) keep 24-hour times.
/// </summary>
public static class Clock
{
    private static readonly string[] Hours24 = Enumerable.Range(0, 24).Select(h => h.ToString("00")).ToArray();
    private static readonly string[] Hours12 = Enumerable.Range(0, 12).Select(h => (h == 0 ? 12 : h).ToString()).ToArray();

    /// <summary>Times read "16:30" rather than "4:30 PM".</summary>
    public static bool Use24Hour { get; set; }

    /// <summary>What an hour picker offers: "00" to "23", or "12", "1" … "11" next to an AM/PM picker.</summary>
    public static IReadOnlyList<string> Hours => Use24Hour ? Hours24 : Hours12;

    public static IReadOnlyList<string> Periods { get; } = new[] { "AM", "PM" };

    public static string Time(DateTime t) => Time(t.Hour, t.Minute);

    public static string Time(int hour, int minute) =>
        Use24Hour ? $"{hour:00}:{minute:00}" : $"{Twelve(hour)}:{minute:00} {Period(hour)}";

    /// <summary>An hour as its picker shows it.</summary>
    public static string HourText(int hour) => Use24Hour ? hour.ToString("00") : Twelve(hour).ToString();

    public static string Period(int hour) => hour < 12 ? "AM" : "PM";

    /// <summary>The hour (0–23) an hour picker's text stands for; in 12-hour times it stays on <paramref name="current"/>'s side of noon.</summary>
    public static int? ParseHour(string? text, int current)
    {
        if (!int.TryParse(text, out int h)) return null;
        if (Use24Hour) return h is >= 0 and <= 23 ? h : null;
        return h is >= 1 and <= 12 ? h % 12 + (current >= 12 ? 12 : 0) : null;
    }

    /// <summary>The same hour moved to the morning or the afternoon.</summary>
    public static int WithPeriod(int hour, string? period) => period switch
    {
        "AM" => hour % 12,
        "PM" => hour % 12 + 12,
        _ => hour,
    };

    private static int Twelve(int hour) => hour % 12 == 0 ? 12 : hour % 12;
}
