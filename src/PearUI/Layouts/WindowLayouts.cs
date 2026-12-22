using System.Runtime.InteropServices;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Tiling;
using Forms = System.Windows.Forms;

namespace PearUI.Layouts;

/// <summary>
/// Saves where the windows of this desktop are under a name, and puts them back. Windows that automatic tiling looks after, that hang, or that run
/// as administrator are left alone. UI thread; what waits for other programs runs elsewhere.
/// </summary>
internal static class WindowLayouts
{
    private const int MostWindows = 40;
    private static readonly TimeSpan StartWait = TimeSpan.FromSeconds(20);
    private static bool _busy;

    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    public static List<WindowLayout> All => SettingsStore.Current.WindowLayouts ??= new();

    public static event Action Changed;

    private static void Keep() { SettingsStore.Save(raiseEvent: false); Changed?.Invoke(); }

    // ---------------------------------------------------------------- the open windows
    private readonly record struct OpenWindow(IntPtr Handle, uint Pid, string App, string Start, string Title);

    /// <summary>The windows of the desktop in front, frontmost app first.</summary>
    private static List<OpenWindow> OpenWindows() =>
        WindowTracker.Instance.Apps.OrderBy(a => a.ZOrder)
            .SelectMany(a => a.Windows.Select(w => new OpenWindow(w.Hwnd, w.Pid, a.Key, a.Aumid is { } id && id.Contains('!') ? @"shell:AppsFolder\" + id : a.ExePath ?? "", w.Title ?? "")))
            .Where(w => w.Pid != (uint)Environment.ProcessId && WindowTracker.Instance.IsStageWindow(w.Handle))
            .Take(MostWindows).ToList();

    private static TileRect Rect(Win32.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    // ---------------------------------------------------------------- saving
    /// <param name="screen">Only the windows on this screen; zero for all.</param>
    private static List<LaidWindow> Capture(IntPtr screen)
    {
        var screens = WindowPlacing.Screens();
        var list = new List<LaidWindow>();
        foreach (var w in OpenWindows())
        {
            IntPtr on = Forms.Screen.FromHandle(w.Handle) is { } s ? screens.FirstOrDefault(x => x.Bounds.Left == s.Bounds.Left && x.Bounds.Top == s.Bounds.Top).Handle : IntPtr.Zero;
            var at = screens.FirstOrDefault(x => x.Handle == on);
            if (at.Handle == IntPtr.Zero || screen != IntPtr.Zero && at.Handle != screen) continue;
            bool min = Win32.IsIconic(w.Handle), max = !min && Win32.IsZoomed(w.Handle);
            TileRect place;
            if (!min && !max) place = Rect(Win32.GetFrameBounds(w.Handle));
            else
            {
                if (!WindowPlacing.TryNormal(w.Handle, out var normal)) continue;
                // That one counts the invisible borders at the sides and the bottom.
                uint dpi = Win32.GetDpiForWindow(w.Handle) is > 0 and var d ? d : 96;
                int side = GetSystemMetricsForDpi(32 /*SM_CXSIZEFRAME*/, dpi) + GetSystemMetricsForDpi(92 /*SM_CXPADDEDBORDER*/, dpi) - 1;
                var r = Rect(normal);
                place = new(r.X + side, r.Y, r.W - 2 * side, r.H - side);
            }
            if (place.W < 1 || place.H < 1) continue;
            list.Add(new()
            {
                App = w.App, Start = w.Start, Title = w.Title, Screen = at.Id, Area = LaidRect.Of(Rect(at.Work)), Place = LaidRect.Of(place), Maximized = max, Minimized = min,
            });
        }
        return list;
    }

    /// <summary>The screen the pointer is on.</summary>
    private static IntPtr PointerScreen()
    {
        Win32.GetCursorPos(out var p);
        return WindowPlacing.Screens().FirstOrDefault(s => Rect(s.Bounds).Contains(p.X, p.Y)).Handle;
    }

    /// <summary>Asks for a name. The places are taken now, before the question is on the screen.</summary>
    /// <param name="from">The window the question goes over, if it was asked from one.</param>
    public static void SaveNew(bool onlyThisScreen, System.Windows.Window from = null)
    {
        var windows = Capture(onlyThisScreen ? PointerScreen() : IntPtr.Zero);
        if (windows.Count == 0) { ShortcutToast.Show("", Loc.T("There are no windows to save.")); return; }
        LayoutPrompt.Ask(from, Loc.T("Name this window layout"), LayoutLogic.FreeName(Loc.T("Layout"), All.Select(l => l.Name)), name =>
        {
            All.Add(new() { Name = LayoutLogic.FreeName(name, All.Select(l => l.Name)), Windows = windows });
            Keep();
        });
    }

    /// <summary>Saves the windows as they are now under the name of this layout.</summary>
    public static void SaveAgain(WindowLayout layout)
    {
        // One that was made for a single screen stays that way.
        var ids = layout.Windows.Select(w => w.Screen).Distinct().ToList();
        var only = ids.Count == 1 ? WindowPlacing.Screens().FirstOrDefault(s => s.Id == ids[0]).Handle : IntPtr.Zero;
        var windows = Capture(only);
        if (windows.Count == 0) { ShortcutToast.Show("", Loc.T("There are no windows to save.")); return; }
        layout.Windows = windows;
        Keep();
        ShortcutToast.Show("", Loc.F("Saved: {0}", layout.Name));
    }

    public static void Rename(WindowLayout layout, System.Windows.Window from) => LayoutPrompt.Ask(from, Loc.T("Name this window layout"), layout.Name, name =>
    {
        layout.Name = LayoutLogic.FreeName(name, All.Where(l => l != layout).Select(l => l.Name));
        Keep();
    });

    public static void Remove(WindowLayout layout) { All.Remove(layout); Keep(); }

    public static void StartMissing(WindowLayout layout, bool on) { layout.StartMissing = on; Keep(); }

    // ---------------------------------------------------------------- putting back
    public static async Task<ActionResult> Restore(WindowLayout layout)
    {
        if (layout == null) return ActionResult.Failed(Loc.T("There is no such window layout yet."));
        if (_busy) return ActionResult.Failed(Loc.T("A window layout is being put back already."));
        _busy = true;
        try
        {
            var wanted = layout.Windows.Where(w => w != null).ToList();
            var used = new HashSet<IntPtr>();
            int placed = await PlaceFound(wanted, OpenWindows(), used);
            int missing = wanted.Count;
            if (layout.StartMissing && missing > 0)
            {
                // An app that is open on another desktop is not started a second time.
                var running = WindowTracker.Instance.WindowsOnAllDesktops().Select(w => w.App.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var toStart = wanted.Where(w => !running.Contains(w.App) && !string.IsNullOrEmpty(w.Start)).ToList();
                missing -= toStart.Count;
                placed += await StartAndPlace(toStart, used);
                missing += toStart.Count;   // the ones that didn't come
            }
            string text = Loc.F("{0}: {1} windows placed", layout.Name, placed);
            return ActionResult.Done(missing == 0 ? text : text + ", " + Loc.F("{0} not found", missing));
        }
        finally { _busy = false; }
    }

    /// <summary>Places what is open and takes it off the list. How many it could place.</summary>
    private static async Task<int> PlaceFound(List<LaidWindow> wanted, List<OpenWindow> open, HashSet<IntPtr> used)
    {
        open = open.Where(o => !used.Contains(o.Handle)).ToList();
        var match = LayoutLogic.Match(wanted.Select(w => (w.App, w.Title)).ToList(), open.Select(o => (o.App, o.Title)).ToList());
        var main = Forms.Screen.PrimaryScreen.Bounds;
        var screens = WindowPlacing.Screens().OrderByDescending(s => s.Bounds.Left == main.Left && s.Bounds.Top == main.Top).Select(s => (s.Id, Rect(s.Work))).ToList();
        if (screens.Count == 0) return 0;
        var pairs = new List<(LaidWindow Saved, OpenWindow Window)>();
        for (int i = 0; i < match.Length; i++) if (match[i] >= 0) pairs.Add((wanted[i], open[match[i]]));
        foreach (var (saved, window) in pairs) { wanted.Remove(saved); used.Add(window.Handle); }
        var done = await Task.WhenAll(pairs.Select(p => PlaceOne(p.Saved, p.Window, LayoutLogic.Place(p.Saved, screens))));
        return done.Count(ok => ok);
    }

    private static async Task<bool> PlaceOne(LaidWindow saved, OpenWindow w, TileRect to)
    {
        if (Tiler.Owns(w.Handle) || await Task.Run(() => WindowPlacing.IsHungAppWindow(w.Handle) || WindowPlacing.IsOutOfReach(w.Pid))) return false;
        if (saved.Minimized)
        {
            if (!Win32.IsIconic(w.Handle)) Win32.ShowWindowAsync(w.Handle, 7 /*SW_SHOWMINNOACTIVE*/);
            return true;
        }
        if (Win32.IsIconic(w.Handle))
        {
            Win32.ShowWindowAsync(w.Handle, Win32.SW_SHOWNOACTIVATE);
            for (int i = 0; i < 10 && Win32.IsIconic(w.Handle); i++) await Task.Delay(50);
        }
        return (await WindowActions.MoveAsync(w.Handle, to, maximize: saved.Maximized)).Ok;
    }

    /// <summary>Starts each app once and places its windows as they come, for a while.</summary>
    private static async Task<int> StartAndPlace(List<LaidWindow> wanted, HashSet<IntPtr> used)
    {
        var news = new SemaphoreSlim(0);
        void Heard() => news.Release();
        WindowTracker.Instance.AppsChanged += Heard;
        try
        {
            foreach (string start in wanted.Select(w => w.Start).Distinct(StringComparer.OrdinalIgnoreCase).ToList()) Launch.Open(start);
            int placed = 0;
            long end = Environment.TickCount64 + (long)StartWait.TotalMilliseconds;
            while (wanted.Count > 0 && end - Environment.TickCount64 is > 0 and var left)
            {
                if (!await news.WaitAsync((int)left)) break;
                await Task.Delay(700);   // it may still be finding its own place; a splash screen goes
                while (news.Wait(0)) { }
                placed += await PlaceFound(wanted, OpenWindows(), used);
            }
            return placed;
        }
        finally { WindowTracker.Instance.AppsChanged -= Heard; }
    }

    // ---------------------------------------------------------------- shortcuts and menus
    private static async void Show(WindowLayout layout)
    {
        try { var r = await Restore(layout); ShortcutToast.Show("", r.Message, longer: !r.Ok); }
        catch (Exception ex) { ErrorLog.Note(ex); }
    }

    internal static IEnumerable<ShortcutAction> ShortcutActions()
    {
        static WindowLayout Nth(int i) => i <= All.Count ? All[i - 1] : null;
        yield return new() { Id = "layouts", Group = "PearUI", Title = "Show window layouts", Run = _ => ShowMenu() };
        yield return new() { Id = "layout-save", Group = "PearUI", Title = "Save the windows as a layout", Run = _ => SaveNew(onlyThisScreen: false) };
        for (int n = 1; n <= 9; n++)
        {
            int i = n;
            yield return new() { Id = "layout-" + i, Group = "PearUI", Title = "Put back window layout " + i, SaysResult = true, Do = _ => Restore(Nth(i)), Run = _ => Show(Nth(i)) };
        }
    }

    private static void ShowMenu()
    {
        Win32.GetCursorPos(out var p);
        new GlassMenu(Entries()).ShowAt(p.X, p.Y);
    }

    internal static List<GlassMenu.Entry> Entries()
    {
        var list = All.Select(l => new GlassMenu.Entry(l.Name, Action: () => Show(l))).ToList();
        if (list.Count > 0) list.Add(null);
        list.Add(new("Save This Desktop…", Action: () => SaveNew(onlyThisScreen: false)));
        if (Forms.Screen.AllScreens.Length > 1) list.Add(new("Save This Display…", Action: () => SaveNew(onlyThisScreen: true)));
        list.Add(null);
        list.Add(new("Edit Layouts…", Action: () => App.Instance.ShowSettings("Desktop")));
        return list;
    }
}
