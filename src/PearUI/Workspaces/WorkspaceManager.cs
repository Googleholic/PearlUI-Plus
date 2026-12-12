using System.IO;
using System.Windows;
using System.Windows.Threading;
using PearUI.ControlCenter;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Workspaces;

/// <summary>Workspaces in the running app: joins <see cref="WorkspaceEngine"/> to Windows and the rest of PearUI. UI thread.</summary>
public static class WorkspaceManager
{
    private static readonly WindowsDesktops Desktops = new();
    private static readonly Host TheHost = new();
    internal static readonly WorkspaceEngine Engine = new(Desktops, TheHost, () => SettingsStore.Current);
    private static bool _running;

    /// <summary>Raised when another workspace (or none) came to the front, or one was changed.</summary>
    public static event Action Changed;

    public static FocusMode Here => Engine.Here;
    internal static List<FocusMode> All => SettingsStore.Current.FocusModes ??= new();

    public static void Start()
    {
        FocusModes.Seed();
        if (WorkspaceLook.Upgrade(All)) SettingsStore.Save(raiseEvent: false);
        _running = true;
        DesktopState.Changed += Engine.DesktopChanged;
        DesktopState.ListChanged += Engine.DesktopChanged;
        WindowTracker.Instance.AppsChanged += LookForNewWindows;
        Engine.Start();
        LookForNewWindows();
        After(6000, Engine.Sync);      // at sign-in Explorer may not have answered yet
    }

    public static void Stop()
    {
        // A crash on another thread also comes here. The desktops only answer on the UI thread; what was saved is put back next time.
        if (!_running || Application.Current?.Dispatcher.CheckAccess() != true) return;
        _running = false;
        Engine.Stop();
    }

    private sealed class Host : IWorkspaceHost
    {
        private Task _last = Task.CompletedTask;
        private bool? _asked;

        // Setting it tells every window in turn and restarts a service, which must not hold up a desktop switch. One after the other, so the last one wins.
        public bool Quiet
        {
            get => _asked is { } v && !_last.IsCompleted ? v : SystemStatus.GetDoNotDisturb();
            set
            {
                _asked = value;
                if (!_running) { SystemStatus.SetDoNotDisturb(value, quitting: true); return; }
                _last = _last.ContinueWith(_ => { if (_asked == value) SystemStatus.SetDoNotDisturb(value); }, TaskScheduler.Default);
            }
        }

        public bool FileExists(string path) => File.Exists(path);
        public void OpenApps(FocusMode mode) => WorkspaceManager.OpenApps(mode);
        public void Save() => SettingsStore.Save(raiseEvent: false);
        public void Later(Action run) => After(900, run);

        public void Changed()
        {
            Shortcuts.Reload();
            Dock.DockWindow.RefreshAll();
            WorkspaceManager.Changed?.Invoke();
            LookForNewWindows();
        }
    }

    /// <summary>"Do Not Disturb" itself: ends the focus of the mode that is on, not its workspace.</summary>
    internal static void SetQuiet(bool on)
    {
        Engine.EndFocus();
        TheHost.Quiet = on;
    }

    // ---------------------------------------------------------------- going places
    /// <summary>Turns a mode on, or off when it is the one that is on.</summary>
    internal static void Toggle(FocusMode mode)
    {
        if (mode == (Engine.Here ?? Engine.Active)) Engine.Leave(mode);
        else Go(mode);
    }

    internal static void Go(FocusMode mode, IntPtr bring = default)
    {
        if (!Engine.IsWorkspace(mode) && !mode.Silence && mode.Apps.Count == 0) { FocusEditor.Edit(mode); return; }   // it would do nothing yet
        bool ok = Engine.Go(mode, bring);
        ShortcutToast.Show("", ok ? mode.Name : Loc.F("Windows couldn't switch to {0}", mode.Name));
    }

    internal static void MoveWindow(IntPtr window, FocusMode mode)
    {
        if (window == IntPtr.Zero || !Win32.IsWindow(window)) { ShortcutToast.Show("", Loc.T("No window to act on (click the window first)")); return; }
        if (!Engine.IsWorkspace(mode)) { ShortcutToast.Show("", Loc.F("{0} has no desktop of its own", mode.Name)); return; }
        if (Engine.MoveWindow(window, mode)) ShortcutToast.Show("", mode.Name);
        else ShortcutToast.Show("", Loc.T("Moving windows between desktops needs Windows 11 24H2 or newer"));
    }

    // ---------------------------------------------------------------- apps
    private static readonly string[] Browsers = { "chrome.exe", "msedge.exe", "brave.exe", "vivaldi.exe", "opera.exe" };

    internal static PinnedApp PinFor(string target)
    {
        var app = AppCatalog.Instance.Apps.FirstOrDefault(a => a.Target == target);
        return new PinnedApp { Name = app?.Name ?? "", Target = target, ExePath = app?.ExePath };
    }

