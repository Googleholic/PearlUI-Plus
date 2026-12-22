namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>Times and percentages as the card writes them. Plain C# so the tests can link it.</summary>
public static class UsageText
{
    /// <summary>From here on a bar is red.</summary>
    public const double High = 90;

    /// <summary>Rounded down, as Claude Code does: 99.6% is not used up.</summary>
    public static string Percent(double? percent) => percent is double p ? Math.Floor(p + 1e-9) + "%" : "–";

    public static string Left(TimeSpan left)
    {
        if (left < TimeSpan.FromMinutes(1)) return "1m";
        if (left.TotalDays >= 1) return $"{(int)left.TotalDays}d {left.Hours}h";
        return left.TotalHours >= 1 ? $"{(int)left.TotalHours}h {left.Minutes}m" : $"{left.Minutes}m";
    }

    public static string Ago(TimeSpan ago) =>
        ago.TotalSeconds < 60 ? Math.Max(0, (int)ago.TotalSeconds) + "s"
        : ago.TotalMinutes < 60 ? (int)ago.TotalMinutes + "m"
        : ago.TotalHours < 48 ? (int)ago.TotalHours + "h" : (int)ago.TotalDays + "d";
}
