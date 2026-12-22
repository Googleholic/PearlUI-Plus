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

/// <summary>Making a change of the settings or of the displays take effect.</summary>
public partial class App
{
    // ===================== settings =====================
    private void ApplySettings(bool initial)
    {
        var s = SettingsStore.Current;
        var a = _applied;   // compared with below, so it stays as it was even after the glass was switched
        bool changed(Func<AppSettings, object> f) => initial || !Equals(f(a), f(s));

        Guard("apply theme", ThemeManager.Apply);
        if (!initial && changed(x => x.UseBlur)) CheckGlassMode();

        Guard("stage manager setting", () =>
        {
            if (changed(x => x.StageManager)) StageManager.StageManager.Instance.SetEnabled(s.StageManager);

        });
        Guard("notifications", () =>
        {
            // Notifications in PearUI's own look (Windows' own banners are turned off while this is on).
            if (changed(x => x.CustomNotifications))
            {
                if (s.CustomNotifications) { Core.NotificationService.Instance.Start(); MenuBar.NotificationBanners.Start(); }
                else { MenuBar.NotificationBanners.Stop(); Core.NotificationService.Instance.Stop(); }
            }

        });
        Guard("start menu key", () =>
        {
            if (changed(x => x.ReplaceStartMenu))
            {
                _startBlocker?.Dispose();
                // Always on: it also serves the user's own shortcuts. The flag only says whether the Windows key opens All Apps.
                _startBlocker = new Shell.StartMenuBlocker(s.ReplaceStartMenu);
            }
        });
        Guard("shortcuts", () =>
        {
            // Existing installs get the clipboard shortcut once (unless the key is already taken or they removed it later).
            if (!s.ClipboardShortcutAdded)
            {
                s.ClipboardShortcutAdded = true;
                s.Shortcuts ??= new();
                if (!s.Shortcuts.Any(b => b.Action == "clipboard" || string.Equals(b.Keys, "Win+Shift+V", StringComparison.OrdinalIgnoreCase)))
                    s.Shortcuts.Add(new Shell.ShortcutBinding { Keys = "Win+Shift+V", Action = "clipboard" });
                SettingsStore.Save(raiseEvent: false);
            }
            if (!s.ExplorerShortcutAdded)
            {
                s.ExplorerShortcutAdded = true;
                s.Shortcuts ??= new();
                if (!s.Shortcuts.Any(b => b.Action == "explorer" || string.Equals(b.Keys, "Win+E", StringComparison.OrdinalIgnoreCase)))
                    s.Shortcuts.Add(new Shell.ShortcutBinding { Keys = "Win+E", Action = "explorer" });
                SettingsStore.Save(raiseEvent: false);
            }
            if (!s.CopyTextShortcutAdded)
            {
                s.CopyTextShortcutAdded = true;
                s.Shortcuts ??= new();
                if (!s.Shortcuts.Any(b => b.Action == "copytext" || string.Equals(b.Keys, "Win+Shift+X", StringComparison.OrdinalIgnoreCase)))
                    s.Shortcuts.Add(new Shell.ShortcutBinding { Keys = "Win+Shift+X", Action = "copytext" });
                SettingsStore.Save(raiseEvent: false);
            }
            Shell.Shortcuts.Reload();

        });
        Guard("folders in Finder", () =>
        {
            if (!changed(x => x.FoldersInFinder)) return;
            // Listening first: Windows may send a folder as soon as it is told where to.
            if (s.FoldersInFinder) { _foldersTaken = true; Finder.FolderRequests.Start(); Finder.FolderDefault.Set(true); }
            else { _foldersTaken = false; Finder.FolderDefault.Set(false); Finder.FolderRequests.Stop(); }
        });
        Guard("start with Windows", () =>
        {
            if (changed(x => x.StartWithWindows)) StartupManager.Apply(s.StartWithWindows);

        });
        Guard("taskbar", () =>
        {
            if (changed(x => x.HideTaskbar))
            {
                if (s.HideTaskbar) TaskbarController.Hide(); else TaskbarController.Show();
            }

        });
        Guard("desktop right-click menu", () =>
        {
            if (changed(x => x.MacContextMenu))
            {
                if (s.MacContextMenu) Shell.MacContextMenu.Instance.Start(); else Shell.MacContextMenu.Instance.Stop();
            }

        });
        Guard("quick look", () =>
        {
            if (changed(x => x.QuickLook))
            {
                if (s.QuickLook) Shell.QuickLook.Instance.Start(); else Shell.QuickLook.Instance.Stop();
            }

        });
        Guard("shelf", () =>
        {
            // The Shelf reads the edge-tab setting when it starts, so either change restarts it (the saved list is kept).
            if (changed(x => x.ShelfEnabled) || changed(x => x.ShelfEdgeTab))
            {
                Shell.ShelfWindow.Stop();
                if (s.ShelfEnabled) Shell.ShelfWindow.Start();
            }

        });
        // Every time: the host compares the saved list with its windows itself (cheap when nothing changed), and also
        // follows the clock format and the language.
        Guard("widgets", Widgets.WidgetHost.Instance.Apply);

        Guard("app switcher", () =>
        {
            if (changed(x => x.MacAppSwitcher) || changed(x => x.ActivityMonitorForTaskManager))
            {
                // one keyboard hook serves both: Alt+Tab (the Mac switcher) and Ctrl+Shift+Esc (Activity Monitor)
                if (s.MacAppSwitcher || s.ActivityMonitorForTaskManager) Shell.AppSwitcher.Instance.Start(); else Shell.AppSwitcher.Instance.Stop();
            }

        });
        Guard("shake to find cursor", () =>
        {
            if (changed(x => x.ShakeToFindCursor))
            {
                if (s.ShakeToFindCursor) Shell.CursorFinder.Instance.Start(); else Shell.CursorFinder.Instance.Stop();
            }

        });
        if (changed(x => x.MenuBarEnabled) || changed(x => x.MenuBarAllDisplays) || changed(x => x.MenuBarAutoHide)) Guard("menu bar", RebuildMenuBars);

        if (changed(x => x.DockEnabled) || changed(x => x.DockIconSize) || changed(x => x.DockMagnification)
            || changed(x => x.DockMagnifiedSize) || changed(x => x.DockAutoHide) || changed(x => x.DockCornerRadius) || changed(x => x.DockMinimizedWindows) || changed(x => x.DockAllDisplays))
            Guard("dock", RebuildDock);
        else
            Guard("dock items", DockWindow.RefreshAll); // pins / running-apps / All Apps item

        Guard("hotkeys", () =>
        {
            if (changed(x => x.LauncherEnabled) || changed(x => x.LauncherHotkey)) RegisterLauncherHotkey();
            if (changed(x => x.AllAppsHotkey))
            {
                if (_allAppsHotkeyId != 0) _hotkeys.Unregister(_allAppsHotkeyId);
                _allAppsHotkeyId = 0;
                AllAppsHotkeyOk = _hotkeys.Register(s.AllAppsHotkey, ToggleAllApps, out _allAppsHotkeyId);
                if (!AllAppsHotkeyOk) _allAppsHotkeyId = 0;
            }

        });
        if (!initial && changed(x => x.HideWindowsCaptionButtons)) _captionHider?.Apply();

        Guard("window buttons", () =>
        {
            if (changed(x => x.WindowControlsEnabled))
            {
                _trafficLights?.Close();
                _trafficLights = null;
                if (s.WindowControlsEnabled)
                {
                    _trafficLights = new TrafficLightsWindow();
                    _trafficLights.Show();
                }
            }

            if (changed(x => x.WindowControlsEnabled) || changed(x => x.InjectWindowControls) || changed(x => x.WindowControlsPosition)
                || changed(x => string.Join(";", x.WindowControlsExcludedApps ?? new List<string>())))
                _hookInjector?.Apply();
            if (!initial && changed(x => x.WindowControlsPosition)) _trafficLights?.Follow();

        });
        _applied = Clone(s);
    }

