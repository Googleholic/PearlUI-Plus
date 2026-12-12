using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>
/// Browsers and Electron apps (Brave, Chrome, Edge, Claude) draw their page in a child window. When a monitor sleeps, Windows takes it for
/// unplugged, minimises what was on it and brings it back when it wakes, and that child can be left tens of thousands of pixels away from its
/// window: the app runs on, but all there is to see is an empty frame. Putting the child back where it belongs brings the page back at once.
/// </summary>
internal sealed class SurfaceRepair : IDisposable
{
    private const string Surface = "Intermediate D3D Window";
    private const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    private static readonly double[] Looks = { 0.4, 1.5, 4, 10 };   // seconds: after a wake the windows come back one by one

    private readonly Win32.WinEventDelegate _proc;   // kept: Windows calls it
    private readonly IntPtr _hook;
    private readonly DispatcherTimer _timer = new();
    private int _look;

    public SurfaceRepair()
    {
        _proc = (_, _, _, _, _, _, _) => Soon();
        _hook = Win32.SetWinEventHook(EVENT_SYSTEM_MINIMIZEEND, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _proc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        _timer.Tick += (_, _) => Look();
        WindowTracker.Instance.ForegroundChanged += Soon;
        SystemEvents.DisplaySettingsChanged += OnDisplays;
        Soon();
    }

    private void OnDisplays(object sender, EventArgs e) => _timer.Dispatcher.BeginInvoke(Soon);

    private void Soon()
    {
        _look = 0;
        _timer.Interval = TimeSpan.FromSeconds(Looks[0]);
        _timer.Stop();
        _timer.Start();
    }

    private void Look()
    {
        _timer.Stop();
        try { RepairAll(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        if (++_look >= Looks.Length) return;
        _timer.Interval = TimeSpan.FromSeconds(Looks[_look] - Looks[_look - 1]);
        _timer.Start();
    }

    private static void RepairAll()
    {
        for (IntPtr h = IntPtr.Zero; (h = Win32.FindWindowEx(IntPtr.Zero, h, "Chrome_WidgetWin_1", null)) != IntPtr.Zero;)
            if (Win32.IsWindowVisible(h) && !Win32.IsIconic(h)) Repair(h);
    }

    /// <summary>Puts the window's drawing surface back if none of it is inside the window.</summary>
    internal static bool Repair(IntPtr hwnd)
    {
        IntPtr surface = Win32.FindWindowEx(hwnd, IntPtr.Zero, Surface, null);
        if (surface == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var w) || !Win32.GetWindowRect(surface, out var s)) return false;
        if (w.Width <= 0 || w.Height <= 0 || s.Width <= 0 || s.Height <= 0) return false;
        if (s.Left < w.Right && s.Right > w.Left && s.Top < w.Bottom && s.Bottom > w.Top) return false;   // where it should be
        return Win32.SetWindowPos(surface, IntPtr.Zero, 0, 0, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | 0x4000 /*SWP_ASYNCWINDOWPOS: never wait for the app*/);
    }

    public void Dispose()
    {
        _timer.Stop();
        if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
        WindowTracker.Instance.ForegroundChanged -= Soon;
        SystemEvents.DisplaySettingsChanged -= OnDisplays;
    }
}
