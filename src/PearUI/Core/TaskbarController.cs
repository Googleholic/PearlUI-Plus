using System.Runtime.InteropServices;
using System.Windows.Threading;
using PearUI.Native;
using Microsoft.Win32;

namespace PearUI.Core;

/// <summary>
/// Hides the Windows taskbar while PearUI runs and restores it on exit.
/// The taskbar is switched to auto-hide first so it stops reserving screen space.
/// </summary>
public static class TaskbarController
{
    private static bool _hidden;
    private static int _originalState = -1;
    private static DispatcherTimer _keeper;

    private static IEnumerable<IntPtr> TaskbarWindows()
    {
        var main = Win32.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr after = IntPtr.Zero;
        while ((after = Win32.FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            yield return after;
    }

    private static int GetState()
    {
        var abd = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>(), hWnd = Win32.FindWindow("Shell_TrayWnd", null) };
        return (int)Win32.SHAppBarMessage(Win32.ABM_GETSTATE, ref abd).ToInt64();
    }

    private static void SetState(int state)
    {
        var abd = new Win32.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Win32.APPBARDATA>(),
            hWnd = Win32.FindWindow("Shell_TrayWnd", null),
            lParam = (IntPtr)state,
        };
        Win32.SHAppBarMessage(Win32.ABM_SETSTATE, ref abd);
    }

    public static void Hide()
    {
        if (_hidden) return;
        _originalState = GetState();
        SaveOriginalState(_originalState);
        if ((_originalState & Win32.ABS_AUTOHIDE) == 0 && EdgeIsFree()) SetState(_originalState | Win32.ABS_AUTOHIDE);   // else Keep does, once it can
        foreach (var h in TaskbarWindows()) Win32.ShowWindow(h, Win32.SW_HIDE);
        _hidden = true;

        Watch();
    }

    // ---------- keeping it hidden ----------
    // Explorer brings the taskbar back by itself: when a monitor wakes, when the Start menu opens, when it restarts. Windows says so at once, and
    // a thread of its own answers, because at such a moment the UI thread is busy putting the menu bar and Dock back.
    private static readonly object Gate = new();
    private static Dispatcher _watch;
    private static Thread _thread;
    private static Win32.WinEventDelegate _proc;   // kept: Windows calls it
    private static IntPtr _hook;
    private static uint _explorer;
    private static int _looks;

    private static void Watch()
    {
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _watch = Dispatcher.CurrentDispatcher;
            ready.Set();
            _proc = (_, _, hwnd, idObject, _, _, _) =>
            {
                if (idObject == 0 && hwnd != IntPtr.Zero && Win32.GetClass(hwnd) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") HideNow(hwnd);
            };
            // Once a second as well: an Explorer that was started again is another process to listen to.
            _keeper = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
            _keeper.Tick += (_, _) => Keep();
            _keeper.Start();
            Keep();
            Dispatcher.Run();
            if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
            (_hook, _explorer) = (IntPtr.Zero, 0);
        }) { IsBackground = true, Name = "Taskbar" };
        thread.SetApartmentState(ApartmentState.STA);
        _thread?.Join(1000);   // the one before has let go of Explorer
        _thread = thread;
        thread.Start();
        ready.Wait();          // so Show always has something to stop
    }

    private static void Keep()
    {
        var main = Win32.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(main, out uint pid);
            if (pid != _explorer && pid != 0)
            {
                if (_hook != IntPtr.Zero) Win32.UnhookWinEvent(_hook);
                _hook = Win32.SetWinEventHook(Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, pid, 0, Win32.WINEVENT_OUTOFCONTEXT);
                _explorer = pid;
                _looks = 0;
            }
            if (_looks++ % 5 == 0) KeepAutoHide();   // Explorer has to answer this one, so not every second
        }
        foreach (var h in TaskbarWindows()) HideNow(h);
    }

    // A hidden taskbar that isn't set to auto-hide still reserves its strip, so windows snap short of the bottom of the screen. The setting can be
    // switched off while PearUI runs (by Windows, or by a PearUI that is closing as this one starts), and nothing announces that.
    private static void KeepAutoHide()
    {
        lock (Gate)   // never after Show has put the user's own setting back
        {
            if (!_hidden) return;
            int state = GetState();
            bool on = (state & Win32.ABS_AUTOHIDE) != 0;
            if (Asking.ShouldAsk(on, Environment.TickCount64, EdgeIsFree)) SetState(state | Win32.ABS_AUTOHIDE);
        }
    }

    private static readonly AutoHideAsking Asking = new();

    /// <summary>
    /// Whether the taskbar could auto-hide at the bottom of its screen now. Windows allows one auto-hiding bar per edge, and for a moment another one
    /// can be there: the second screen's taskbar while screens wake, say. Asked then, Explorer refuses with a message box. Who holds the edge is
    /// something Windows doesn't always say, so this tries to take it, with a window nobody sees, and gives it straight back.
    /// </summary>
    private static bool EdgeIsFree()
    {
        var taskbar = Win32.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero) return false;
        var edge = new Win32.APPBARDATA { cbSize = Marshal.SizeOf<Win32.APPBARDATA>(), uEdge = Win32.ABE_BOTTOM, rc = Win32.GetMonitorInfoFor(taskbar).rcMonitor };
        var ask = edge;
        if (Win32.SHAppBarMessage(Win32.ABM_GETAUTOHIDEBAREX, ref ask) == taskbar) return true;

        using var window = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("PearUI taskbar edge", 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000) /*WS_POPUP, not shown*/, ExtendedWindowStyle = 0x80 /*WS_EX_TOOLWINDOW*/,
        });
        edge.hWnd = window.Handle;
        var take = edge;
        take.lParam = (IntPtr)1;
        if (Win32.SHAppBarMessage(Win32.ABM_SETAUTOHIDEBAREX, ref take) == IntPtr.Zero) return false;
        var giveBack = edge;
        Win32.SHAppBarMessage(Win32.ABM_SETAUTOHIDEBAREX, ref giveBack);
        return true;
    }

    private static void HideNow(IntPtr taskbar)
    {
        lock (Gate)   // never just after Show has given it back
            if (_hidden && Win32.IsWindowVisible(taskbar)) Win32.ShowWindow(taskbar, Win32.SW_HIDE);
    }

    public static void Show()
    {
        if (!_hidden)
        {
            // A previous session may have crashed with the taskbar hidden.
            RestoreIfCrashed();
            return;
        }
        lock (Gate) _hidden = false;   // first, or it would be hidden again at once
        _watch?.BeginInvokeShutdown(DispatcherPriority.Send);
        _watch = null;
        foreach (var h in TaskbarWindows()) Win32.ShowWindow(h, Win32.SW_SHOW);
        if (_originalState >= 0) SetState(_originalState);
        ClearOriginalState();
    }

    // Persist the original state so a crash never leaves the user without a taskbar.
    private const string Key = @"Software\PearUI";

    private static void SaveOriginalState(int state)
    {
        try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.SetValue("TaskbarOriginalState", state); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private static void ClearOriginalState()
    {
        try { using var k = Registry.CurrentUser.CreateSubKey(Key); k.DeleteValue("TaskbarOriginalState", false); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    public static void RestoreIfCrashed()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            if (k?.GetValue("TaskbarOriginalState") is int state)
            {
                foreach (var h in TaskbarWindows()) Win32.ShowWindow(h, Win32.SW_SHOW);
                SetState(state);
                ClearOriginalState();
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
