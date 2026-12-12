namespace PearUI.MenuBar;

internal enum ActivityState { Running, Done, Failed }

/// <param name="Left">null: not known.</param>
internal readonly record struct ActivityInfo(ActivityState State, double? Fraction, TimeSpan? Left);

/// <summary>What the menu bar says when several things are going on. Free of WPF, for the tests.</summary>
internal static class ActivityPick
{
    /// <summary>
    /// The one to show: the running one nearest its end, else a failure, else one that just finished; -1 for none. The one shown now stays
    /// unless another is clearly nearer, so two that run side by side don't take turns.
    /// </summary>
    public static int Choose(IReadOnlyList<ActivityInfo> all, int shown = -1)
    {
        int best = -1;
        for (int i = 0; i < all.Count; i++)
            if (best < 0 || Distance(all[i]) < Distance(all[best])) best = i;
        if (shown < 0 || shown >= all.Count || all[shown].State != ActivityState.Running || all[best].State != ActivityState.Running) return best;
        return Distance(all[shown]) <= Distance(all[best]) * 1.25 ? shown : best;
    }

    /// <summary>How many there are besides the one that is shown. One that has finished well no longer counts.</summary>
    public static int Others(IReadOnlyList<ActivityInfo> all, int shown) => all.Where((a, i) => i != shown && a.State != ActivityState.Done).Count();

    /// <summary>"62%", and never 100% before it is done; null when it is not known.</summary>
    public static string Percent(double? fraction) => fraction is double f ? Math.Clamp((int)Math.Floor(f * 100 + 1e-6), 0, 99) + "%" : null;

    // Seconds to go when known; the ones without a time come after every one with, and the unknown ones last.
    private static double Distance(ActivityInfo a) => a.State switch
    {
        ActivityState.Done => 1e15,
        ActivityState.Failed => 1e14,
        _ => a.Left is TimeSpan t ? Math.Max(1, t.TotalSeconds) : a.Fraction is double f ? 1e8 * (1.01 - f) : 1e12,
    };
}
