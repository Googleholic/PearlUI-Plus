namespace PearUI.Themes;

/// <summary>How far the mouse wheel moves a page. Plain C# so the tests can link it.</summary>
internal static class WheelMath
{
    private const double Notch = 120, Line = 36;

    /// <summary>In pixels, downwards when positive. A notch is as many lines as Windows is set to (three), a touchpad sends small parts of one.</summary>
    /// <param name="lines">Windows' setting: lines for a notch, -1 for a whole page, 0 for a wheel that does nothing.</param>
    public static double Distance(int delta, int lines, double viewport)
    {
        double page = Math.Max(0, viewport) * 0.9;   // never past something unseen
        return -delta / Notch * (lines < 0 ? page : Math.Min(lines * Line, page));
    }

    /// <summary>The same for a list that scrolls by whole rows. What is left of a touchpad's small steps is kept in <paramref name="rest"/> for the next one.</summary>
    public static int Rows(int delta, int lines, double viewport, ref double rest)
    {
        double page = Math.Max(1, viewport - 1), by = -delta / Notch * (lines < 0 ? page : Math.Min(lines, page));
        if (Math.Sign(by) != Math.Sign(rest)) rest = 0;   // turned round
        int whole = (int)Math.Truncate(Math.Round(rest + by, 6));
        rest = rest + by - whole;
        return whole;
    }

    /// <param name="going">Where it is already on its way to, or null when it is at rest.</param>
    public static double Target(double offset, double? going, double by, double end) => Math.Clamp((going ?? offset) + by, 0, Math.Max(0, end));

    /// <summary>Whether there is more in that direction; at the end the page around it moves instead.</summary>
    public static bool CanMove(double offset, double? going, double by, double end) => Math.Abs(Target(offset, going, by, end) - (going ?? offset)) > 0.5;
}
