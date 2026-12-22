namespace PearUI.Shell;

/// <summary>The numbers behind <see cref="OledCare"/>. Plain C# for the tests.</summary>
internal static class OledCarePlan
{
    public static readonly TimeSpan BetweenShifts = TimeSpan.FromMinutes(10), AskAgain = TimeSpan.FromMinutes(1);
    public const int MinMinutes = 1, MaxMinutes = 60;

    // Round a small rectangle and through its middle: never more than a pixel at a time, and as long on one side as on the other.
    private static readonly (int X, int Y)[] Path =
    {
        (0, 0), (1, 0), (2, 0), (2, 1), (1, 1), (0, 1), (-1, 1), (-2, 1), (-2, 0), (-2, -1), (-1, -1), (0, -1), (1, -1), (2, -1), (1, 0), (0, 0), (-1, 0),
    };

    /// <summary>Whole physical pixels, so text stays as sharp as it was.</summary>
    public static (int X, int Y) Shift(int step) => Path[(int)((uint)step % Path.Length)];
    public static int Steps => Path.Length;

    public static TimeSpan Limit(int minutes) => TimeSpan.FromMinutes(Math.Clamp(minutes, MinMinutes, MaxMinutes));

    /// <summary>When the one timer has to go off: once the PC would have been left alone long enough, or for the next shift.</summary>
    public static TimeSpan Next(TimeSpan idle, TimeSpan limit, TimeSpan sinceShift)
    {
        var wait = limit - idle;
        if (BetweenShifts - sinceShift < wait) wait = BetweenShifts - sinceShift;
        return wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait;
    }

    /// <summary>Does what is playing look like a video? Browsers call everything music, so what plays in one counts as a video.</summary>
    public static bool IsVideo(bool playing, bool saysMusic, string app)
    {
        if (!playing) return false;
        if (!saysMusic) return true;
        return app != null && Browsers.Any(b => app.Contains(b, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] Browsers = { "chrome", "edge", "brave", "firefox", "308046B0AF4A39CB" /* Firefox's own id */, "opera", "vivaldi" };
}
