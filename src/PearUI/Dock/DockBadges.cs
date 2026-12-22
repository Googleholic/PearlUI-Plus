using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Dock;

/// <summary>
/// Which Dock icons want attention. Windows keeps no unread count for ordinary programs, so this takes what there is, best first: the badge
/// an app gave Windows, the number in front of its window title, its notifications since it was last in front, and its taskbar button flashing.
/// Use it on the UI thread.
/// </summary>
internal sealed class DockBadges
{
    public static DockBadges Instance { get; } = new();

    private static string Db => NotificationDatabase.File;

    private Dictionary<string, string> _given = new(StringComparer.OrdinalIgnoreCase);   // app id -> badge
    private readonly List<NotificationItem> _unread = new();
    private readonly HashSet<string> _flashing = new(StringComparer.OrdinalIgnoreCase);   // app keys
    private HwndSource _ear;
    private uint _shellMessage;
    private DateTime _dbStamp;
    private bool _reading;

    public event Action Changed;

    public void Start()
    {
        if (_ear != null) return;
        // A window that is never shown: Windows tells such a "shell" window when an app flashes its taskbar button.
        _ear = new HwndSource(new HwndSourceParameters("PearUI Badges") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
        _ear.AddHook(OnMessage);
        _shellMessage = RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(_ear.Handle);
        NotificationService.Instance.Arrived += OnArrived;
        NotificationService.Instance.Changed += OnListChanged;
        WindowTracker.Instance.ForegroundChanged += OnFront;
        _soon = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(700) };
        _soon.Tick += (_, _) => { _soon.Stop(); Poll(); };
        MenuBar.NotificationDigest.RulesChanged += OnRules;
        SettingsStore.Changed += () => _soon.Dispatcher.BeginInvoke(() => { Listen(); Poll(); });   // badges may just have been switched on
        Listen();
        Poll();
    }

    private DispatcherTimer _soon;
    private bool _listening;

    /// <summary>Windows keeps the badges in its notification database: it is read a moment after a write to it. Not while badges are off.</summary>
    private void Listen()
    {
        bool want = SettingsStore.Current.DockBadges;
        if (want == _listening) return;
        _listening = want;
        if (want) NotificationDatabase.Written += OnWritten; else NotificationDatabase.Written -= OnWritten;
    }

    private void OnWritten() => _soon.Dispatcher.BeginInvoke(() => { if (!_soon.IsEnabled) _soon.Start(); });

    /// <summary>The badge for an icon (see <see cref="BadgeText"/>).</summary>
    public string For(PinnedApp pin, RunningApp run)
    {
        static int Rank(string v) => v == "99+" ? 100 : int.TryParse(v, out int n) ? n : 0;
        string given = _given.Where(g => Is(g.Key, pin, run)).Select(g => g.Value).OrderByDescending(Rank).FirstOrDefault();
        if (!string.IsNullOrEmpty(given)) return given;
        int titled = run == null ? 0 : run.Windows.Select(w => BadgeText.FromTitle(w.Title, run.ExePath)).DefaultIfEmpty().Max();
        if (titled > 0) return BadgeText.Number(titled);
        int unread = _unread.Count(n => Is(n.Aumid, pin, run));
        if (unread > 0) return BadgeText.Number(unread);
        return given == "" || run != null && _flashing.Contains(run.Key) ? "" : null;
    }

    /// <summary>Reads the badges apps gave Windows, when its notification database changed.</summary>
    private async void Poll()
    {
        if (!SettingsStore.Current.DockBadges) return;
        if (_reading) { _soon.Start(); return; }
        _reading = true;
        try
        {
            var found = await Task.Run(ReadGiven);
            if (found == null || found.Count == _given.Count && found.All(f => _given.TryGetValue(f.Key, out var v) && v == f.Value)) return;
            _given = found;
            Changed?.Invoke();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { _reading = false; }
    }

    private Dictionary<string, string> ReadGiven()
    {
        var stamp = new[] { Db, Db + "-wal" }.Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max();
        if (stamp == _dbStamp) return null;
        using var db = File.Exists(Db) ? WinSqlite.OpenRead(Db) : null;
        if (db == null) return null;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool ok = db.Query("SELECT h.PrimaryId, n.Payload FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId WHERE n.Type = 'badge' ORDER BY n.Id", r =>
        {
            string badge = BadgeText.FromXml(r.Text(1));
            if (badge != null) map[r.Text(0)] = badge; else map.Remove(r.Text(0));
        });
        if (!ok) return null;
        _dbStamp = stamp;
        return map;
    }

    private void OnArrived(NotificationItem n)
    {
        if (WindowTracker.Instance.ForegroundApp is { } front && Is(n.Aumid, null, front)) return;   // seen as it came
        if (MenuBar.NotificationDigest.ModeOf(n.Aumid) == MenuBar.NotificationMode.Quiet) return;
        _unread.Add(n);
        if (_unread.Count > 300) _unread.RemoveAt(0);
        Changed?.Invoke();
    }

    /// <summary>An app that was just made quiet loses the count it had.</summary>
    private void OnRules()
    {
        if (_unread.RemoveAll(n => MenuBar.NotificationDigest.ModeOf(n.Aumid) == MenuBar.NotificationMode.Quiet) > 0) Changed?.Invoke();
    }

    /// <summary>Dismissed from the list counts as read.</summary>
    private void OnListChanged()
    {
        var still = NotificationService.Instance.Items.Select(i => i.Id).ToHashSet();
        if (_unread.RemoveAll(n => !still.Contains(n.Id)) > 0) Changed?.Invoke();
    }

    private void OnFront()
    {
        if (WindowTracker.Instance.ForegroundApp is not { } front) return;
        bool changed = _flashing.Remove(front.Key);
        changed |= _unread.RemoveAll(n => Is(n.Aumid, null, front)) > 0;
        if (changed) Changed?.Invoke();
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_shellMessage == 0 || (uint)msg != _shellMessage || wParam.ToInt64() != 0x8006 /* HSHELL_FLASH */) return IntPtr.Zero;
        var app = WindowTracker.Instance.Apps.FirstOrDefault(a => a.Windows.Any(w => w.Hwnd == lParam));
        if (app != null && app.Key != WindowTracker.Instance.ForegroundApp?.Key && _flashing.Add(app.Key)) Changed?.Invoke();
        return IntPtr.Zero;
    }

    /// <summary>Is the app with this id the one on the icon?</summary>
    private static bool Is(string aumid, PinnedApp pin, RunningApp run)
    {
        if (string.IsNullOrEmpty(aumid)) return false;
        static bool Same(string a, string b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        if (Same(run?.Aumid, aumid) || Same(pin?.Target, @"shell:AppsFolder\" + aumid)) return true;
        int bang = aumid.IndexOf('!');
        if (bang > 0)   // a Store app: any program of the same package
        {
            string family = aumid[..bang];
            if (run?.ExePath != null && Same(WindowTracker.PackageFamilyFromPath(run.ExePath), family)) return true;
            return pin?.Target != null && pin.Target.StartsWith(@"shell:AppsFolder\" + family + "!", StringComparison.OrdinalIgnoreCase);
        }
        string exe = AppCatalog.Instance.FindByAumid(aumid)?.ExePath;
        return Same(exe, run?.ExePath) || Same(exe, pin?.ExePath);
    }

    [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
}
