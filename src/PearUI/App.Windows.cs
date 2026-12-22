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

/// <summary>The windows and popups others can open, the update checks, and pinning to the Dock.</summary>
public partial class App
{
    // ===================== public API for windows =====================
    public void ToggleLauncher()
    {
        if (SettingsStore.Current.LauncherEnabled) _launcher.Toggle();
    }

    private MenuBar.ClipboardPopup _clipboardPopup;

    /// <summary>Opens the clipboard history at the mouse pointer (or closes it if it is already open).</summary>
    public void ToggleClipboardHistory()
    {
        if (!SettingsStore.Current.ClipboardHistory) return;
        if (_clipboardPopup != null) { _clipboardPopup.CloseMenu(); return; }
        Core.ClipboardHistory.Instance.Start();
        var popup = new MenuBar.ClipboardPopup(WindowTracker.Instance.ForegroundWindow);
        popup.PopupClosed += () => { if (_clipboardPopup == popup) _clipboardPopup = null; };
        _clipboardPopup = popup;
        var p = Forms.Cursor.Position;
        popup.ShowAt(p.X, p.Y);
    }

    /// <summary>Shows or hides the Shelf (only while it is turned on in Settings, Desktop and Stage).</summary>
    public void ToggleShelf()
    {
        if (!SettingsStore.Current.ShelfEnabled) return;
        Shell.ShelfWindow.Toggle();
    }

    /// <summary>Screen position and visible width (pixels) of a window's Dock icon; false when it has none.</summary>
    public bool TryGetDockIconCenter(IntPtr hwnd, out System.Windows.Point center, out double iconWidthPx)
    {
        center = default;
        iconWidthPx = 0;
        return DockWindow.For(hwnd) is { } dock && dock.TryGetIconCenter(hwnd, out center, out iconWidthPx);
    }

    /// <summary>The Dock of a window's monitor, to place other topmost windows just below so they never cover it. Zero when it is hidden.</summary>
    public IntPtr DockZAnchor(IntPtr hwnd) => DockWindow.For(hwnd)?.ZAnchor() ?? IntPtr.Zero;

    public bool ControlCenterOpen => _controlCenter?.IsVisible == true;

    public void ToggleControlCenter(Forms.Screen screen) => _controlCenter.Toggle(screen);

    public void ToggleAllApps() => _allApps.Toggle();

    // ===================== updates =====================
    private DispatcherTimer _updateTimer;
    private string _promptedVersion;

    /// <summary>Starts the background checks: shortly after start-up, then a few times a day.</summary>
    private void StartUpdateChecks()
    {
        if (PackageIdentity.IsPackaged) return;   // the Microsoft Store updates this copy
        Updater.CleanUp();
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(6);
            await CheckForUpdates(manual: false);
        };
        _updateTimer.Start();
    }

    /// <summary>
    /// Looks for a newer release and, if there is one, offers to install it. Automatic checks stay quiet when
    /// there is nothing new, when you skipped that version, or while a full-screen app is in front.
    /// Returns a short sentence describing the result.
    /// </summary>
    public async Task<string> CheckForUpdates(bool manual)
    {
        if (PackageIdentity.IsPackaged)
            return manual ? Loc.F("PearUI ({0}) is updated by the Microsoft Store.", ForkVersion.Text(Updater.Current)) : "";
        var s = SettingsStore.Current;
        if (!manual && !s.AutoCheckUpdates) return "";
        try
        {
            var release = await Updater.CheckAsync();
            s.LastUpdateCheck = DateTime.UtcNow;
            SettingsStore.Save(raiseEvent: false);
            if (release == null) return Loc.F("PearUI is up to date ({0}).", ForkVersion.Text(Updater.Current));

            if (!manual)
            {
                if (s.SkippedUpdate == release.Tag || _promptedVersion == release.Tag) return "";
                if (FullScreenGuard.IsFullScreenAppActive()) { if (_updateTimer != null) _updateTimer.Interval = TimeSpan.FromMinutes(10); return ""; }
            }
            _promptedVersion = release.Tag;
            Settings.UpdateWindow.ShowFor(release);
            return Loc.F("PearUI {0} is available.", ForkVersion.Text(release.Version));
        }
        catch
        {
            return manual ? "Couldn't reach GitHub. Check your internet connection and try again." : "";
        }
    }

    private Onboarding.OnboardingWindow _onboarding;

    /// <summary>The welcome tour (shown automatically on the first start; also from the pear menu).</summary>
    public void ShowOnboarding()
    {
        if (_onboarding != null) { _onboarding.Activate(); return; }
        _onboarding = new Onboarding.OnboardingWindow();
        _onboarding.Closed += (_, _) => _onboarding = null;
        _onboarding.Open();
    }

    private Shell.PowerMenuWindow _powerMenu;

    /// <summary>Opens the full-screen power menu, optionally with Restart, Shut Down or Log Out already counting down.</summary>
    public void ShowPowerMenu(Shell.PowerAction? preselect = null)
    {
        if (_powerMenu != null) { _powerMenu.Activate(); return; }
        _powerMenu = new Shell.PowerMenuWindow();
        _powerMenu.Closed += (_, _) => _powerMenu = null;
        _powerMenu.Open(preselect);
    }

    public bool AllAppsHotkeyOk { get; private set; } = true;

    /// <summary>Opens Settings (or brings it to the front). <paramref name="page"/> is a page tag such as "Desktop"; null keeps the current page.</summary>
    public void ShowSettings(string page = null)
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (page != null) _settings.ShowPage(page);
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    public bool IsPinned(RunningApp app) =>
        app != null && Workspaces.DockPins.Current.Any(p => WindowTracker.Matches(p, app));

    public void PinApp(RunningApp app)
    {
        if (app == null) return;
        var pins = Workspaces.DockPins.Current;
        var existing = pins.FirstOrDefault(p => WindowTracker.Matches(p, app));
        if (existing != null) pins.Remove(existing); // toggle
        else
        {
            pins.Add(new PinnedApp
            {
                Name = app.Name,
                Target = app.Aumid != null ? @"shell:AppsFolder\" + app.Aumid : app.ExePath,
                ExePath = app.ExePath,
            });
        }
        SettingsStore.Save();
        _settings?.ReloadPins();
    }

    public void Unpin(PinnedApp pin)
    {
        Workspaces.DockPins.Current.Remove(pin);
        SettingsStore.Save();
        _settings?.ReloadPins();
    }
}
