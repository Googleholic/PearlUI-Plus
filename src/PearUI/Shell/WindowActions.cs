using System.Collections.Concurrent;
using PearUI.Core;
using PearUI.Native;
using PearUI.Tiling;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>Moving and sizing the window you are working in: tiling, centring, sending it to another display.</summary>
internal static class WindowActions
{
    /// <summary>The window to act on: the one in front, unless it is the desktop, the taskbar or PearUI itself.</summary>
    public static IntPtr Target()
    {
        IntPtr h = Win32.GetForegroundWindow();
        if (h == IntPtr.Zero || h == Win32.GetShellWindow()) return IntPtr.Zero;
        Win32.GetWindowThreadProcessId(h, out uint pid);
        if (pid == (uint)Environment.ProcessId) return IntPtr.Zero;
        string cls = Win32.GetClass(h);
        return cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ? IntPtr.Zero : h;
    }

    public static ActionResult NoWindow => ActionResult.Failed(Loc.T("No window to act on (click the window first)"));

    private static TileRect Rect(Win32.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    /// <summary>Places the window on a fraction of its display's work area (0–1 for each of x, y, width and height).</summary>
    public static Task<ActionResult> Place(double fx, double fy, double fw, double fh)
    {
        var h = Target();
        if (h == IntPtr.Zero) return Task.FromResult(NoWindow);
        var area = Rect(Win32.GetMonitorInfoFor(h).rcWork);
        return MoveAsync(h, new(area.X + (int)(area.W * fx), area.Y + (int)(area.H * fy), (int)(area.W * fw), (int)(area.H * fh)));
    }

    private static (IntPtr Window, string Id, int Size) _lastPart;   // UI thread

    /// <summary>Thirds, quarters and the middle: see <see cref="SnapCycle"/>. Again on the same window gives the next size.</summary>
    public static async Task<ActionResult> PlacePart(string id)
    {
        var h = Target();
        if (h == IntPtr.Zero) return NoWindow;
        var sizes = SnapCycle.All[id];
        var area = Rect(Win32.GetMonitorInfoFor(h).rcWork);
        int last = _lastPart.Window == h && _lastPart.Id == id ? _lastPart.Size : -1;
        int size = await Task.Run(() =>
        {
            var (w, ht) = WindowPlacing.MinSize(h);   // asks the window, so not on the UI thread
            return SnapCycle.Next(sizes, area, new(w, ht), Win32.IsZoomed(h) ? default : Rect(Win32.GetFrameBounds(h)), last);
        });
        _lastPart = (h, id, size);
        return await MoveAsync(h, SnapCycle.Rect(sizes[size], area));
    }

    public static Task<ActionResult> Center()
    {
        var h = Target();
        if (h == IntPtr.Zero) return Task.FromResult(NoWindow);
        var area = Rect(Win32.GetMonitorInfoFor(h).rcWork);
        var frame = Rect(Win32.GetFrameBounds(h));
        return MoveAsync(h, frame with { X = area.X + (area.W - frame.W) / 2, Y = area.Y + (area.H - frame.H) / 2 });
    }

    public static void ToggleMaximize()
    {
        var h = Target();
        if (h == IntPtr.Zero) return;
        Win32.ShowWindowAsync(h, Win32.IsZoomed(h) ? Win32.SW_RESTORE : 3 /*SW_MAXIMIZE*/);
    }

    public static void Minimize()
    {
        var h = Target();
        if (h != IntPtr.Zero) WindowControls.WindowAnimator.Minimize(h);
    }

    public static void Close()
    {
        var h = Target();
        if (h != IntPtr.Zero) WindowControls.WindowAnimator.Close(h);
    }

    /// <summary>Sends the window to the next display, keeping its place and size relative to the screen.</summary>
    public static Task<ActionResult> NextDisplay()
    {
        var h = Target();
        if (h == IntPtr.Zero) return Task.FromResult(NoWindow);
        var screens = Forms.Screen.AllScreens;
        if (screens.Length < 2) return Task.FromResult(ActionResult.Done());

        var frame = Win32.GetFrameBounds(h);
        var from = Forms.Screen.FromHandle(h);
        var to = screens[(Array.FindIndex(screens, s => s.DeviceName == from.DeviceName) + 1) % screens.Length];
        var a = from.WorkingArea; var b = to.WorkingArea;
        double sx = (double)b.Width / a.Width, sy = (double)b.Height / a.Height;
        int x = b.Left + (int)((frame.Left - a.Left) * sx), y = b.Top + (int)((frame.Top - a.Top) * sy);
        return MoveAsync(h, new(x, y, (int)((frame.Right - frame.Left) * sx), (int)((frame.Bottom - frame.Top) * sy)), keepTiled: true, maximize: Win32.IsZoomed(h));   // it joins the layout there
    }

    /// <summary>Moves a window so its visible edges land on the given rectangle (Windows adds invisible borders around windows).</summary>
    internal static void MoveTo(IntPtr h, int x, int y, int w, int ht) => _ = MoveAsync(h, new(x, y, w, ht));

    private static readonly ConcurrentDictionary<IntPtr, object> Moves = new();   // window → the move that counts: the latest

    /// <summary>
    /// The move is handed to the window's own program, which carries it out when it gets to it, so one that hangs holds up nothing here. That
    /// also means looking again after a moment: a window that was maximised shows its real borders only once it is restored, and one that came
    /// to a display with another scale has changed its size by itself.
    /// </summary>
    internal static async Task<ActionResult> MoveAsync(IntPtr h, TileRect want, bool keepTiled = false, bool maximize = false)
    {
        if (!keepTiled) Tiler.Release(h);   // placed by hand: automatic tiling lets go of it
        object mine = new();
        Moves[h] = mine;
        bool moved = await Task.Run(async () =>
        {
            try
            {
                var screen = Forms.Screen.FromPoint(new(want.X + want.W / 2, want.Y + want.H / 2)).WorkingArea;
                for (int look = 0; ; look++)
                {
                    var (w, ht) = WindowPlacing.MinSize(h);
                    var to = SnapCycle.Fit(want, new(w, ht), new(screen.X, screen.Y, screen.Width, screen.Height));
                    if (look > 0 && !Win32.IsZoomed(h) && Rect(Win32.GetFrameBounds(h)).Near(to, 1)) return true;
                    if (!WindowPlacing.Move(h, to.X, to.Y, to.W, to.H)) return look > 0;
                    if (maximize) { Win32.ShowWindowAsync(h, Win32.SW_MAXIMIZE); return true; }
                    if (look == 2) return true;
                    await Task.Delay(look == 0 ? 80 : 200);
                    // Moved again, closed, minimised, taken by the mouse or by tiling in the meantime: leave it.
                    if (!Moves.TryGetValue(h, out var latest) || latest != mine || !Win32.IsWindow(h) || Win32.IsIconic(h)
                        || (WindowPlacing.GetAsyncKeyState(1 /*VK_LBUTTON*/) & 0x8000) != 0 || keepTiled && Tiler.Owns(h)) return true;
                }
            }
            finally { Moves.TryRemove(new KeyValuePair<IntPtr, object>(h, mine)); }
        });
        return moved ? ActionResult.Done() : ActionResult.Failed(Loc.T("Windows doesn't allow moving this window. It may be running as administrator."));
    }
}
