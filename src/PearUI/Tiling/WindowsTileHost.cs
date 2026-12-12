using System.IO;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Tiling;

/// <summary>The real windows and screens, for <see cref="TileManager"/>. Used on the tiling thread only.</summary>
internal sealed class WindowsTileHost : ITileHost
{
    private sealed record Program(string Exe, bool Game, bool OutOfReach);

    private sealed class Known
    {
        public bool Titled;         // some programs empty their title for a moment
        public string StoreApp;
        public Guid Desktop, Front;
        public bool Cloaked;
    }

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dictionary<uint, Program> _programs = new();
    private readonly Dictionary<IntPtr, Known> _known = new();
    private List<(IntPtr Handle, TileScreen Screen)> _screens = new();

    public IReadOnlyList<string> FloatingApps { get; set; } = Array.Empty<string>();

    public long Now => Environment.TickCount64;
    public Guid Desktop => DesktopState.Current;
    public bool Paused => GameDetector.IsGameInFront();
    public bool MouseDown => WindowPlacing.GetAsyncKeyState(1) < 0 || WindowPlacing.GetAsyncKeyState(2) < 0;
    public long Focused => Win32.GetForegroundWindow();

    public IReadOnlyList<TileScreen> Screens()
    {
        _screens = WindowPlacing.Screens().Select(s => (s.Handle, new TileScreen(s.Id, Rect(s.Bounds), Rect(s.Work), s.Scale))).ToList();
        return _screens.Select(s => s.Screen).ToList();
    }

