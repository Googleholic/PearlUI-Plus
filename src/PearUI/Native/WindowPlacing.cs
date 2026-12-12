using System.Runtime.InteropServices;

namespace PearUI.Native;

/// <summary>What tiling needs from Windows: moving other programs' windows without ever waiting for them, and naming the screens.</summary>
internal static class WindowPlacing
{
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;
    private const int SW_SHOWMINNOACTIVE = 7, WPF_RESTORETOMAXIMIZED = 2, WPF_ASYNCWINDOWPLACEMENT = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public Win32.POINT min, max;
        public Win32.RECT normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public Win32.POINT reserved, maxSize, maxPosition, minTrack, maxTrack; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public Win32.RECT monitor, work;
        public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string text;
        public int flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string key;
    }

    private delegate bool MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr AskMinMax(IntPtr hwnd, uint msg, IntPtr w, ref MINMAXINFO info, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfoEx(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")] private static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE d, uint flags);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);

    /// <summary>The invisible resize borders around the visible window: left, top, right, bottom.</summary>
    private static (int L, int T, int R, int B) Borders(IntPtr hwnd)
    {
        if (!Win32.IsIconic(hwnd) && !Win32.IsZoomed(hwnd) && Win32.GetWindowRect(hwnd, out var r))
        {
            var f = Win32.GetFrameBounds(hwnd);
            int l = f.Left - r.Left, t = f.Top - r.Top, right = r.Right - f.Right, b = r.Bottom - f.Bottom;
            // Anything else is a window caught halfway through a change.
            if (Math.Min(Math.Min(l, t), Math.Min(right, b)) >= 0 && Math.Max(Math.Max(l, t), Math.Max(right, b)) < 40) return (l, t, right, b);
        }
        uint dpi = Win32.GetDpiForWindow(hwnd);
        if (dpi == 0) dpi = 96;
        int side = GetSystemMetricsForDpi(32 /*SM_CXSIZEFRAME*/, dpi) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, dpi) - 1;
        return (side, 0, side, side);
    }

    /// <summary>Puts the visible edges of a window on this rectangle, restoring it first if it is maximised. False when Windows refuses.</summary>
    public static bool Move(IntPtr hwnd, int x, int y, int w, int h)
    {
        var b = Borders(hwnd);
        if (Win32.IsZoomed(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_SHOWNOACTIVATE);
        return Win32.SetWindowPos(hwnd, IntPtr.Zero, x - b.L, y - b.T, w + b.L + b.R, h + b.T + b.B,
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS);
    }

    // Placements count from the corner of the work area, not of the screen.
    private static (int X, int Y) Origin(IntPtr hwnd)
    {
        var m = Win32.GetMonitorInfoFor(hwnd);
        return (m.rcWork.Left - m.rcMonitor.Left, m.rcWork.Top - m.rcMonitor.Top);
    }

    /// <summary>Where a maximised window goes when it is restored (its whole rectangle, borders included).</summary>
    public static bool TryNormal(IntPtr hwnd, out Win32.RECT normal)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        normal = default;
        if (!GetWindowPlacement(hwnd, ref p)) return false;
        var (ox, oy) = Origin(hwnd);
        normal = new(p.normal.Left + ox, p.normal.Top + oy, p.normal.Right + ox, p.normal.Bottom + oy);
        return true;
    }

    /// <summary>
    /// Sets where a window goes when it is restored, leaving a minimised one minimised. With <paramref name="maximized"/> it is maximised
    /// and the rectangle is one from <see cref="TryNormal"/>; otherwise it is the visible edges.
    /// </summary>
    public static void SetNormal(IntPtr hwnd, int x, int y, int w, int h, bool maximized)
    {
        var p = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref p)) return;
        var (ox, oy) = Origin(hwnd);
        if (!maximized)
        {
            var b = Borders(hwnd);
            (x, y, w, h) = (x - b.L, y - b.T, w + b.L + b.R, h + b.T + b.B);
        }
        p.normal = new(x - ox, y - oy, x - ox + w, y - oy + h);
        bool iconic = Win32.IsIconic(hwnd);
        p.flags = WPF_ASYNCWINDOWPLACEMENT | (iconic && maximized ? WPF_RESTORETOMAXIMIZED : 0);
        p.showCmd = iconic ? SW_SHOWMINNOACTIVE : maximized ? Win32.SW_MAXIMIZE : Win32.SW_SHOWNOACTIVATE;
        SetWindowPlacement(hwnd, ref p);
    }

    /// <summary>The smallest visible size the window allows, by its own account. Gives up quickly on a program that does not answer.</summary>
    public static (int W, int H) MinSize(IntPtr hwnd)
    {
        var info = new MINMAXINFO();
        if (IsHungAppWindow(hwnd) || AskMinMax(hwnd, 0x0024 /*WM_GETMINMAXINFO*/, IntPtr.Zero, ref info, 0x0002 /*SMTO_ABORTIFHUNG*/, 80, out _) == IntPtr.Zero) return default;
        var b = Borders(hwnd);
        return (Math.Max(0, info.minTrack.X - b.L - b.R), Math.Max(0, info.minTrack.Y - b.T - b.B));
    }

    /// <summary>The screens. The id belongs to the monitor and its socket, not to the number Windows gives it today.</summary>
    public static List<(IntPtr Handle, string Id, string Name, Win32.RECT Bounds, Win32.RECT Work, double Scale)> Screens()
    {
        var list = new List<(IntPtr, string, string, Win32.RECT, Win32.RECT, double)>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfoEx(m, ref mi)) return true;
            var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            bool known = EnumDisplayDevices(mi.device, 0, ref d, 1 /*EDD_GET_DEVICE_INTERFACE_NAME*/) && !string.IsNullOrEmpty(d.id);
            double scale = Win32.GetDpiForMonitor(m, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
            list.Add((m, known ? d.id : mi.device, d.text, mi.monitor, mi.work, scale));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static readonly bool SelfElevated = IsElevated((uint)Environment.ProcessId, unknown: false);

    /// <summary>Runs as administrator while PearUI does not, so Windows does not let PearUI move its windows.</summary>
    public static bool IsOutOfReach(uint pid) => !SelfElevated && IsElevated(pid, unknown: true);

    private static bool IsElevated(uint pid, bool unknown)
    {
        IntPtr process = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return unknown;
        try
        {
            if (!OpenProcessToken(process, 8 /*TOKEN_QUERY*/, out IntPtr token)) return unknown;
            try { return GetTokenInformation(token, 20 /*TokenElevation*/, out int elevated, sizeof(int), out _) && elevated != 0; }
            finally { Win32.CloseHandle(token); }
        }
        finally { Win32.CloseHandle(process); }
    }
}
