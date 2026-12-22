using System.Windows.Threading;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>
/// The one check, several times a second, for a game or full-screen app in front. The menu bars and the Docks all have to know at once: a window
/// left over a game for a moment makes it give up full screen. Windows is asked once per display and check, however many of them there are.
/// Use it on the UI thread.
/// </summary>
internal static class FullScreenWatch
{
    private static readonly List<Action> Lookers = new();
    private static readonly Dictionary<(int, int), bool> Answers = new();   // by display, during one check
    private static DispatcherTimer _timer;
    private static bool _checking;

    /// <param name="look">Called at every check. What it asks with <see cref="On"/> is shared with the others.</param>
    public static void Add(Action look)
    {
        if (Lookers.Contains(look)) return;
        Lookers.Add(look);
        if (_timer == null)
        {
            _timer = new DispatcherTimer();
            _timer.Tick += (_, _) => Check();
            Efficiency.Changed += SetPace;
            SetPace();
        }
        _timer.Start();
    }

    public static void Remove(Action look)
    {
        if (Lookers.Remove(look) && Lookers.Count == 0) _timer.Stop();
    }

    private static void SetPace() => _timer.Interval = Efficiency.Interval(Poll.DockEdge) / (Efficiency.Active ? 2 : 1);   // the Dock's own checks go every second time then

    private static void Check()
    {
        Answers.Clear();
        _checking = true;
        try
        {
            foreach (var look in Lookers.ToArray())
                try { look(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // one that fails must not keep the others over a game
        }
        finally { _checking = false; }
    }

    /// <summary>Is a full-screen app or a game in front on this display?</summary>
    public static bool On(Win32.RECT display)
    {
        if (!_checking) return WindowTracker.Instance.IsFullScreenOn(display);
        if (!Answers.TryGetValue((display.Left, display.Top), out bool full))
            Answers[(display.Left, display.Top)] = full = WindowTracker.Instance.IsFullScreenOn(display);
        return full;
    }
}
