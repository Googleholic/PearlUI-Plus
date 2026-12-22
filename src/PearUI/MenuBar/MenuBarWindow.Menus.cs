using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using K = PearUI.Shell.Keys;

namespace PearUI.MenuBar;

/// <summary>The menus at the left: the logo, the app in front and its menus.</summary>
public partial class MenuBarWindow
{
    // ===================== menus =====================
    private void BuildMenuTitles()
    {
        MenuTitles.Items.Clear();
        _titleButtons.Clear();
        foreach (var title in TitlesFor(_profile))
        {
            var b = new Button
            {
                Style = (Style)FindResource("BarButton"),
                Content = new TextBlock { Text = Loc.T(title), FontSize = 13 },
                Tag = null,
            };
            b.Click += (_, _) => OpenMenu(b, BuildMenu(title));
            b.MouseEnter += Title_MouseEnter;
            b.DataContext = title;
            _titleButtons.Add(b);
            MenuTitles.Items.Add(b);
        }
    }

    private void Logo_Click(object sender, RoutedEventArgs e) => OpenMenu(LogoButton, BuildLogoMenu());
    private void AppMenu_Click(object sender, RoutedEventArgs e) => OpenMenu(AppNameButton, BuildAppMenu());

    private void OpenMenu(Button owner, List<GlassMenu.Entry> entries)
    {
        if (_openMenu != null)
        {
            bool same = _openButton == owner;
            _openMenu.CloseMenu();
            if (same) return;
        }

        _menuTarget = WindowTracker.Instance.ForegroundWindow;
        var menu = new GlassMenu(entries);
        menu.MenuClosed += () =>
        {
            owner.Tag = null;
            if (_openMenu == menu) { _openMenu = null; _openButton = null; }
        };
        owner.Tag = "Open";
        _openMenu = menu;
        _openButton = owner;
        var pt = owner.PointToScreen(new Point(0, ActualHeight)); // device pixels, just below the bar
        menu.ShowAt((int)pt.X - 2, (int)pt.Y + 2);
    }

