using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>
/// The progress apps show on their taskbar button: renders, downloads, File Explorer copies, installers. Windows has no call that tells it to
/// anyone else, but the taskbar's own buttons can be read with UI Automation, also while PearUI keeps the taskbar hidden, and they say so when
/// a progress bar changes. So this sleeps until something moves.
/// </summary>
internal sealed class TaskbarProgress : IActivitySource, UiaClient.IPropertyChangedHandler, UiaClient.IStructureChangedHandler
{
    private const string BarId = "ProgressIndicator", IdPrefix = "Appid: ";
    private static readonly TimeSpan Forgotten = TimeSpan.FromMinutes(30);
    private static readonly string[] Browsers = { "brave", "chrome", "msedge", "firefox", "opera", "vivaldi", "arc", "zen" };

    private sealed class Entry
    {
        public DateTime Since, Moved;
        public double? Fraction;
        public Activity Shown;
    }

    private sealed record Seen(string Key, string AppId, string ButtonName, double? Fraction, string State);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly List<UiaClient.IUIAutomationElement> _taskbars = new();
    private UiaClient.IUIAutomation _uia;
    private UiaClient.IUIAutomationCondition _isBar;
    private UiaClient.IUIAutomationCacheRequest _barCache, _buttonCache;
    private HwndSource _ear;
    private uint _taskbarCreated;
    private int _life;       // goes up with every start and stop, so work that is still under way knows it is out of date
    private readonly Timer _timer;
    private long _due = long.MaxValue;

    /// <summary>How far the browsers' downloads are together, for <see cref="DownloadsWatch"/>: null while no browser (or more than one) says.</summary>
    public static double? BrowserFraction { get; private set; }
    /// <summary>A browser began or went on downloading.</summary>
    public static event Action BrowserMoved;

    public TaskbarProgress() => _timer = new Timer(_ => OnDue());

    public void Start()
    {
        // Explorer tells every top-level window when it has made a new taskbar.
        _ear = new HwndSource(new HwndSourceParameters("PearUI Activities") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _ear.AddHook(OnMessage);
        Attach();
    }

    public void Stop()
    {
        _ear?.Dispose();
        _ear = null;
        int life = Interlocked.Increment(ref _life);
        Task.Run(() => { lock (_gate) if (life == _life) Detach(); });
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated) Attach();
        return IntPtr.Zero;
    }

