using System.Windows.Threading;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>
/// The one check for a game or full-screen app in front. The menu bars and the Docks all have to know at once: a window left over a game for a
/// moment makes it give up full screen. So it looks 10 times a second for as long as something is happening to the window in front (it came to the
/// front, or it moves or changes size) and shortly after, and once a second otherwise.
/// Windows is asked once per display and check, however many of them there are. Use it on the UI thread.
/// </summary>
internal static class FullScreenWatch
{
    // A game changes its window several times on its way to full screen, and the bars come back 0.7 seconds after it has gone.
    private const int Settle = 2500;   // ms
    private static readonly TimeSpan Busy = TimeSpan.FromMilliseconds(100);

    private static readonly List<Action> Lookers = new();
    private static readonly Dictionary<(int, int), bool> Answers = new();   // by display, during one check
    private static DispatcherTimer _timer;
    private static bool _checking;
    private static IntPtr _front;
    private static long _busyUntil;

    /// <param name="look">Called at every check. What it asks with <see cref="On"/> is shared with the others.</param>
    public static void Add(Action look)
    {
        if (Lookers.Contains(look)) return;
        Lookers.Add(look);
        if (_timer == null)
        {
            _timer = new DispatcherTimer();
            _timer.Tick += (_, _) => Check();
            // (Not for every ForegroundChanged: that also comes for titles, and some change all the time.)
            WindowTracker.Instance.ForegroundChanged += () => { if (Win32.GetForegroundWindow() != _front) Check(); };
            WindowTracker.Instance.ForegroundMoved += _ => Hurry();
            GameDetector.AboutToActivate += Hurry;
        }
        Hurry();
        _timer.Start();
    }

    public static void Remove(Action look)
    {
        if (Lookers.Remove(look) && Lookers.Count == 0) _timer.Stop();
    }

    /// <summary>Something is happening to the window in front: look often for a while.</summary>
    private static void Hurry()
    {
        if (!_timer.Dispatcher.CheckAccess()) { _timer.Dispatcher.BeginInvoke(Hurry); return; }   // a game may be started from any thread
        _busyUntil = Environment.TickCount64 + Settle;
        if (_timer.Interval != Busy) _timer.Interval = Busy;
    }

    private static void Check()
    {
        if (Lookers.Count == 0) return;
        IntPtr front = Win32.GetForegroundWindow();
        if (front != _front) { _front = front; Hurry(); }
        else if (_timer.Interval == Busy && Environment.TickCount64 > _busyUntil) _timer.Interval = Efficiency.Interval(Poll.FullScreen);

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
