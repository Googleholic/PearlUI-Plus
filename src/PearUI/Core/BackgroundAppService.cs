namespace PearUI.Core;

/// <summary>
/// Keeps the list of background programs up to date (off the UI thread) for everything that shows it: the icons in the menu bar and the
/// Background apps popup. One scan serves all menu bars. It looks for started and ended programs every few seconds, and only works the list out
/// again when there were any, when the open windows or installed apps changed, or once a minute.
/// </summary>
public sealed class BackgroundAppService
{
    public static BackgroundAppService Instance { get; } = new();

    private volatile List<BackgroundApp> _apps = new();
    private readonly SemaphoreSlim _now = new(0, int.MaxValue);
    private int _started;
    private string _signature = "";

    public IReadOnlyList<BackgroundApp> Apps => _apps;

    /// <summary>Raised on a background thread when the list changed.</summary>
    public event Action Changed;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        _ = Task.Run(Loop);
    }

    /// <summary>Scan again right away (after quitting something, or when a popup opens).</summary>
    public void RefreshNow()
    {
        if (_now.CurrentCount == 0) _now.Release();
    }

    private async Task Loop()
    {
        bool asked = true;
        long lastFull = 0;
        int settling = 0;
        string windows = null;
        IReadOnlyList<AppEntry> installed = null;
        while (true)
        {
            try
            {
                var running = WindowTracker.Instance.Apps;
                bool full = asked || Environment.TickCount64 - lastFull > 60_000;
                if (full) lastFull = Environment.TickCount64;
                // A program that just started makes its tray icon a little later: look a few more times.
                if (ProcessScan.Update(full)) settling = 3; else if (settling > 0) settling--;
                string open = string.Join("|", running.Select(r => r.Key));
                var apps = AppCatalog.Instance.Apps;
                if (!full && settling == 0 && open == windows && ReferenceEquals(apps, installed)) { asked = await _now.WaitAsync(4000); continue; }
                (windows, installed) = (open, apps);

                var snap = new WindowTracker.ProcessSnapshot();
                foreach (var (_, p) in ProcessScan.Programs)
                {
                    snap.Paths.Add(p.Path);
                    if (p.Family != null) snap.Families.Add(p.Family);
                }
                var list = BackgroundAppManager.Find(snap, running);
                string sig = string.Join("|", list.Select(a => a.Target ?? a.ExePath));
                if (sig != _signature)
                {
                    _signature = sig;
                    _apps = list;
                    Changed?.Invoke();
                }
            }
            catch (Exception ex) { ErrorLog.Note(ex); }
            // (Not WhenAny with a delay: every wait it leaves behind would swallow one later RefreshNow.)
            asked = await _now.WaitAsync(4000);
        }
    }
}
