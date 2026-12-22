namespace PearUI.MenuBar;

/// <summary>
/// When the clock has to be drawn again: each second only while it shows them, otherwise as the minute turns. Plain C# so the tests can link it.
/// </summary>
internal static class ClockPace
{
    /// <param name="custom">The user's own format, or nothing.</param>
    /// <param name="showSeconds">The setting that counts without one.</param>
    public static bool HasSeconds(string custom, bool showSeconds)
    {
        custom = custom?.Trim();
        if (string.IsNullOrEmpty(custom)) return showSeconds;
        if (custom.Length == 1) return "sTFGOoRrUu".Contains(custom[0]);   // .NET's ready-made formats with seconds in them
        char quote = '\0';
        for (int i = 0; i < custom.Length; i++)
        {
            char c = custom[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '\'' or '"') quote = c;
            else if (c == '\\') i++;
            else if (c is 's' or 'f' or 'F') return true;
        }
        return false;
    }

    /// <summary>How long until the next second or minute begins, and a moment more so that a timer that is a little early doesn't show the old one.</summary>
    public static TimeSpan Wait(DateTime now, bool seconds)
    {
        long unit = seconds ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMinute;
        return TimeSpan.FromTicks(unit - now.Ticks % unit) + TimeSpan.FromMilliseconds(20);
    }
}
