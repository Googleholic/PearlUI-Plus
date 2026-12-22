using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PearUI.Native;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PearUI.Core;

/// <summary>
/// The brightness of any display, 0–100:
///  - a desktop monitor is told over its own cable (DDC/CI), which changes its real backlight;
///  - a laptop's own panel goes through Windows (<see cref="SystemStatus.GetBrightness"/>);
///  - a monitor that answers to neither, or accepts the command and ignores it, is dimmed by a black, click-through window over it. Never fully, and gone when PearUI quits.
/// Some monitors reset when they are told (the screen goes black and Windows sees it unplugged), so one that did not obey the first
/// time is never told again: see <see cref="MayTell"/>.
/// Get and the writing itself take a moment (a monitor answers in about 50 ms): call Get off the UI thread. Set returns at once.
/// </summary>
internal static class ScreenBrightness
{
    private enum Way { Cable, Windows, Dim }

    private sealed class Display
    {
        public readonly object Lock = new();
        public Way Way;
        public uint Min, Max;
        public int Value = 100;
        public long ReadAt = long.MinValue / 2;
        public bool Found;
        public bool Proven;          // the monitor was seen to do what it was told
        public int Wanted = -1;      // the newest value asked for; -1: nothing to do
        public bool Writing;
    }

    private static readonly ConcurrentDictionary<string, Display> Displays = new();
    private static readonly ConcurrentDictionary<string, DimWindow> Dims = new();
    private static readonly ConcurrentDictionary<string, int> Dimmed = new();   // by monitor, to dim it again when it comes back

    /// <summary>The windows that dim a display. Glass leaves them out of its picture, or it would be dimmed twice.</summary>
    public static IEnumerable<IntPtr> DimWindows => Dims.Values.Select(d => d.Window);

    public static int Get(Forms.Screen screen)
    {
        var d = Displays.GetOrAdd(screen.DeviceName, _ => new Display());
        lock (d.Lock)
        {
            // Someone may have used the monitor's own buttons, so ask again now and then, but not while a change is on its way.
            if (d.Wanted >= 0 || d.Writing || Environment.TickCount64 - d.ReadAt < 5000) return d.Value;
            d.ReadAt = Environment.TickCount64;
            if (!d.Found) Find(screen, d);
            else if (d.Way == Way.Cable) WithMonitor(screen, h => { if (GetMonitorBrightness(h, out _, out uint now, out _)) d.Value = Percent(d, now); return true; });
            else if (d.Way == Way.Windows) d.Value = SystemStatus.GetBrightness() ?? d.Value;
            return d.Value;
        }
    }

    public static void Set(Forms.Screen screen, int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        var d = Displays.GetOrAdd(screen.DeviceName, _ => new Display());
        Interlocked.Exchange(ref d.Wanted, percent);
        Task.Run(() =>
        {
            lock (d.Lock)
            {
                // While dragging, values come faster than a monitor takes them: only the newest counts.
                int v = Interlocked.Exchange(ref d.Wanted, -1);
                if (v < 0) return;
                d.Writing = true;
                try
                {
                    if (!d.Found) Find(screen, d);
                    if (d.Way == Way.Cable) Tell(screen, d, v);
                    else if (d.Way == Way.Windows) SystemStatus.SetBrightness(v);
                    else Dim(screen, v);
                    d.Value = v;
                    d.ReadAt = Environment.TickCount64;
                }
                finally { d.Writing = false; }
            }
        });
    }

    /// <summary>Not one that failed before. Whether a monitor may be spoken to at all is checked in <see cref="WithMonitor"/>, the only way to one.</summary>
    private static bool MayTell(string id) => id != null && !SettingsStore.Current.MonitorsWithoutBrightness.Contains(id);

    /// <summary>The first command to a monitor is a trial. It is written down as failed beforehand, so that whatever happens next, a monitor that does not obey gets no second one.</summary>
    private static void Tell(Forms.Screen screen, Display d, int v)
    {
        uint raw = d.Min + (uint)Math.Round((d.Max - d.Min) * v / 100.0), before = 0, after = 0;
        if (d.Proven) { WithMonitor(screen, h => SetMonitorBrightness(h, raw)); return; }

        string id = MonitorId(screen);
        if (id != null && WithMonitor(screen, h => GetMonitorBrightness(h, out _, out before, out _)))
        {
            if (before == raw) return;   // nothing to change, so nothing to learn
            Remember(id, bad: true);
            WithMonitor(screen, h => SetMonitorBrightness(h, raw));
            for (int i = 0; i < 4; i++)
            {
                Thread.Sleep(150);
                if (WithMonitor(screen, h => GetMonitorBrightness(h, out _, out after, out _)) && after != before)
                {
                    d.Proven = true;
                    Remember(id, bad: false);
                    return;
                }
            }
        }
        d.Way = Way.Dim;
        Dim(screen, v);
    }

    private static void Remember(string id, bool bad) => System.Windows.Application.Current?.Dispatcher.Invoke(() =>
    {
        var list = SettingsStore.Current.MonitorsWithoutBrightness;
        list.Remove(id);
        if (bad) list.Add(id);
        SettingsStore.Save(raiseEvent: false);
    });

    /// <summary>The maker and model, like SAM7797.</summary>
    private static string MonitorId(Forms.Screen screen) => MonitorIds(screen.DeviceName).FirstOrDefault();