    private static AppSettings Clone(AppSettings s) =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s));

    // A game entering full screen changes the display mode, which would rebuild the menu bar and the Dock: new windows over the game, and it
    // minimises itself. So rebuilds wait until no game is in front.
    private bool _rebuildPending;
    private DispatcherTimer _rebuildRetry;

    private bool DeferWhileGameInFront()
    {
        if (!GameDetector.IsGameInFront()) return false;
        _rebuildPending = true;
        _rebuildRetry ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _rebuildRetry.Tick -= RetryRebuild;
        _rebuildRetry.Tick += RetryRebuild;
        _rebuildRetry.Start();
        return true;
    }

    private void RetryRebuild(object sender, EventArgs e)
    {
        if (GameDetector.IsGameInFront()) return;
        _rebuildRetry.Stop();
        if (!_rebuildPending) return;
        _rebuildPending = false;
        RebuildMenuBars();
        RebuildDock();
    }

    private void RebuildMenuBars()
    {
        if (DeferWhileGameInFront()) return;
        foreach (var m in _menuBars) m.Close();
        _menuBars.Clear();
        if (!SettingsStore.Current.MenuBarEnabled) return;

        var screens = SettingsStore.Current.MenuBarAllDisplays ? Forms.Screen.AllScreens : new[] { Forms.Screen.PrimaryScreen };
        foreach (var screen in screens)
        {
            var bar = new MenuBarWindow(screen);
            bar.Show();
            _menuBars.Add(bar);
        }
    }

    private void RebuildDock()
    {
        if (DeferWhileGameInFront()) return;
        if (SettingsStore.Current.DockEnabled) DockWindow.OpenAll(); else DockWindow.CloseAll();
    }

    private void RegisterLauncherHotkey()
    {
        if (_launcherHotkeyId != 0) _hotkeys.Unregister(_launcherHotkeyId);
        _launcherHotkeyId = 0;
        LauncherHotkeyOk = true;
        if (!SettingsStore.Current.LauncherEnabled) return;
        LauncherHotkeyOk = _hotkeys.Register(SettingsStore.Current.LauncherHotkey, ToggleLauncher, out _launcherHotkeyId);
        if (!LauncherHotkeyOk) _launcherHotkeyId = 0;
    }

    private void OnDisplaysChanged()
    {
        Core.ScreenBrightness.DisplaysChanged();
        // A monitor that went or came back: put the menu bar and Dock right at once, not only when everything has settled.
        _displayFast ??= new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(150) };
        _displayFast.Stop();
        _displayFast.Tick -= DisplayFastTick;
        _displayFast.Tick += DisplayFastTick;
        _displayFast.Start();
        _displayDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _displayDebounce.Stop();
        _displayDebounce.Tick -= DisplayTick;
        _displayDebounce.Tick += DisplayTick;
        _displayDebounce.Start();
    }

    private DispatcherTimer _displayFast;
    private string _screensBuilt = Screens();   // what the menu bars and Docks were last made for
    private bool _rebuiltFast;

    /// <summary>The displays, where they are and their scaling, as one text to compare.</summary>
    private static string Screens() =>
        string.Join(";", Forms.Screen.AllScreens.Select(s => $"{s.DeviceName}|{s.Primary}|{s.Bounds}|{Win32.GetScaleForScreen(s)}"));

    private void DisplayFastTick(object sender, EventArgs e)
    {
        _displayFast.Stop();
        if (Screens() == _screensBuilt) return;
        RebuildForDisplays();
        _rebuiltFast = true;
    }

    private void DisplayTick(object sender, EventArgs e)
    {
        _displayDebounce.Stop();
        // Already done a moment ago for these same displays: a second time would only make it all flicker.
        if (!_rebuiltFast || Screens() != _screensBuilt) RebuildForDisplays();
        else Widgets.WidgetHost.Instance.Relayout();
        _rebuiltFast = false;
    }

    private void RebuildForDisplays()
    {
        _screensBuilt = Screens();
        RebuildMenuBars();
        RebuildDock();
        Widgets.WidgetHost.Instance.Relayout();
    }
}