    public IReadOnlyList<TileWindow> Windows()
    {
        if (_screens.Count == 0) Screens();
        if (_programs.Count > 400) _programs.Clear();       // Windows uses process numbers again
        var list = new List<TileWindow>();
        var seen = new HashSet<IntPtr>();
        Guid front = Desktop;
        Win32.EnumWindows((h, _) =>
        {
            if (!Win32.IsWindowVisible(h)) return true;
            long style = Win32.GetWindowLongPtr(h, Win32.GWL_STYLE).ToInt64();
            if ((style & 0x00040000L /*WS_THICKFRAME*/) == 0 || Win32.GetWindow(h, Win32.GW_OWNER) != IntPtr.Zero) return true;    // most of them stop here
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == _ownPid) return true;
            seen.Add(h);
            list.Add(Describe(h, pid, front));
            return true;
        }, IntPtr.Zero);
        foreach (var gone in _known.Keys.Where(h => !seen.Contains(h)).ToList()) _known.Remove(gone);
        return list;
    }

    private TileWindow Describe(IntPtr h, uint pid, Guid front)
    {
        if (!_known.TryGetValue(h, out var known)) _known[h] = known = new Known();
        bool minimized = Win32.IsIconic(h), maximized = !minimized && Win32.IsZoomed(h), cloaked = Win32.IsCloaked(h);
        IntPtr monitor = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
        var screen = _screens.FirstOrDefault(s => s.Handle == monitor).Screen;
        var frame = Rect(maximized && WindowPlacing.TryNormal(h, out var normal) ? normal : Win32.GetFrameBounds(h));
        bool canTile = CanTile(h, pid, known);
        return new TileWindow((long)h, frame, screen?.Id ?? "", canTile ? DesktopOf(h, known, cloaked, front) : Guid.Empty)
        {
            CanTile = canTile,
            Small = !minimized && TileRules.IsSmall(frame, screen?.Scale ?? 1),
            Minimized = minimized,
            Maximized = maximized,
            Cloaked = cloaked,
            FullScreen = canTile && !minimized && !maximized && FullScreenGuard.IsFullScreenWindow(h),
        };
    }

    private bool CanTile(IntPtr h, uint pid, Known known)
    {
        known.Titled |= Win32.GetWindowTextLength(h) > 0;
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
        var facts = new TileFacts
        {
            Titled = known.Titled,
            ToolWindow = (ex & Win32.WS_EX_TOOLWINDOW) != 0 && (ex & Win32.WS_EX_APPWINDOW) == 0,
            NoActivate = (ex & Win32.WS_EX_NOACTIVATE) != 0,
            Topmost = (ex & Win32.WS_EX_TOPMOST) != 0,
            DialogFrame = (ex & 0x1 /*WS_EX_DLGMODALFRAME*/) != 0,
            Class = Win32.GetClass(h),
        };
        if (!TileRules.CanTile(facts, Array.Empty<string>())) return false;      // before looking at the program, which costs more
        if (!_programs.TryGetValue(pid, out var p))
            _programs[pid] = p = new(Win32.GetProcessPath(pid) ?? "", GameDetector.IsGameProcess(h), WindowPlacing.IsOutOfReach(pid));
        return TileRules.CanTile(facts with { Game = p.Game, Elevated = p.OutOfReach, Exe = AppOf(h, pid, p.Exe, known) }, FloatingApps);
    }

    /// <summary>Store apps sit in a frame of ApplicationFrameHost: the program is the one inside it.</summary>
    private static string AppOf(IntPtr h, uint pid, string exe, Known known)
    {
        if (!exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return exe;
        if (known.StoreApp != null) return known.StoreApp;
        uint inside = 0;
        Win32.EnumChildWindows(h, (child, _) =>
        {
            Win32.GetWindowThreadProcessId(child, out uint p);
            if (p == pid) return true;
            inside = p;
            return false;
        }, IntPtr.Zero);
        if (inside != 0) known.StoreApp = Win32.GetProcessPath(inside);
        return known.StoreApp ?? exe;
    }

    /// <summary>Asking Windows takes about a millisecond a window, so only when the answer can have changed.</summary>
    private static Guid DesktopOf(IntPtr h, Known known, bool cloaked, Guid front)
    {
        if (front == Guid.Empty) return Guid.Empty;       // Windows does not say: everything counts as one desktop
        if (known.Desktop != Guid.Empty && known.Cloaked == cloaked && known.Front == front) return known.Desktop;
        (known.Cloaked, known.Front) = (cloaked, front);
        return known.Desktop = DesktopState.Of(h);
    }

    public bool TryFrame(long id, out TileRect frame)
    {
        IntPtr h = (IntPtr)id;
        frame = default;
        if (!Win32.IsWindow(h) || Win32.IsIconic(h)) return false;
        frame = Rect(Win32.GetFrameBounds(h));
        return true;
    }

    public bool IsMaximized(long id) => Win32.IsZoomed((IntPtr)id);
    public bool IsHung(long id) => WindowPlacing.IsHungAppWindow((IntPtr)id);

    public TileSize MinSize(long id)
    {
        var (w, h) = WindowPlacing.MinSize((IntPtr)id);
        return new(w, h);
    }

    // Each move is only handed over (SWP_ASYNCWINDOWPOS), so all of them are on their way within a millisecond and the programs carry them
    // out side by side. DeferWindowPos would make them wait for each other, and all of them for one that hangs.
    public IReadOnlyList<long> Place(IReadOnlyList<(long Id, TileRect Frame)> moves)
    {
        var refused = new List<long>();
        foreach (var (id, f) in moves)
            if (!WindowPlacing.Move((IntPtr)id, f.X, f.Y, f.W, f.H) && Win32.IsWindow((IntPtr)id)) refused.Add(id);
        return refused;
    }

    public void PutBack(long id, TileRect f, bool maximized)
    {
        IntPtr h = (IntPtr)id;
        if (maximized || Win32.IsIconic(h)) WindowPlacing.SetNormal(h, f.X, f.Y, f.W, f.H, maximized);
        else WindowPlacing.Move(h, f.X, f.Y, f.W, f.H);
    }

    private static TileRect Rect(Win32.RECT r) => new(r.Left, r.Top, r.Width, r.Height);
}
