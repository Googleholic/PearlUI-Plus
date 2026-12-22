using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using PearUI.ControlCenter;
using PearUI.Core;
using PearUI.Dock;
using PearUI.Launcher;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Settings;
using PearUI.Themes;
using PearUI.WindowControls;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace PearUI;

public partial class App : Application
{
    public static App Instance => (App)Current;

    private const string MutexName = "PearUI.SingleInstance.v1";
    private const string QuitEventName = "PearUI.Quit.v1";
    private const string ShowEventName = "PearUI.ShowSettings.v1";

    private Mutex _mutex;
    private EventWaitHandle _quitEvent, _showEvent;
    private HotkeyManager _hotkeys;
    private int _launcherHotkeyId;
    private Forms.NotifyIcon _tray;

    private readonly List<MenuBarWindow> _menuBars = new();
    private LauncherWindow _launcher;
    private ControlCenterWindow _controlCenter;
    private SettingsWindow _settings;
    private TrafficLightsWindow _trafficLights;
    private AllApps.AllAppsWindow _allApps;
    private Shell.HotCorners _hotCorners;
    private WindowFitter _windowFitter;
    private SurfaceRepair _surfaceRepair;
    private Shell.StartMenuBlocker _startBlocker;
    private WindowControls.CaptionButtonHider _captionHider;
    private WindowControls.WindowHookInjector _hookInjector;
    private int _allAppsHotkeyId;
    private bool _glassApplied;

    private AppSettings _applied;
    private DispatcherTimer _displayDebounce;
    private bool _quitting;
    private bool _ownsShell;      // this copy runs the shell; helper copies (--info, --services...) and a second start don't, and must leave it alone
    private bool _foldersTaken;   // Finder opens folders for Windows now (FolderDefault)