    /// <summary>A running app as the lists of a workspace name it; null when it is not among the installed apps.</summary>
    internal static string TargetOf(RunningApp run) =>
        ((run.Aumid == null ? null : AppCatalog.Instance.FindByAumid(run.Aumid)) ?? (run.ExePath == null ? null : AppCatalog.Instance.FindByExe(run.ExePath)))?.Target;

    /// <summary>
    /// Opens the apps that have no window yet. One that is open on another desktop is left there: starting it again usually
    /// brings that window to the front, and Windows would go to its desktop. Browsers and File Explorer can have another window here.
    /// </summary>
    private static void OpenApps(FocusMode mode)
    {
        if (mode.Apps.Count == 0) return;
        var windows = WindowTracker.Instance.WindowsOnAllDesktops();
        Guid here = DesktopState.Current;
        foreach (string target in mode.Apps)
        {
            var pin = PinFor(target);
            var mine = windows.Where(w => WindowTracker.Matches(pin, w.App)).ToList();
            if (mine.Count == 0) { Launch.Open(target); continue; }
            if (!Engine.IsWorkspace(mode) || mine.Any(w => DesktopState.Of(w.Window.Hwnd) is var d && (d == here || d == Guid.Empty))) continue;
            string exe = mine[0].App.ExePath, file = exe == null ? "" : Path.GetFileName(exe).ToLowerInvariant();
            if (Browsers.Contains(file)) Launch.Open(exe, "--new-window");
            else if (file == "explorer.exe") Launch.Open("explorer.exe");
        }
    }

    private static HashSet<IntPtr> _known;      // windows that are not new; null while no workspace asks for an app

    /// <summary>"Always open this app here": a window that appears for the first time goes to its workspace, and you with it if you opened it.</summary>
    private static void LookForNewWindows()
    {
        if (!_running || !Engine.WatchesWindows) { _known = null; return; }
        bool first = _known == null;
        _known ??= new();
        _known.RemoveWhere(h => !Win32.IsWindowVisible(h));      // closed, or put away in the tray
        // Windows waiting on another desktop are not new when you get there.
        Win32.EnumWindows((h, _) =>
        {
            if (Win32.IsWindowVisible(h) && !_known.Contains(h) && (first || WindowTracker.OnAnotherDesktop(h))) _known.Add(h);
            return true;
        }, IntPtr.Zero);
        if (first) return;
        foreach (var app in WindowTracker.Instance.Apps)
            foreach (var w in app.Windows)
                if (_known.Add(w.Hwnd)) Place(app, w.Hwnd, 0);
    }

    private static void Place(RunningApp app, IntPtr window, int tries)
    {
        if (!_running || !Win32.IsWindowVisible(window) || GameDetector.IsGameInFront()) return;
        if (DesktopState.Of(window) == Guid.Empty)
        {
            // A window that has only just appeared is not on Windows' list yet.
            if (tries < 4) After(120, () => Place(app, window, tries + 1));
            return;
        }
        if (!WindowTracker.Instance.IsStageWindow(window)) return;   // dialogs stay with their app
        var home = Engine.HomeFor(window, target => WindowTracker.Matches(PinFor(target), app));
        if (home == null) return;
        if (Win32.GetForegroundWindow() == window) Engine.MoveWindow(window, home);
        else Desktops.MoveWindow(window, home.DesktopId);
    }

    private static void After(int ms, Action run)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); run(); };
        t.Start();
    }

    // ---------------------------------------------------------------- shortcuts and menus
    /// <summary>Once a workspace is in use, Win+Alt+1 to 9 exist for as many as there are, and 0 is the list. Until then other programs keep these keys.</summary>
    internal static bool HasShortcut(int number) => Engine.InUse && number <= All.Count;

    internal static IEnumerable<ShortcutAction> ShortcutActions()
    {
        static FocusMode Nth(int i) => i <= All.Count ? All[i - 1] : null;
        yield return new() { Id = "workspaces", Group = "PearUI", Title = "Show workspaces", Run = _ => WorkspacesPopup.ShowAtPointer() };
        for (int n = 1; n <= 9; n++)
        {
            int i = n;
            yield return new() { Id = "workspace-" + i, Group = "PearUI", Title = "Switch to workspace " + i, Run = _ => { if (Nth(i) is { } m) Go(m); } };
            yield return new() { Id = "moveworkspace-" + i, Group = "PearUI", Title = "Move window to workspace " + i, Run = _ => { if (Nth(i) is { } m) MoveWindow(WindowActions.Target(), m); } };
        }
    }

    internal static GlassMenu.Entry MoveWindowEntry(IntPtr window) => new("Move to Workspace", Enabled: SettingsStore.Current.WorkspacesEnabled && window != IntPtr.Zero, Sub: () =>
    {
        var list = new List<GlassMenu.Entry>();
        foreach (var m in All.Where(Engine.IsWorkspace))
            list.Add(new(m.Name, Icons: m.Glyph, Checked: m.DesktopId != Guid.Empty && DesktopState.Of(window) == m.DesktopId, Action: () => MoveWindow(window, m)));
        if (list.Count > 0) list.Add(null);
        list.Add(new("New Workspace…", Action: () => FocusEditor.Edit(null)));
        return list;
    });
}
