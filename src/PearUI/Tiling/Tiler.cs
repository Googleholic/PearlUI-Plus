using System.IO;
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
    private static DispatcherTimer _due, _late, _save;
    private static DispatcherTimer _desktops;                             // UI thread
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
        DesktopState.ListChanged += OnDesktopList;
        TidyDesktops();
        if (S.Tiling is { Count: > 0 }) Listen(true);
    }

    /// <summary>PearUI quits: the windows stay as they are, and where they came from is kept for the next start.</summary>
    public static void Stop() =>
        _thread?.Invoke(() => { Unhook(); _due.Stop(); _late.Stop(); _save.Stop(); SaveOrigins(wait: true); }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));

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

    private static string Key(string screen) => TileSpots.Key(DesktopState.Current, screen);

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
        try { act(_manager); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        Plan();
    });

    /// <summary>Wakes up when the manager wants to look again, and not before.</summary>
    private static void Plan()
    {
        if (!_tiled.SetEquals(_manager.Tiled)) _tiled = _manager.Tiled.ToHashSet();
        if (_manager.OriginsVersion != _saved && !_save.IsEnabled) _save.Start();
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
            if (TileSpots.TryParse(key, out var spot)) list.Add((spot, TileSpots.Style(style)));
        return list;
    }

    /// <summary>A desktop was added or closed. Explorer may write the list more than once, and a workspace notes the id of its new desktop just after.</summary>
    private static void OnDesktopList()
    {
        if (_desktops == null)
        {
            _desktops = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _desktops.Tick += (_, _) => { _desktops.Stop(); TidyDesktops(); };
        }
        _desktops.Stop();
        _desktops.Start();
    }

    /// <summary>Nothing can switch tiling off on a desktop that is gone, so it would keep the thread and the hooks going for good.</summary>
    private static void TidyDesktops()
    {
        S.Tiling ??= new();
        S.TilingWaiting ??= new();
        if (S.Tiling.Count == 0 && S.TilingWaiting.Count == 0) return;
        var workspaces = (S.FocusModes ?? new()).Select(m => (m.Id, m.DesktopId)).ToList();
        if (!TileSpots.Tidy(S.Tiling, S.TilingWaiting, DesktopState.All, DesktopState.Current, workspaces, out var closed, out var opened)) return;
        SettingsStore.Save(raiseEvent: false);
        Changed?.Invoke();
        if (closed.Count > 0) Post(m => m.Closed(closed));
        if (opened.Count > 0)
        {
            Listen(true);
            Post(m => { foreach (var (spot, style) in opened) { m.Set(spot, true); m.SetStyle(spot, style); } });
        }
        if (S.Tiling.Count == 0) Listen(false);
    }

    private static void StartThread()
    {
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            _host = new WindowsTileHost();
            _manager = new TileManager(_host);
            _due = new DispatcherTimer(DispatcherPriority.Normal);
            _due.Tick += (_, _) => { _due.Stop(); try { _manager.Tick(); } catch (Exception quiet) { ErrorLog.Note(quiet); } Plan(); };
            // Some windows get their title, or their desktop, only after they are shown.
            _late = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(700) };
            _late.Tick += (_, _) => { _late.Stop(); _manager.Soon(0); Plan(); };
            _save = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _save.Tick += (_, _) => { _save.Stop(); SaveOrigins(wait: false); };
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
        catch (Exception quiet) { ErrorLog.Note(quiet); }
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

    // ---------- where the windows came from, over a restart or a crash of PearUI ----------

    private static readonly Lazy<TileOrigins> Origins = new(() => new(Path.Combine(SettingsStore.Folder, "tiling.json")));
    private static readonly Dictionary<long, WindowMark> Marks = new();
    private static bool _loaded;
    private static int _saved;
    private static long _number;

    private static void SaveOrigins(bool wait)
    {
        if (!_loaded) return;       // the file still has what is to be read
        _saved = _manager.OriginsVersion;
        var now = _manager.Origins().ToList();
        foreach (long gone in Marks.Keys.Except(now.Select(o => o.Id)).ToList()) Marks.Remove(gone);
        var list = new List<TileOrigin>();
        foreach (var o in now)
        {
            if (!Marks.TryGetValue(o.Id, out var mark)) Marks[o.Id] = mark = MarkOf(o.Id);
            list.Add(new(o.Id, mark, o.Frame, o.Maximized, o.Screen));
        }
        long number = ++_number;
        void Write() { try { Origins.Value.Write(list, number); } catch (Exception quiet) { ErrorLog.Note(quiet); } }      // the next change tries again
        if (wait) Write(); else Task.Run(Write);
    }

    /// <summary>Once: after that the manager knows better than the file.</summary>
    private static void LoadOrigins()
    {
        if (_loaded) return;
        _loaded = true;
        foreach (var o in Origins.Value.Read(MarkOf)) _manager.LoadOrigin(o.Window, o.Frame, o.Maximized, o.Screen);
    }

    private static WindowMark MarkOf(long hwnd)
    {
        Win32.GetWindowThreadProcessId((IntPtr)hwnd, out uint pid);
        if (pid == 0) return default;
        long started = 0;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            started = p.StartTime.ToFileTimeUtc();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }       // it just ended, or Windows does not say
        return new(pid, started, Win32.GetClass((IntPtr)hwnd));
    }
}