    /// <summary>Every monitor on a display: more than one when it is mirrored.</summary>
    private static List<string> MonitorIds(string display)
    {
        var ids = new List<string>();
        for (uint i = 0; i < 16; i++)
        {
            var d = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(display, i, ref d, 0)) break;
            ids.Add(MonitorRule.IdOf(d.Id));
        }
        return ids;
    }

    /// <summary>Displays were added, removed or moved: find out again how each one is controlled. A dimmed one stays dimmed.</summary>
    public static void DisplaysChanged()
    {
        foreach (var name in Dims.Keys.ToList()) if (Dims.TryRemove(name, out var w)) w.Close();
        Displays.Clear();
        foreach (var screen in Forms.Screen.AllScreens)
            if (MonitorId(screen) is string id && Dimmed.TryGetValue(id, out int v)) Set(screen, v);
    }

    private static int Percent(Display d, uint raw) => d.Max <= d.Min ? 100 : (int)Math.Round((Math.Clamp(raw, d.Min, d.Max) - d.Min) * 100.0 / (d.Max - d.Min));

    private static void Find(Forms.Screen screen, Display d)
    {
        d.Found = true;
        uint min = 0, now = 0, max = 0;
        string id = MonitorId(screen);
        if (MayTell(id))
        // The odd request gets lost on the cable, so one failure is no answer.
        for (int i = 0; i < 3; i++)
            if (WithMonitor(screen, h => GetMonitorBrightness(h, out min, out now, out max)) && max > min)
            {
                (d.Way, d.Min, d.Max) = (Way.Cable, min, max);
                d.Value = Percent(d, now);
                return;
            }
        // Windows only knows the laptop's own panel, and does not say which display that is; it is the main one, or the only one.
        if (screen.Primary && SystemStatus.GetBrightness() is int b) { d.Way = Way.Windows; d.Value = b; return; }
        d.Way = Way.Dim;
        d.Value = 100;
    }

    private static bool WithMonitor(Forms.Screen screen, Func<IntPtr, bool> use)
    {
        var b = screen.Bounds;
        IntPtr m = MonitorFromPoint(new Win32.POINT { X = b.Left + b.Width / 2, Y = b.Top + b.Height / 2 }, 0);
        // The screen may have been unplugged or moved since we were asked: only go on when this is still the same display, and only when
        // every monitor on it may be spoken to.
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (m == IntPtr.Zero || !GetMonitorInfo(m, ref info) || info.Device != screen.DeviceName || !MonitorRule.MayUseCable(MonitorIds(info.Device))) return false;
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(m, out uint n) || n == 0) return false;
        var all = new PhysicalMonitor[n];
        if (!GetPhysicalMonitorsFromHMONITOR(m, n, all)) return false;
        try
        {
            bool ok = false;
            foreach (var p in all) ok |= use(p.Handle);
            return ok;
        }
        finally { DestroyPhysicalMonitors(n, all); }
    }

    // ---------------------------------------------------------------- dimming
    private static void Dim(Forms.Screen screen, int percent)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            if (MonitorId(screen) is string id) { if (percent >= 100) Dimmed.TryRemove(id, out _); else Dimmed[id] = percent; }
            if (percent >= 100) { if (Dims.TryRemove(screen.DeviceName, out var old)) old.Close(); return; }
            if (!Dims.TryGetValue(screen.DeviceName, out var w)) Dims[screen.DeviceName] = w = new DimWindow(screen.Bounds);
            w.Opacity = Darkness(percent);
            if (!w.Visible) w.Show();
        });
    }

    /// <summary>How black the dimming window is. At most 80 %, so the way back can always be seen.</summary>
    internal static double Darkness(int percent) => (100 - Math.Clamp(percent, 0, 100)) / 100.0 * 0.8;

    private sealed class DimWindow : Forms.Form
    {
        private readonly Forms.Timer _top = new() { Interval = 1000 };
        public readonly IntPtr Window;

        public DimWindow(Drawing.Rectangle area)
        {
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            AutoScaleMode = Forms.AutoScaleMode.None;
            ShowInTaskbar = false;
            BackColor = Drawing.Color.Black;
            Text = "PearUI Dimmer";
            Bounds = area;
            Window = Handle;
            SetWindowDisplayAffinity(Window, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);   // screenshots and recordings stay as bright as they are
            // Covering a whole display looks like a full-screen game to Windows, which then holds back notifications. This says it is not one.
            SetProp(Window, "NonRudeHWND", 1);
            Place(area);
            // Menus that opened later are above it, and would be bright.
            // A window over a game can knock it out of full screen, so not there.
            _top.Tick += (_, _) =>
            {
                bool game = GameDetector.IsGameInFront();
                if (Visible == game) Visible = !game;
                if (!game) Place(area);
            };
            _top.Start();
        }

        private void Place(Drawing.Rectangle a) => Win32.SetWindowPos(Window, Win32.HWND_TOPMOST, a.Left, a.Top, a.Width, a.Height, Win32.SWP_NOACTIVATE);

        protected override bool ShowWithoutActivation => true;

        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x00080000 | 0x00000020 | 0x00000080 | 0x08000000 | 0x00000008;   // LAYERED, TRANSPARENT (clicks go through), TOOLWINDOW, NOACTIVATE, TOPMOST
                return p;
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _top.Dispose(); base.Dispose(disposing); }
    }

    // ---------------------------------------------------------------- Windows
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Win32.RECT Area, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice found, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Win32.POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] all);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PhysicalMonitor[] all);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint now, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
}