    public bool LauncherHotkeyOk { get; private set; } = true;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    protected override void OnStartup(StartupEventArgs e)
    {
        Motion.Init();   // animations at the monitor's refresh rate, not 60 fps
        base.OnStartup(e);
        // Started via "dotnet PearUI.dll": detach from (and thereby close) the host's console window.
        FreeConsole();
        // Used by install.ps1: save the pear logo as an .ico for the Start Menu shortcut, then exit.
        int iconArg = Array.FindIndex(e.Args, a => a.Equals("--write-icon", StringComparison.OrdinalIgnoreCase));
        if (iconArg >= 0 && iconArg + 1 < e.Args.Length)
        {
            try { WritePngIco(e.Args[iconArg + 1], new[] { 256, 128, 96, 64, 48, 40, 32, 24, 20, 16 }); }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            Shutdown();
            return;
        }

        // Used by install.ps1: macOS-style Windows Terminal + Command Prompt as default, then exit.
        if (e.Args.Any(a => a.Equals("--setup-terminal", StringComparison.OrdinalIgnoreCase)))
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "pearui-terminal-setup.txt"), TerminalSetup.Apply()); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            Shutdown();
            return;
        }

        // Used by the uninstaller: make sure the Windows taskbar is visible and folders open in File Explorer again, then exit.
        if (e.Args.Any(a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase)))
        {
            try { TaskbarController.RestoreIfCrashed(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            try { Core.NotificationService.RestoreBanners(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            try { Finder.FolderDefault.Set(false); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // or folders would need a PearUI that is gone
            Shutdown();
            return;
        }

        // "info" command of PearUI Terminal: print the system summary and exit.
        if (e.Args.Any(a => a.Equals("--info", StringComparison.OrdinalIgnoreCase)))
        {
            try { SystemInfo.Print(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            Shutdown();
            return;
        }

        // Elevated helper: apply service changes chosen in Settings → Performance, then exit.
        int si = Array.FindIndex(e.Args, a => a.Equals("--services", StringComparison.OrdinalIgnoreCase));
        int di = Array.FindIndex(e.Args, a => a.Equals("--debloat", StringComparison.OrdinalIgnoreCase));
        if (si >= 0 || di >= 0)
        {
            if (si >= 0 && si + 1 < e.Args.Length) { try { OptionalServices.ApplyFromArgs(e.Args[si + 1]); } catch (Exception quiet) { ErrorLog.Note(quiet); } }
            if (di >= 0 && di + 1 < e.Args.Length) { try { Debloat.ApplyFromArgs(e.Args[di + 1]); } catch (Exception quiet) { ErrorLog.Note(quiet); } }
            Shutdown();
            return;
        }

        bool quitRequested = e.Args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase));

        _mutex = new Mutex(true, MutexName, out bool first);
        if (!first && e.Args.Any(a => a.Equals("--restarted", StringComparison.OrdinalIgnoreCase)))
        {
            // Relaunched by the previous copy, which is still shutting down: wait for its lock.
            try { first = _mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            // Another instance is running: forward the request and exit.
            try { EventWaitHandle.OpenExisting(quitRequested ? QuitEventName : ShowEventName).Set(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            Shutdown();
            return;
        }
        _ownsShell = true;   // from here on Cleanup puts Windows back (also for --quit after a crash)
        if (quitRequested) { Shutdown(); return; }

        // Get the shell up first while everything else is still loading at sign-in.
        try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.High; } catch (Exception quiet) { ErrorLog.Note(quiet); }

        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        ThreadPool.RegisterWaitForSingleObject(_quitEvent, (_, _) => Dispatcher.BeginInvoke(Quit), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => Dispatcher.BeginInvoke(() => ShowSettings()), null, -1, false);

        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => { Log(ex.ExceptionObject as Exception); Cleanup(); };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log(ex.Exception); ex.SetObserved(); };
        SessionEnding += (_, _) => Cleanup();

        // Every start-up step runs on its own: one that fails is written to error.log (with its name) and the rest still run, so a
        // problem in one part can't leave PearUI running with no menu bar and no Dock.
        Guard("restore the taskbar", TaskbarController.RestoreIfCrashed);
        Guard("load settings", SettingsStore.Load);
        Guard("migrate icons", MacIcons.Migrate);
        Guard("language", Loc.Init);
        Guard("theme", ThemeManager.Initialize);
        Guard("efficiency mode", Efficiency.Start);   // before anything reads its polling intervals
        Guard("virtual desktops", DesktopState.Start);
        Guard("unfinished files", Actions.FileJob.RemoveLeftovers);
        Guard("window tracker", () => WindowTracker.Instance.Start());
        Guard("app list", () =>
        {
            _ = AppCatalog.Instance.LoadAsync();
            AppCatalog.Instance.Loaded += () => Dispatcher.BeginInvoke(() => { WindowTracker.Instance.ForgetNames(); WindowTracker.Instance.Refresh(); });
            // Warm every icon in the background so the Dock, All Apps and search show them instantly.
            ShellIcons.Prefetch(SettingsStore.Current.PinnedApps.Select(p => AppCatalog.Instance.IconFor(p.Target)), ShellIcons.PixelsFor(SettingsStore.Current.DockMagnifiedSize * 1.25));
            AppCatalog.Instance.Loaded += () => ShellIcons.Prefetch(AppCatalog.Instance.Apps.Select(a => a.IconSource), ShellIcons.PixelsFor(96));
        });

        // With WhiteSur or Mixed icons, newly installed apps (and new matches) get their icon without opening Settings.
        AppCatalog.Instance.Loaded += async () =>
        {
            IconStyles.Rekey();
            ShellIcons.InvalidateAll();
            MacIcons.RaiseChanged();
            if (IconStyles.Global is not (IconStyles.WhiteSur or IconStyles.Mixed)) return;
            try { await WhiteSurIcons.BuildAllAsync(null); MacIcons.RaiseChanged(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        };
        _hotkeys = new HotkeyManager();
        Guard("glass check", () => _glassApplied = Backdrop.BlurAvailable);
        Guard("popups", CreatePopups);
        Guard("tray icon", CreateTray);
        Guard("hot corners", () =>
        {
            _hotCorners = new Shell.HotCorners { Interval = Efficiency.Interval(Poll.HotCorners) };
            Efficiency.Changed += () => { if (_hotCorners != null) _hotCorners.Interval = Efficiency.Interval(Poll.HotCorners); };
        });
        Guard("window fitter", () => _windowFitter = new WindowFitter());
        Guard("surface repair", () => _surfaceRepair = new SurfaceRepair());
        Guard("caption buttons", () => _captionHider = new WindowControls.CaptionButtonHider());
        Guard("window controls hook", () => _hookInjector = new WindowControls.WindowHookInjector());
        Guard("window animations", WindowControls.WindowAnimator.Warm);
        Guard("window animation pictures", WindowControls.WindowAnimator.StartPriming);

        SettingsStore.Changed += () => Dispatcher.BeginInvoke(() => ApplySettings(false));
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(OnDisplaysChanged);
        // Transparency effects toggled in Windows (or by battery saver): rebuild surfaces in the right mode.
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(CheckGlassMode);
        ApplySettings(true);
        Guard("tiling", Tiling.Tiler.Start);
        Guard("stage manager", () => { if (SettingsStore.Current.StageManager) StageManager.StageManager.Instance.SetEnabled(true); });

        // First start: greet the user once the menu bar and Dock are up.
        if (!SettingsStore.Current.OnboardingDone)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            t.Tick += (_, _) => { t.Stop(); if (!SettingsStore.Current.OnboardingDone) ShowOnboarding(); };
            t.Start();
        }

        Guard("interrupted renames", Finder.Renames.Repair);
        Guard("workspaces", Workspaces.WorkspaceManager.Start);
        Guard("update checks", StartUpdateChecks);
        Guard("memory trimmer", MemoryTrimmer.Start);
        Guard("settings copies", SettingsCopies.Start);
        Guard("saved icons", ShellIcons.TidyLater);
        Guard("live activities", MenuBar.ActivitySources.Start);
        Guard("focus in calls", ControlCenter.AutoFocus.Start);
        Guard("vpn", MenuBar.Vpn.VpnService.Instance.Start);
        Guard("oled care", Shell.OledCare.Start);
        Guard("rules and alerts", Automation.AutomationHost.Start);

        // The High priority above is for sign-in only: once everything has loaded, go back to Normal, as Explorer runs.
        var settle = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(30) };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            try { System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal; } catch (Exception quiet) { ErrorLog.Note(quiet); }
        };
        settle.Start();

        // "PearUI.exe --terminal": also open the Terminal once everything is up.
        if (e.Args.Any(a => a.Equals("--terminal", StringComparison.OrdinalIgnoreCase)))
            Dispatcher.BeginInvoke(() => Launch.Terminal(), DispatcherPriority.ApplicationIdle);
    }

    private bool _prewarmHooked;

    private void CreatePopups()
    {
        System.Threading.Tasks.Task.Run(Shell.LiquidLens.Warm);
        _launcher?.Close();
        _controlCenter?.Close();
        _allApps?.Close();
        _launcher = new LauncherWindow();
        _controlCenter = new ControlCenterWindow();
        _allApps = new AllApps.AllAppsWindow();
        if (!_prewarmHooked)   // once: this runs again each time glass is switched
        {
            _prewarmHooked = true;
            AppCatalog.Instance.Loaded += () => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => _allApps?.Prewarm());
        }
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(_allApps.Prewarm));
    }

    /// <summary>Glass windows and see-through fallback windows are different window types: recreate on change.</summary>
    private void CheckGlassMode()
    {
        bool glass = Backdrop.BlurAvailable;
        if (glass == _glassApplied || _quitting) return;
        _glassApplied = glass;
        ThemeManager.Apply();
        CreatePopups();
        RebuildMenuBars();
        RebuildDock();
        if (StageManager.StageManager.Instance.Enabled)
        {
            StageManager.StageManager.Instance.SetEnabled(false);
            StageManager.StageManager.Instance.SetEnabled(true);
        }
        if (SettingsStore.Current.ShelfEnabled)
        {
            Shell.ShelfWindow.Stop();
            Shell.ShelfWindow.Start();
        }
        Widgets.WidgetHost.Instance.Rebuild();
    }

    // ===================== shutdown =====================
    /// <summary>Quits and starts PearUI again a moment later.</summary>
    public void Restart()
    {
        try
        {
            string exe = Environment.ProcessPath;
            // Started through the .NET host (dotnet PearUI.dll): start it the same way.
            string args = System.IO.Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? "\"" + typeof(App).Assembly.Location + "\" " : "";
            // The new copy starts right away and waits for this one to let go of the single-instance lock (--restarted).
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args + "--restarted")
            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            System.Diagnostics.Process.Start(psi);
        }
        catch { return; }   // could not set up the restart: stay running
        Quit();
    }

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Cleanup();
        Shutdown();
    }

    private void Cleanup()
    {
        if (!_ownsShell) return;
        SettingsStore.Flush();   // first: Windows gives little time when it shuts down
        // Folders open in File Explorer again. Only for the copy that took them over: this also runs when a second copy ends at once.
        if (_foldersTaken) try { _foldersTaken = false; Finder.FolderDefault.Set(false); Finder.FolderRequests.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Core.ClipboardHistory.Instance.SaveNow(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Workspaces.WorkspaceManager.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // wallpapers and notifications are yours again
        try { Shell.ShelfWindow.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }        // saves shelf.json
        try { Widgets.WidgetHost.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Shell.CursorFinder.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Shell.QuickLook.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Shell.AppSwitcher.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // Alt+Tab is Windows' own again
        try { MenuBar.NotificationBanners.Stop(); Core.NotificationService.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // Windows' banners come back
        try { Shell.MacContextMenu.Instance.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { TaskbarController.Show(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { _hotCorners?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Tiling.Tiler.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }             // remembers where the tiled windows came from
        try { _windowFitter?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { _startBlocker?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); } // Windows key opens Start again
        try { _hookInjector?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); } // takes the in-app buttons out of every app
        try { _captionHider?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); } // gives every app its Windows buttons back
        try
        {
            // Hand back windows Stage Manager tucked away (keeps the saved preference).
            if (StageManager.StageManager.Instance.Enabled)
            {
                StageManager.StageManager.Instance.SetEnabled(false);
                SettingsStore.Current.StageManager = true;
                SettingsStore.Save(raiseEvent: false);
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        try
        {
            foreach (var m in _menuBars) m.Close(); // unregisters the AppBars, releasing reserved screen space
            _menuBars.Clear();
            DockWindow.CloseAll();
            _trafficLights?.Close();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { _hotkeys?.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { WindowTracker.Instance.Dispose(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { Finder.Renames.Stop(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // a moment for files that are being renamed
        try { Actions.FileJob.StopAll(); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // half-made files go, ffmpeg stops
        try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch (Exception quiet) { ErrorLog.Note(quiet); }
        SettingsStore.Flush();   // what the steps above saved, before a copy that waits for this one reads the file
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_quitting) Cleanup();   // Quit has done it already
        if (_ownsShell) try { _mutex?.ReleaseMutex(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        base.OnExit(e);
    }

    /// <summary>Runs one step; if it throws, the failure is logged with the step's name and the caller carries on.</summary>
    private static void Guard(string step, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log(new InvalidOperationException("Start-up step failed: " + step, ex)); }
    }

    private static void Log(Exception ex)
    {
        if (ex != null) ErrorLog.Write(ex.ToString());
    }
}
