using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Tiling;

/// <summary>
/// Automatic tiling: the windows of a desktop share the screen instead of lying on top of each other. Off until it is switched on, for each
/// desktop and screen separately. Runs on its own thread, so no window can hold up PearUI, and listens to nothing while it is off everywhere.
/// </summary>
internal static class Tiler
{
    private const uint MoveStart = 0x000A, MoveEnd = 0x000B;
    private const long WS_THICKFRAME = 0x00040000L;

    private static Dispatcher _thread;
    private static WindowsTileHost _host;
    private static TileManager _manager;
    private static DispatcherTimer _due, _late;
    private static readonly Win32.WinEventDelegate Proc = OnWinEvent;     // kept: Windows calls it
    private static readonly List<IntPtr> Hooks = new();
    private static volatile HashSet<long> _tiled = new();                 // replaced as a whole, so any thread can read it
    private static volatile bool _dragging;
    private static int _moved;
    private static bool _listening;

    private static AppSettings S => SettingsStore.Current;

    /// <summary>Raised on the UI thread after tiling was switched or got another layout.</summary>
    public static event Action Changed;

    // ---------- for the rest of PearUI (UI thread, unless it says otherwise) ----------

    public static void Start()
    {
        if (S.Tiling is { Count: > 0 }) Listen(true);
    }

