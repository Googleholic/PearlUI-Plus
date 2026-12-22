using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>
/// Says that the pointer has begun to move, for everything that has to follow it closely while it does and has nothing to do while it lies still.
/// One look 10 times a second for all of them, not on the UI thread, which is only called when there is news. (A mouse hook or raw input would be
/// told of every move, up to 8000 times a second.)
/// </summary>
internal static class PointerWatch
{
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(100);

    private static event Action Moved;
    private static Timer _timer;
    private static Dispatcher _ui;
    private static Win32.POINT _at;
    private static int _telling;

    /// <summary>Calls <paramref name="moved"/> on this thread (the UI thread), again and again for as long as the pointer moves.</summary>
    public static void Start(Action moved)
    {
        Moved -= moved;
        Moved += moved;
        _ui = Dispatcher.CurrentDispatcher;
        _timer ??= new Timer(_ => Look(), null, Every, Every);
    }

    public static void Stop(Action moved)
    {
        Moved -= moved;
        if (Moved != null) return;
        _timer?.Dispose();
        _timer = null;
    }

    private static void Look()
    {
        if (!Win32.GetCursorPos(out var p) || p.X == _at.X && p.Y == _at.Y) return;
        _at = p;
        if (Interlocked.Exchange(ref _telling, 1) == 1) return;   // the UI thread is busy: once is enough
        _ui.BeginInvoke(DispatcherPriority.Input, () =>
        {
            Interlocked.Exchange(ref _telling, 0);
            try { Moved?.Invoke(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        });
    }
}
