using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PearUI.Native;

namespace PearUI.ActivityMonitor;

/// <summary>Asks a program to close its windows, or ends it. What may be ended is up to <see cref="QuitRules"/>.</summary>
internal static class Quitting
{
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)] private static extern bool Post(IntPtr window, uint message, IntPtr w, IntPtr l);

    /// <summary>The windows a person would close to quit it. Of Explorer only the folders: the desktop and the taskbar would offer to shut down the PC.</summary>
    public static List<IntPtr> WindowsOf(int pid, string name)
    {
        var found = new List<IntPtr>();
        bool explorer = QuitRules.IsExplorer(name);
        Win32.EnumWindows((h, _) =>
        {
            if (!Win32.IsWindowVisible(h) || Win32.GetWindow(h, Win32.GW_OWNER) != IntPtr.Zero) return true;
            string kind = Win32.GetClass(h);
            if (explorer && kind is not ("CabinetWClass" or "ExploreWClass")) return true;
            Win32.GetWindowThreadProcessId(h, out uint owner);
            if (kind == "ApplicationFrameWindow") owner = Inside(h, owner);
            if (owner == pid) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>Store apps are shown in a frame that belongs to Windows: the app is the process of the window inside it.</summary>
    private static uint Inside(IntPtr frame, uint framePid)
    {
        uint app = framePid;
        Win32.EnumChildWindows(frame, (child, _) =>
        {
            Win32.GetWindowThreadProcessId(child, out uint p);
            if (p == framePid) return true;
            app = p;
            return false;
        }, IntPtr.Zero);
        return app;
    }

    /// <summary>Like a click on the close button of each. Null, or why none of them could be asked (they run as administrator).</summary>
    public static string Ask(List<IntPtr> windows)
    {
        int asked = 0;
        string why = null;
        foreach (var h in windows)
            if (Post(h, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero)) asked++; else why = new Win32Exception().Message;
        return asked > 0 ? null : why;
    }

    /// <summary>Ends it with what it started. Null, or why something is still there. Not on the UI thread.</summary>
    public static string Force(int pid, long started)
    {
        var all = SystemProcesses.Read() ?? throw new InvalidOperationException("Windows did not list the processes.");
        string why = null;
        foreach (var p in QuitRules.ToEnd(pid, started, Environment.ProcessId, all.Select(p => new ProcLink(p.Pid, p.Parent, p.Started, p.Name)).ToList()))
            try
            {
                using var process = Process.GetProcessById(p.Pid);
                if (process.StartTime.ToFileTimeUtc() == p.Started) process.Kill();
            }
            catch (ArgumentException) { }            // ended by itself
            catch (InvalidOperationException) { }    // the same, a moment later
            catch (Win32Exception ex)
            {
                why ??= ex.Message;
                if (p.Pid == pid) break;   // it stays, so what it started stays too
            }
        return why;
    }
}