    /// <summary>PearUI quits: the windows stay as they are, and where they came from is kept for the next start.</summary>
    public static void Stop() =>
        _thread?.Invoke(() => { Unhook(); SaveOrigins(); _due.Stop(); _late.Stop(); }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));

    /// <summary>The window has its place in a layout: nothing else should move it. Any thread.</summary>
    public static bool Owns(IntPtr hwnd) => _tiled.Contains(hwnd);

    /// <summary>Something else is about to place this window (a "tile to the left half" shortcut): it floats from now on.</summary>
    public static void Release(IntPtr hwnd)
    {
        if (Owns(hwnd)) Post(m => m.Release(hwnd));
    }

    public static IReadOnlyList<(string Id, string Name, TileRect Bounds)> Screens() =>
        WindowPlacing.Screens().Select(s => (s.Id, s.Name, new TileRect(s.Bounds.Left, s.Bounds.Top, s.Bounds.Width, s.Bounds.Height))).ToList();

    public static string ScreenAtPointer()
    {
        var p = Forms.Cursor.Position;
        var all = Screens();
        return all.FirstOrDefault(s => s.Bounds.Contains(p.X, p.Y)).Id ?? all.FirstOrDefault().Id ?? "";
    }

    private static string Key(string screen) => DesktopState.Current.ToString("N") + "|" + screen;

    /// <summary>On this screen, for the desktop in front.</summary>
    public static bool IsOn(string screen) => S.Tiling?.ContainsKey(Key(screen)) == true;

    public static TileStyle StyleOf(string screen) =>
        Enum.TryParse(S.Tiling?.GetValueOrDefault(Key(screen)) ?? S.TilingStyles?.GetValueOrDefault(screen) ?? "", out TileStyle s) ? s : TileStyle.Main;

    public static void Set(string screen, bool on)
    {
        if (string.IsNullOrEmpty(screen) || on == IsOn(screen)) return;
        var spot = new TileSpot(DesktopState.Current, screen);
        S.Tiling ??= new();
        if (on) S.Tiling[Key(screen)] = StyleOf(screen).ToString(); else S.Tiling.Remove(Key(screen));
        SettingsStore.Save(raiseEvent: false);
        Changed?.Invoke();
        if (on)
        {
            Listen(true);
            Post(m => m.Set(spot, true));
            return;
        }
        IntPtr front = Win32.GetForegroundWindow();
        Post(m => m.Set(spot, false));
        if (S.Tiling.Count == 0) Listen(false);

        // Maximising a window again also brings it to the front: give that back to the window that was there.
        var after = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        after.Tick += (_, _) =>
        {
            after.Stop();
            IntPtr now = Win32.GetForegroundWindow();
            if (now != front && Win32.IsZoomed(now) && Win32.IsWindowVisible(front) && !Win32.IsIconic(front)) Win32.ActivateWindow(front);
        };
        after.Start();
    }

    public static void SetStyle(string screen, TileStyle style)
    {
        if (string.IsNullOrEmpty(screen)) return;
        var spot = new TileSpot(DesktopState.Current, screen);
        (S.TilingStyles ??= new())[screen] = style.ToString();
        if (IsOn(screen)) S.Tiling[Key(screen)] = style.ToString();
        SettingsStore.Save(raiseEvent: false);
        Changed?.Invoke();
        Post(m => m.SetStyle(spot, style));
    }

    /// <summary>For the Control Center: the desktop in front on the screen the pointer is on.</summary>
    public static ControlCenter.TileState Tile()
    {
        string screen = ScreenAtPointer();
        bool on = IsOn(screen);
        return new(on, on ? NameOf(StyleOf(screen)) : Loc.T("Off"));
    }

    public static string NameOf(TileStyle style) => style == TileStyle.Dwindle ? Loc.T("Dwindle") : Loc.T("Main and stack");

    // ---------- shortcuts: they act on the window in front ----------

    private static string ScreenInUse()
    {
        IntPtr h = Shell.WindowActions.Target();
        if (h == IntPtr.Zero) return ScreenAtPointer();
        IntPtr monitor = Win32.MonitorFromWindow(h, Win32.MONITOR_DEFAULTTONEAREST);
        return WindowPlacing.Screens().FirstOrDefault(s => s.Handle == monitor).Id;
    }

    public static void Toggle()
    {
        string screen = ScreenInUse();
        Set(screen, !IsOn(screen));
    }

    public static void NextStyle()
    {
        string screen = ScreenInUse();
        SetStyle(screen, StyleOf(screen) == TileStyle.Main ? TileStyle.Dwindle : TileStyle.Main);
    }

    public static void Focus(TileSide side) => WithTarget((m, h) =>
    {
        long next = m.Neighbour(h, side);
        if (next != 0) System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Win32.ActivateWindow((IntPtr)next));
    });

    public static void Swap(TileSide side) => WithTarget((m, h) => m.Swap(h, side));
    public static void MakeMain() => WithTarget((m, h) => m.MakeMain(h));
    public static void Grow(int direction) => WithTarget((m, h) => m.Grow(h, direction));
    public static void ToggleFloat() => WithTarget((m, h) => m.ToggleFloat(h));

    private static void WithTarget(Action<TileManager, long> act)
    {
        IntPtr h = Shell.WindowActions.Target();
        if (h != IntPtr.Zero && _listening) Post(m => act(m, h));
    }

    // ---------- the tiling thread ----------

    private static void Post(Action<TileManager> act) => _thread?.BeginInvoke(() =>
    {
        try { act(_manager); } catch { }
        Plan();
    });

    /// <summary>Wakes up when the manager wants to look again, and not before.</summary>
    private static void Plan()
    {
        if (!_tiled.SetEquals(_manager.Tiled)) _tiled = _manager.Tiled.ToHashSet();
        _due.Stop();
        long due = _manager.Due;
        if (due == 0) return;
        _due.Interval = TimeSpan.FromMilliseconds(Math.Clamp(due - _host.Now, 5, 60_000));
        _due.Start();
    }

    private static void Listen(bool on)
    {
        if (on == _listening) return;
        _listening = on;
        if (!on)
        {
            SettingsStore.Changed -= OnSettings;
            DesktopState.Changed -= OnDesktop;
            WindowTracker.Instance.ForegroundMoved -= OnMoved;
            SystemEvents.DisplaySettingsChanged -= OnDisplays;
            SystemEvents.UserPreferenceChanged -= OnPreference;
            _thread.BeginInvoke(Unhook);
            return;
        }
        if (_thread == null) StartThread();
        SettingsStore.Changed += OnSettings;
        DesktopState.Changed += OnDesktop;
        WindowTracker.Instance.ForegroundMoved += OnMoved;
        SystemEvents.DisplaySettingsChanged += OnDisplays;
        SystemEvents.UserPreferenceChanged += OnPreference;
        var apps = (S.TilingFloatingApps ?? new()).ToList();
        int gap = S.TilingGap;
        var spots = Saved();
        Post(m =>
        {
            _host.FloatingApps = apps;
            m.Gap = gap;
            LoadOrigins();
            m.Load(spots);
            Hook();
        });
    }

    private static List<(TileSpot, TileStyle)> Saved()
    {
        var list = new List<(TileSpot, TileStyle)>();
        foreach (var (key, style) in S.Tiling)
        {
            int bar = key.IndexOf('|');
            if (bar > 0 && Guid.TryParse(key[..bar], out var desktop))
                list.Add((new(desktop, key[(bar + 1)..]), Enum.TryParse(style, out TileStyle s) ? s : TileStyle.Main));
        }
        return list;
    }

    private static void StartThread()
    {
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _host = new WindowsTileHost();
            _manager = new TileManager(_host);
            _due = new DispatcherTimer(DispatcherPriority.Normal);
            _due.Tick += (_, _) => { _due.Stop(); try { _manager.Tick(); } catch { } Plan(); };
            // Some windows get their title, or their desktop, only after they are shown.
            _late = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(700) };
            _late.Tick += (_, _) => { _late.Stop(); _manager.Soon(0); Plan(); };
            _thread = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "PearUI tiling" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
    }

    private static void Hook()
    {
        if (Hooks.Count > 0) return;
        foreach (var (first, last) in new[]
        {
            (Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND), (MoveStart, MoveEnd),
            (Win32.EVENT_SYSTEM_MINIMIZESTART, Win32.EVENT_SYSTEM_MINIMIZEEND), (Win32.EVENT_OBJECT_DESTROY, Win32.EVENT_OBJECT_HIDE),
            (Win32.EVENT_OBJECT_CLOAKED, Win32.EVENT_OBJECT_UNCLOAKED),
        })
        {
            IntPtr h = Win32.SetWinEventHook(first, last, IntPtr.Zero, Proc, 0, 0, Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
            if (h != IntPtr.Zero) Hooks.Add(h);
        }
    }

    private static void Unhook()
    {
        foreach (var h in Hooks) Win32.UnhookWinEvent(h);
        Hooks.Clear();
        _dragging = false;
    }

    private static bool Down(int key) => WindowPlacing.GetAsyncKeyState(key) < 0;

    private static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Win32.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        try
        {
            switch (ev)
            {
                case MoveStart:
                    _dragging = true;
                    _manager.DragStarted(hwnd);
                    break;
                case MoveEnd:
                    _dragging = false;
                    Win32.GetCursorPos(out var p);
                    _manager.DragEnded(hwnd, p.X, p.Y, Down(0x10 /*Shift*/));
                    break;
                case Win32.EVENT_SYSTEM_FOREGROUND:
                    _manager.Focus(hwnd);
                    _manager.Soon();
                    break;
                case Win32.EVENT_OBJECT_DESTROY:
                case Win32.EVENT_OBJECT_HIDE:
                    if (!_tiled.Contains(hwnd)) return;
                    _manager.Soon(20);
                    break;
                default:
                    // Menus, tooltips and parts of windows come and go all the time.
                    if ((Win32.GetWindowLongPtr(hwnd, Win32.GWL_STYLE).ToInt64() & (WS_THICKFRAME | Win32.WS_CHILD)) != WS_THICKFRAME) return;
                    _manager.Soon();
                    if (ev == Win32.EVENT_OBJECT_SHOW) { _late.Stop(); _late.Start(); }
                    break;
            }
        }
        catch { }
        Plan();
    }

    // ---------- what PearUI hears on other threads ----------

    private static void OnMoved(IntPtr hwnd)
    {
        if (_dragging || !Owns(hwnd) || Interlocked.Exchange(ref _moved, 1) == 1) return;
        bool windowsKey = Down(0x5B) || Down(0x5C);
        Post(m =>
        {
            Interlocked.Exchange(ref _moved, 0);
            m.Moved(hwnd, windowsKey);
        });
    }

    private static void OnDesktop() => Post(m => m.Soon(30));
    private static void OnDisplays(object sender, EventArgs e) => Post(m => m.DisplaysChanged());
    // The work area changes with the Dock and the menu bar, a few times in a row when they are rebuilt.
    private static void OnPreference(object sender, UserPreferenceChangedEventArgs e) => Post(m => m.Soon(600));

    private static void OnSettings()
    {
        var apps = (S.TilingFloatingApps ?? new()).ToList();
        int gap = S.TilingGap;
        Post(m =>
        {
            if (m.Gap == gap && apps.SequenceEqual(_host.FloatingApps)) return;
            m.Gap = gap;
            _host.FloatingApps = apps;
            m.SettingsChanged();
        });
    }

    // ---------- where the windows came from, over a restart of PearUI ----------

    private sealed record Origin(long Window, uint Process, TileRect Frame, bool Maximized, TileScreen Screen);
    private static string OriginsFile => Path.Combine(SettingsStore.Folder, "tiling.json");

    private static void SaveOrigins()
    {
        try
        {
            var list = _manager.Origins().Select(o => new Origin(o.Id, Pid(o.Id), o.Frame, o.Maximized, o.Screen)).ToList();
            if (list.Count > 0) File.WriteAllText(OriginsFile, JsonSerializer.Serialize(list));
        }
        catch { }
    }

    private static void LoadOrigins()
    {
        try
        {
            if (!File.Exists(OriginsFile)) return;
            foreach (var o in JsonSerializer.Deserialize<List<Origin>>(File.ReadAllText(OriginsFile)))
                if (o.Process != 0 && Pid(o.Window) == o.Process) _manager.LoadOrigin(o.Window, o.Frame, o.Maximized, o.Screen);
            File.Delete(OriginsFile);
        }
        catch { }
    }

    private static uint Pid(long hwnd)
    {
        Win32.GetWindowThreadProcessId((IntPtr)hwnd, out uint pid);
        return pid;
    }
}
