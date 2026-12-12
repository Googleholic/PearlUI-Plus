using System.Windows;
using System.Windows.Interop;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>
/// Makes one of PearUI's own ordinary windows (Settings, About This PC, Activity Monitor) count as an app. Without this the window
/// is not in the Dock, Alt+Tab or Mission Control, and with the Windows taskbar hidden there is nothing to bring it back with once
/// another app is in front of it: it looks as if it disappeared.
/// Stage Manager only takes windows that can be minimized (a window that cannot is taken for a dialog), so these get a minimize
/// box too; they still cannot be resized.
/// </summary>
internal static class OwnAppWindow
{
    public static void Track(Window window, string name, bool resizable = false)
    {
        window.ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.CanMinimize;
        IntPtr registered = IntPtr.Zero;
        string exe = Environment.ProcessPath;
        void Register()
        {
            registered = new WindowInteropHelper(window).Handle;
            WindowTracker.Instance.RegisterOwnWindow(registered, exe, name);
        }
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Register();
        else window.SourceInitialized += (_, _) => Register();
        window.Activated += (_, _) => WindowTracker.Instance.NotifyOwnActivated(new WindowInteropHelper(window).Handle);
        // The first Activated comes before the window has registered itself: say it again once it is drawn.
        window.ContentRendered += (_, _) => { if (window.IsActive) WindowTracker.Instance.NotifyOwnActivated(registered); };
        window.Closed += (_, _) => WindowTracker.Instance.UnregisterOwnWindow(registered);
    }

    /// <summary>
    /// In front of whatever is open. Activate() is not enough: a shortcut such as Ctrl+Shift+Esc is taken before Windows sees it, so Windows
    /// does not let PearUI come forward and the window opened behind the app in use.
    /// </summary>
    public static void BringForward(Window window)
    {
        IntPtr h = new WindowInteropHelper(window).Handle;
        Win32.ActivateWindow(h);
        if (Win32.GetForegroundWindow() == h) return;
        // Windows still said no: at least put it on top of the other windows, without keeping it there.
        const uint flags = Win32.SWP_NOSIZE | Win32.SWP_NOMOVE | Win32.SWP_NOACTIVATE;
        Win32.SetWindowPos(h, Win32.HWND_TOPMOST, 0, 0, 0, 0, flags);
        Win32.SetWindowPos(h, Win32.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
    }
}