    /// <summary>macOS behaviour: while a menu is open, sliding over another title opens that menu.</summary>
    private void Title_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_openMenu == null || sender is not Button b || b == _openButton) return;
        var target = _menuTarget;
        if (b == LogoButton) OpenMenu(b, BuildLogoMenu());
        else if (b == AppNameButton) OpenMenu(b, BuildAppMenu());
        else OpenMenu(b, BuildMenu((string)b.DataContext));
        _menuTarget = target;
    }

    private static GlassMenu.Entry Item(string header, Action action, string gesture = null, bool enabled = true, bool isChecked = false) =>
        new(header, gesture, action, enabled, isChecked);

    /// <summary>null entries become separators.</summary>
    private static List<GlassMenu.Entry> Menu(params GlassMenu.Entry[] items) => items.ToList();

    private List<GlassMenu.Entry> BuildLogoMenu() => Menu(
        Item("About This PC", () => PearUI.Settings.AboutThisPcWindow.ShowWindow()),
        null,
        Item("System Settings…", () => Launch.Settings()),
        Item("All Apps", () => App.Instance.ToggleAllApps(), SettingsStore.Current.AllAppsHotkey),
        Item("Microsoft Store…", () => Launch.Open("ms-windows-store:")),
        Item("Terminal", () => Launch.Terminal(), "Win+T"),
        null,
        Item("Recent Files", () => Launch.Open(@"shell:recent")),
        null,
        Item("Force Quit…", () => PearUI.ActivityMonitor.ActivityMonitorWindow.ShowWindow(), "Ctrl+Shift+Esc"),
        null,
        Item("Sleep", () => App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.Sleep)),
        Item("Restart…", () => App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.Restart)),
        Item("Shut Down…", () => App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.ShutDown)),
        null,
        Item("Lock Screen", () => App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.Lock), "Win+L"),
        Item(Loc.F("Log Out {0}…", Environment.UserName), () => App.Instance.ShowPowerMenu(PearUI.Shell.PowerAction.LogOut)),
        null,
        Item("Welcome to PearUI…", () => App.Instance.ShowOnboarding()),
        Item("PearUI Settings…", () => App.Instance.ShowSettings()),
        Item("Check for Updates…", async () => Shell.ShortcutToast.Show("", await App.Instance.CheckForUpdates(manual: true))),
        Item("Restart PearUI", () => App.Instance.Restart()),
        Item("Quit PearUI", () => App.Instance.Quit()));

    private List<GlassMenu.Entry> BuildAppMenu()
    {
        var app = WindowTracker.Instance.ForegroundApp;
        if (app == null)
        {
            return Menu(
                Item("New File Explorer Window", () => Launch.Open("explorer.exe")),
                Item("Change Wallpaper…", () => Launch.Settings("personalization-background")),
                null,
                Item("Show Desktop", () => Win32.PressKeys(Win32.VK_LWIN, (byte)'D'), "Win+D"),
                null,
                Item("PearUI Settings…", () => App.Instance.ShowSettings()));
        }

        // Grab the full window list for this app (ForegroundApp only describes the app).
        var running = WindowTracker.Instance.Apps.FirstOrDefault(a => a.Key == app.Key) ?? app;
        return Menu(
            Item(Loc.F("About {0}", app.Name), () => { if (app.ExePath != null) Launch.Reveal(app.ExePath); }, enabled: app.ExePath != null),
            null,
            Item("Keep in Dock", () => App.Instance.PinApp(running), isChecked: App.Instance.IsPinned(running)),
            null,
            Item(Loc.F("Hide {0}", app.Name), () => { foreach (var w in running.Windows) WindowTracker.Minimize(w.Hwnd); }, "Win+↓"),
            Item("Hide Others", () => HideOthers(app.Key)),
            Item("Show All", ShowAll),
            null,
            Item(Loc.F("Quit {0}", app.Name), () => WindowTracker.QuitApp(running), "Alt+F4"));
    }

    private List<GlassMenu.Entry> BuildMenu(string title)
    {
        IntPtr t() => _menuTarget;
        const byte C = K.Ctrl, S = K.Shift;
        var custom = ProfileMenu(title);
        if (custom != null) return custom;
        return title switch
        {
            "File" => Menu(
                Item("New Window", () => K.SendTo(t(), C, (byte)'N'), "Ctrl+N"),
                Item("New Tab", () => K.SendTo(t(), C, (byte)'T'), "Ctrl+T"),
                Item("Open…", () => K.SendTo(t(), C, (byte)'O'), "Ctrl+O"),
                null,
                Item("Save", () => K.SendTo(t(), C, (byte)'S'), "Ctrl+S"),
                Item("Save As…", () => K.SendTo(t(), C, S, (byte)'S'), "Ctrl+Shift+S"),
                null,
                Item("Print…", () => K.SendTo(t(), C, (byte)'P'), "Ctrl+P"),
                null,
                Item("Close Window", () => WindowTracker.Close(t()), "Ctrl+W")),
            "Edit" => Menu(
                Item("Undo", () => K.SendTo(t(), C, (byte)'Z'), "Ctrl+Z"),
                Item("Redo", () => K.SendTo(t(), C, (byte)'Y'), "Ctrl+Y"),
                null,
                Item("Cut", () => K.SendTo(t(), C, (byte)'X'), "Ctrl+X"),
                Item("Copy", () => K.SendTo(t(), C, (byte)'C'), "Ctrl+C"),
                Item("Paste", () => K.SendTo(t(), C, (byte)'V'), "Ctrl+V"),
                Item("Select All", () => K.SendTo(t(), C, (byte)'A'), "Ctrl+A"),
                null,
                Item("Find…", () => K.SendTo(t(), C, (byte)'F'), "Ctrl+F"),
                null,
                Item("Emoji & Symbols", () => K.SendTo(t(), K.Win, 0xBE /*VK_OEM_PERIOD*/), "Win+.")),
            "View" => Menu(
                Item("Enter Full Screen", () => K.SendTo(t(), 0x7A /*F11*/), "F11"),
                null,
                Item("Zoom In", () => K.SendTo(t(), C, 0xBB /*VK_OEM_PLUS*/), "Ctrl++"),
                Item("Zoom Out", () => K.SendTo(t(), C, 0xBD /*VK_OEM_MINUS*/), "Ctrl+-"),
                Item("Actual Size", () => K.SendTo(t(), C, (byte)'0'), "Ctrl+0"),
                null,
                Item("Refresh", () => K.SendTo(t(), 0x74 /*F5*/), "F5")),
            "Window" => Menu(
                Item("Minimize", () => WindowTracker.Minimize(t()), "Win+↓"),
                Item("Zoom", () => WindowTracker.ToggleZoom(t()), "Win+↑"),
                null,
                Item("Tile Window to Left of Screen", () => K.SendTo(t(), K.Win, 0x25 /*Left*/), "Win+←"),
                Item("Tile Window to Right of Screen", () => K.SendTo(t(), K.Win, 0x27 /*Right*/), "Win+→"),
                Item("Snap Layouts…", () => K.SendTo(t(), K.Win, (byte)'Z'), "Win+Z"),
                null,
                Workspaces.WorkspaceManager.MoveWindowEntry(t()),
                Item("Mission Control", PearUI.Shell.Features.MissionControl, "Win+Tab"),
                Item("Stage Manager", () => StageManager.StageManager.Instance.Toggle(), isChecked: StageManager.StageManager.Instance.Enabled),
                Item("All Apps", () => App.Instance.ToggleAllApps(), SettingsStore.Current.AllAppsHotkey),
                null,
                Item("Bring All to Front", () =>
                {
                    var app = WindowTracker.Instance.ForegroundApp;
                    var running = app == null ? null : WindowTracker.Instance.Apps.FirstOrDefault(a => a.Key == app.Key);
                    if (running != null) foreach (var w in running.Windows.AsEnumerable().Reverse()) Win32.ActivateWindow(w.Hwnd);
                })),
            _ => Menu(
                Item("Search…", () => App.Instance.ToggleLauncher(), SettingsStore.Current.LauncherHotkey),
                null,
                Item(Loc.F("{0} Help", WindowTracker.Instance.ForegroundApp?.Name ?? Loc.T("App")), () => K.SendTo(t(), 0x70 /*F1*/), "F1"),
                Item("Windows Tips", () => Launch.Open("ms-get-started:")),
                Item("PearUI Settings…", () => App.Instance.ShowSettings())),
        };
    }

    private static void HideOthers(string keepKey)
    {
        foreach (var a in WindowTracker.Instance.Apps.Where(a => a.Key != keepKey))
            foreach (var w in a.Windows) WindowTracker.Minimize(w.Hwnd);
    }

    private static void ShowAll()
    {
        foreach (var a in WindowTracker.Instance.Apps)
            foreach (var w in a.Windows.Where(w => w.Minimized)) Win32.ShowWindowAsync(w.Hwnd, Win32.SW_SHOWNOACTIVATE);
    }
}