    /// <summary>Starts listening to the taskbar, away from the UI thread. Its buttons come a moment after its window, so it tries a few times.</summary>
    private void Attach()
    {
        int life = Interlocked.Increment(ref _life);
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 6 && life == _life; attempt++)
            {
                if (attempt > 0) await Task.Delay(3000);
                lock (_gate)
                {
                    if (life != _life) return;
                    Detach();
                    try { if (Listen()) break; } catch (Exception quiet) { ErrorLog.Note(quiet); }
                }
            }
            Queue(0);
        });
    }

    private bool Listen()
    {
        if (_uia == null)
        {
            _uia = UiaClient.Create();
            _isBar = _uia.CreatePropertyCondition(UiaClient.AutomationIdProperty, BarId);
            _barCache = Cache(UiaClient.ValueProperty, UiaClient.NameProperty);
            _buttonCache = Cache(UiaClient.AutomationIdProperty, UiaClient.NameProperty);
        }
        foreach (var taskbar in Taskbars())
        {
            // The buttons are XAML inside this child. Windows 10 doesn't have it, and shows its progress to nobody.
            IntPtr bridge = Win32.FindWindowEx(taskbar, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            if (bridge == IntPtr.Zero) continue;
            var e = _uia.ElementFromHandle(bridge);
            _uia.AddPropertyChangedEventHandlerNativeArray(e, UiaClient.ScopeDescendants, null, this, new[] { UiaClient.ValueProperty }, 1);
            _uia.AddStructureChangedEventHandler(e, UiaClient.ScopeDescendants, null, this);
            _taskbars.Add(e);
        }
        return _taskbars.Count > 0;
    }

    private UiaClient.IUIAutomationCacheRequest Cache(params int[] properties)
    {
        var c = _uia.CreateCacheRequest();
        foreach (int p in properties) c.AddProperty(p);
        c.SetTreeFilter(_uia.RawViewCondition());   // the bars are not part of the tidied-up view
        return c;
    }

    private static IEnumerable<IntPtr> Taskbars()
    {
        IntPtr main = Win32.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        // Windows can be set to show a button only on the display its window is on; otherwise the main taskbar has them all.
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
        if (k?.GetValue("MMTaskbarMode") is not 2) yield break;
        IntPtr after = IntPtr.Zero;
        while ((after = Win32.FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return after;
    }

    private void Detach()
    {
        foreach (var e in _taskbars)
        {
            try { _uia.RemovePropertyChangedEventHandler(e, this); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // a taskbar that is gone
            try { _uia.RemoveStructureChangedEventHandler(e, this); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        }
        _taskbars.Clear();
        foreach (var e in _entries.Values) e.Shown?.Drop();
        _entries.Clear();
        BrowserFraction = null;
    }

    // Both arrive on a thread of UI Automation's, as often as the app reports: only note that there is something to read.
    public void HandlePropertyChangedEvent(UiaClient.IUIAutomationElement sender, int property, object value) => Queue(400);
    public void HandleStructureChangedEvent(UiaClient.IUIAutomationElement sender, int change, int[] runtimeId) => Queue(400);

    /// <summary>Reads the taskbar after this long, or sooner if that was already going to happen.</summary>
    private void Queue(int ms)
    {
        long due = Environment.TickCount64 + ms;
        lock (_timer)
        {
            if (due >= _due) return;
            _due = due;
            _timer.Change(ms, Timeout.Infinite);
        }
    }

    private void OnDue()
    {
        // While a game is in front nothing is read, whatever the taskbar says; it catches up afterwards.
        if (FullScreenGuard.IsFullScreenAppActive()) { _timer.Change(5000, Timeout.Infinite); return; }
        lock (_timer) _due = long.MaxValue;
        int again = 0;
        lock (_gate) { try { again = Read(); } catch (Exception quiet) { ErrorLog.Note(quiet); } }
        if (again > 0) Queue(again);
    }

    /// <summary>Looks at the taskbar once. Returns after how many milliseconds to look again, 0 for not before it says something.</summary>
    private int Read()
    {
        if (_taskbars.Count == 0) return 0;
        var now = DateTime.UtcNow;
        var found = _taskbars.SelectMany(Bars).DistinctBy(s => s.Key).ToList();
        var running = WindowTracker.Instance.Apps;
        bool soon = false, live = false, browserMoved = false;
        var browsers = new List<double?>();

        foreach (var s in found)
        {
            var app = AppOf(s.AppId, running);
            if (app.Own) continue;
            if (!_entries.TryGetValue(s.Key, out var e)) _entries[s.Key] = e = new() { Since = now, Moved = now };
            bool moved = e.Fraction != s.Fraction;
            if (moved) (e.Fraction, e.Moved) = (s.Fraction, now);
            if (app.Browser) { browsers.Add(s.Fraction); browserMoved |= moved || e.Since == now; }

            // Some apps leave a full or halted bar behind for good.
            bool left = now - e.Moved > Forgotten;
            live |= !left;
            if (left || app.Browser && DownloadsWatch.Showing) { e.Shown?.Drop(); e.Shown = null; continue; }
            // Something that is over at once is not worth a place in the bar. A browser gets longer: the file may turn up in Downloads.
            if (now - e.Since < TimeSpan.FromSeconds(app.Browser ? 3.5 : 0.9)) { soon = true; continue; }
            e.Shown ??= Activities.Begin(app.Name ?? NameOf(s.ButtonName), app.Browser ? "\uE896" : "\uE9F5", open: () => Open(s.AppId), iconSource: app.Icon);
            e.Shown.Report(s.Fraction, s.State ?? (app.Browser ? Loc.T("Downloading") : null));
        }

        foreach (var (key, e) in _entries.Where(x => found.All(s => s.Key != x.Key)).ToList())
        {
            _entries.Remove(key);
            // The bar goes away when it is done, but also when it was called off. Only say "done" when it was as good as there.
            if (e.Fraction >= 0.97) e.Shown?.Done(); else e.Shown?.Drop();
        }
        BrowserFraction = browsers.Count == 1 ? browsers[0] : null;
        if (browserMoved) BrowserMoved?.Invoke();
        // "Paused" comes without a word, so while something is going on it also looks by itself now and then.
        return soon ? 500 : live ? 2500 : 0;
    }

    private IEnumerable<Seen> Bars(UiaClient.IUIAutomationElement taskbar)
    {
        var bars = taskbar.FindAllBuildCache(UiaClient.ScopeDescendants, _isBar, _barCache);
        for (int i = 0, n = bars?.Length() ?? 0; i < n; i++)
        {
            var bar = bars.GetElement(i);
            var button = _uia.RawViewWalker().GetParentElementBuildCache(bar, _buttonCache);
            if (button?.GetCachedPropertyValue(UiaClient.AutomationIdProperty) is not string id || !id.StartsWith(IdPrefix, StringComparison.Ordinal)) continue;
            // It has no value at all while the app says it doesn't know.
            double? fraction = bar.GetCachedPropertyValueEx(UiaClient.ValueProperty, true) is double v ? v : null;
            // English only: in another language a halted bar just stands still.
            string state = bar.GetCachedPropertyValue(UiaClient.NameProperty) as string;
            state = state == "Paused" ? Loc.T("Paused") : state == "Error" ? Loc.T("Needs attention") : null;
            yield return new(string.Join('.', button.GetRuntimeId()), id[IdPrefix.Length..], button.GetCachedPropertyValue(UiaClient.NameProperty) as string, fraction, state);
        }
    }

    private static RunningApp Running(string id, IEnumerable<RunningApp> running) => running.FirstOrDefault(a => Same(a.Aumid, id)) ?? running.FirstOrDefault(a => Same(a.ExePath, id));
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static (string Name, string Icon, bool Browser, bool Own) AppOf(string id, IReadOnlyList<RunningApp> all)
    {
        var run = Running(id, all);
        var known = run == null ? AppCatalog.Instance.FindByAumid(id) : null;
        string exe = run?.ExePath ?? known?.ExePath ?? (id.Contains('\\') ? id : null);
        string file = exe == null ? "" : System.IO.Path.GetFileNameWithoutExtension(exe);
        return (run?.Name ?? known?.Name, run?.IconSource ?? known?.IconSource ?? exe, Browsers.Contains(file, StringComparer.OrdinalIgnoreCase), Same(exe, Environment.ProcessPath));
    }

    /// <summary>"DaVinci Resolve - 1 running window" is what the button of an app nobody else knows is called.</summary>
    private static string NameOf(string button)
    {
        int cut = button?.LastIndexOf(" - ", StringComparison.Ordinal) ?? -1;
        return cut > 0 ? button[..cut] : button ?? "";
    }

    private static void Open(string id)
    {
        // A copy's progress is in a window of its own, behind File Explorer's others.
        if (Same(id, "Microsoft.Windows.Explorer") && Win32.FindWindow("OperationStatusWindow", null) is var copy && copy != IntPtr.Zero) Win32.ActivateWindow(copy);
        else if (Running(id, WindowTracker.Instance.Apps) is { } app) WindowTracker.ActivateApp(app);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
}
