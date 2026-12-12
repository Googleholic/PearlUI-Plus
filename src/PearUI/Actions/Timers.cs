using System.Windows.Threading;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>A countdown started from search, shown as a live activity. It lives as long as PearUI runs.</summary>
internal static class Timers
{
    /// <summary>UI thread.</summary>
    public static void Start(TimeSpan length, string label)
    {
        string title = string.IsNullOrEmpty(label) ? Loc.F("{0} timer", ActionQuery.Describe(length)) : label;
        var activity = Activities.Start(title, "\uE916", canCancel: true);
        DateTime end = DateTime.UtcNow + length;   // by the clock, so it is right after the PC slept
        var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        void Show()
        {
            var left = end - DateTime.UtcNow;
            activity.Report(Math.Clamp(1 - left / length, 0, 1), Clock(left));
        }
        tick.Tick += (_, _) =>
        {
            if (activity.Cancelled.IsCancellationRequested) { tick.Stop(); activity.Done(); return; }
            if (DateTime.UtcNow < end) { Show(); return; }
            tick.Stop();
            activity.Done(Loc.T("Time's up"));
            System.Media.SystemSounds.Exclamation.Play();
            NotificationBanners.ShowOwn(Loc.T("Time's up"), title);
        };
        Show();
        tick.Start();
        if (!Outcome.ActivitiesShow) ShortcutToast.Show(null, title);   // nothing else would say that it runs
    }

    /// <summary>"9:32", "1:05:00". Rounded up, so it starts at the full time.</summary>
    private static string Clock(TimeSpan left)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(left.TotalSeconds)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
