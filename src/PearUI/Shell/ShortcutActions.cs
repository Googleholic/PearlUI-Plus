using System.Diagnostics;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

public enum ArgKind { None, Target, Command, App }

/// <summary>Everything a shortcut can do. Each action has an id (saved in the settings), a title and a group for the picker.</summary>
public sealed class ShortcutAction
{
    public string Id { get; init; }
    public string Title { get; init; }
    public string Group { get; init; }
    public ArgKind Arg { get; init; }
    public Action<string> Run { get; init; }
    /// <summary>The same, saying how it went; null for the actions that can't tell.</summary>
    internal Func<string, Task<ActionResult>> Do { get; init; }
    /// <summary>What it has to say (the name of the speakers, "muted") is shown instead of its title.</summary>
    internal bool SaysResult { get; init; }
}

public static class ShortcutActions
{
    private const string GroupPearUI = "PearUI", GroupWindows = "Windows", GroupSystem = "System", GroupLaunch = "Launch", GroupTiling = "Tiling";

    private static ShortcutAction A(string id, string group, string title, Action run, ArgKind arg = ArgKind.None) =>
        new() { Id = id, Group = group, Title = title, Arg = arg, Run = _ => run() };

    private static ShortcutAction A(string id, string group, string title, ArgKind arg, Action<string> run) =>
        new() { Id = id, Group = group, Title = title, Arg = arg, Run = run };

    private static ShortcutAction Checked(string id, string group, string title, Func<Task<ActionResult>> run, bool saysResult = false) =>
        new() { Id = id, Group = group, Title = title, SaysResult = saysResult, Do = _ => run(), Run = _ => Tell(null, run()) };

    /// <summary>An action that opens something: by itself it runs as always, in a chain it says whether that went well.</summary>
    private static ShortcutAction Opener(string id, string title, ArgKind arg, Action<string> run, Func<string, Task<ActionResult>> check) =>
        new() { Id = id, Group = GroupLaunch, Title = title, Arg = arg, Run = run, Do = check };

    private static void Key(params byte[] keys) => Win32.PressKeys(keys);

    public static readonly IReadOnlyList<ShortcutAction> All = new List<ShortcutAction>
    {
        // PearUI
        A("search", GroupPearUI, "Open search", () => App.Instance.ToggleLauncher()),
        // Win+E: PearUI's Finder (opens it, or hides it when it is the window in front), unless Settings → General says File Explorer.
        A("explorer", GroupLaunch, "Open Finder or File Explorer", () =>
        {
            if (SettingsStore.Current.FinderOnWinE) Finder.FinderWindow.Toggle(); else RunOrRaise("explorer.exe");
        }),
        A("finder", GroupPearUI, "Show or hide Finder", () => Finder.FinderWindow.Toggle()),
        A("clipboard", GroupPearUI, "Open clipboard history", () => App.Instance.ToggleClipboardHistory()),
        A("allapps", GroupPearUI, "Open All Apps", () => App.Instance.ToggleAllApps()),
        A("terminal", GroupPearUI, "Show or hide Terminal", () => Terminal.TerminalWindow.Toggle()),
        A("terminal-tab", GroupPearUI, "New Terminal tab", () => Core.Launch.Terminal(true)),
        A("controlcenter", GroupPearUI, "Toggle Control Center", () => App.Instance.ToggleControlCenter(Forms.Screen.FromPoint(Forms.Cursor.Position))),
        A("missioncontrol", GroupPearUI, "Mission Control (all windows)", Features.MissionControl),
        A("stagemanager", GroupPearUI, "Toggle Stage Manager", ToggleStageManager),
        A("shelf", GroupPearUI, "Show or hide the Shelf", () => App.Instance.ToggleShelf()),
        A("widgets", GroupPearUI, "Show or hide widgets", ToggleWidgets),
        A("settings", GroupPearUI, "Open PearUI Settings", () => App.Instance.ShowSettings()),
        A("darkmode", GroupPearUI, "Toggle Dark Mode", () => SystemStatus.SetSystemDark(!SystemStatus.IsSystemDark())),

        // Windows (the window in front)
        Checked("win-left", GroupWindows, "Tile window to the left half", () => WindowActions.Place(0, 0, 0.5, 1)),
        Checked("win-right", GroupWindows, "Tile window to the right half", () => WindowActions.Place(0.5, 0, 0.5, 1)),
        Checked("win-top", GroupWindows, "Tile window to the top half", () => WindowActions.Place(0, 0, 1, 0.5)),
        Checked("win-bottom", GroupWindows, "Tile window to the bottom half", () => WindowActions.Place(0, 0.5, 1, 0.5)),
        Checked("win-topleft", GroupWindows, "Tile window to the top-left corner", () => WindowActions.Place(0, 0, 0.5, 0.5)),
        Checked("win-topright", GroupWindows, "Tile window to the top-right corner", () => WindowActions.Place(0.5, 0, 0.5, 0.5)),
        Checked("win-bottomleft", GroupWindows, "Tile window to the bottom-left corner", () => WindowActions.Place(0, 0.5, 0.5, 0.5)),
        Checked("win-bottomright", GroupWindows, "Tile window to the bottom-right corner", () => WindowActions.Place(0.5, 0.5, 0.5, 0.5)),
        Checked("win-third-1", GroupWindows, "Tile window to the left or top third", () => WindowActions.PlacePart("win-third-1")),   // rows on an upright screen
        Checked("win-third-2", GroupWindows, "Tile window to the middle third", () => WindowActions.PlacePart("win-third-2")),
        Checked("win-third-3", GroupWindows, "Tile window to the right or bottom third", () => WindowActions.PlacePart("win-third-3")),
        Checked("win-twothirds-1", GroupWindows, "Tile window to the left or top two thirds", () => WindowActions.PlacePart("win-twothirds-1")),
        Checked("win-twothirds-2", GroupWindows, "Tile window to the right or bottom two thirds", () => WindowActions.PlacePart("win-twothirds-2")),
        Checked("win-middle", GroupWindows, "Centre stage (window in the middle half)", () => WindowActions.PlacePart("win-middle")),
        Checked("win-quarter-1", GroupWindows, "Tile window to the first of four columns or rows", () => WindowActions.PlacePart("win-quarter-1")),
        Checked("win-quarter-2", GroupWindows, "Tile window to the second of four columns or rows", () => WindowActions.PlacePart("win-quarter-2")),
        Checked("win-quarter-3", GroupWindows, "Tile window to the third of four columns or rows", () => WindowActions.PlacePart("win-quarter-3")),
        Checked("win-quarter-4", GroupWindows, "Tile window to the last of four columns or rows", () => WindowActions.PlacePart("win-quarter-4")),
        Checked("win-center", GroupWindows, "Center window", WindowActions.Center),
        A("win-max", GroupWindows, "Maximize or restore window", WindowActions.ToggleMaximize),
        A("win-min", GroupWindows, "Minimize window", WindowActions.Minimize),
        A("win-close", GroupWindows, "Close window", WindowActions.Close),
        Checked("win-display", GroupWindows, "Move window to the next display", WindowActions.NextDisplay),
        A("desktop", GroupWindows, "Show the desktop", () => Key(Win32.VK_LWIN, (byte)'D')),

        // Automatic tiling
        A("tiling", GroupTiling, "Turn tiling on or off (this desktop and display)", Tiling.Tiler.Toggle),
        A("tiling-layout", GroupTiling, "Next tiling layout", Tiling.Tiler.NextStyle),
        A("tile-left", GroupTiling, "Go to the window on the left", () => Tiling.Tiler.Focus(Tiling.TileSide.Left)),
        A("tile-right", GroupTiling, "Go to the window on the right", () => Tiling.Tiler.Focus(Tiling.TileSide.Right)),
        A("tile-up", GroupTiling, "Go to the window above", () => Tiling.Tiler.Focus(Tiling.TileSide.Up)),
        A("tile-down", GroupTiling, "Go to the window below", () => Tiling.Tiler.Focus(Tiling.TileSide.Down)),
        A("tile-swap-left", GroupTiling, "Swap with the window on the left", () => Tiling.Tiler.Swap(Tiling.TileSide.Left)),
        A("tile-swap-right", GroupTiling, "Swap with the window on the right", () => Tiling.Tiler.Swap(Tiling.TileSide.Right)),
        A("tile-swap-up", GroupTiling, "Swap with the window above", () => Tiling.Tiler.Swap(Tiling.TileSide.Up)),
        A("tile-swap-down", GroupTiling, "Swap with the window below", () => Tiling.Tiler.Swap(Tiling.TileSide.Down)),
        A("tile-main", GroupTiling, "Make this the main window", Tiling.Tiler.MakeMain),
        A("tile-grow", GroupTiling, "Make the tile larger", () => Tiling.Tiler.Grow(1)),
        A("tile-shrink", GroupTiling, "Make the tile smaller", () => Tiling.Tiler.Grow(-1)),
        A("tile-float", GroupTiling, "Float this window, or tile it again", Tiling.Tiler.ToggleFloat),

        // System
        A("lock", GroupSystem, "Lock the screen", Core.Launch.Lock),
        A("sleep", GroupSystem, "Sleep", Core.Launch.Sleep),
        A("screenshot", GroupSystem, "Take a screenshot (snip)", Screenshots.ShotCapture.Start),
        A("copytext", GroupSystem, "Copy text from the screen", TextGrab.Start),
        A("taskmanager", GroupSystem, "Open Task Manager", () => Core.Launch.Open("taskmgr.exe")),
        A("volume-up", GroupSystem, "Volume up", () => Key(0xAF)),
        A("volume-down", GroupSystem, "Volume down", () => Key(0xAE)),
        A("volume-mute", GroupSystem, "Mute", () => Key(0xAD)),
        Checked("output-next", GroupSystem, "Next sound output", SoundActions.NextOutput, saysResult: true),
        Checked("mic-mute", GroupSystem, "Mute or unmute the microphone", SoundActions.ToggleMicrophone, saysResult: true),
        A("media-play", GroupSystem, "Play or pause", () => Key(0xB3)),
        A("media-next", GroupSystem, "Next track", () => Key(0xB0)),
        A("media-prev", GroupSystem, "Previous track", () => Key(0xB1)),
        A("brightness-up", GroupSystem, "Brightness up", () => ChangeBrightness(+10)),
        A("brightness-down", GroupSystem, "Brightness down", () => ChangeBrightness(-10)),
        A("screenshot-again", GroupSystem, "Take the last area again", Screenshots.ShotCapture.RepeatLast),
        A("screenshot-later", GroupSystem, "Take a screenshot in 3 seconds", Screenshots.ShotCapture.StartLater),

        // Launch
        Opener("open", "Open an app, file, folder or web address", ArgKind.Target, arg => Core.Launch.Open(arg), ShortcutChain.Open),
        Opener("run", "Run a command (no window)", ArgKind.Command, arg => RunCommand(arg)?.Dispose(), ShortcutChain.RunCommand),
        Opener("raise", "Switch to an app, or start it if it isn't running", ArgKind.App, RunOrRaise, ShortcutChain.Raise),
    }.Concat(SlotActions()).Concat(DesktopActions()).Concat(MoveToDesktopActions()).Concat(Workspaces.WorkspaceManager.ShortcutActions()).Concat(Layouts.WindowLayouts.ShortcutActions()).Concat(ShareRegion.ShareWindow.ShortcutActions()).ToList();

    /// <summary>"Switch to window 1" … "Switch to window 10": the actions behind Win+1 … Win+0.</summary>
    private static IEnumerable<ShortcutAction> SlotActions() =>
        Enumerable.Range(1, WindowSlots.Count).Select(i => A("slot-" + i, GroupWindows, "Switch to window " + i, () => WindowSlots.Focus(i)));

    /// <summary>"Switch to desktop 1" … "Switch to desktop 10": the actions behind Win+Shift+1 … Win+Shift+0.</summary>
    private static IEnumerable<ShortcutAction> DesktopActions() =>
        Enumerable.Range(1, VirtualDesktops.MaxDesktops).Select(i => A("desktop-" + i, GroupWindows, "Switch to desktop " + i, () => VirtualDesktops.GoTo(i)));

    /// <summary>"Move window to desktop 1" … "Move window to desktop 10": the actions behind Win+Shift+1 … Win+Shift+0.</summary>
    private static IEnumerable<ShortcutAction> MoveToDesktopActions() =>
        Enumerable.Range(1, VirtualDesktops.MaxDesktops).Select(i => A("movedesktop-" + i, GroupWindows, "Move window to desktop " + i, () =>
        {
            IntPtr hwnd = WindowActions.Target();
            if (hwnd == IntPtr.Zero) return;
            if (!VirtualDesktops.MoveWindowTo(hwnd, i))
                ShortcutToast.Show("Win+Shift+" + (i % 10), "Moving windows between desktops needs Windows 11 24H2 or newer");
        }));

    public static ShortcutAction Find(string id) => All.FirstOrDefault(a => a.Id == id);

    public static string ArgLabel(ArgKind k) => k switch
    {
        ArgKind.Target => "App, file, folder or web address",
        ArgKind.Command => "Command to run",
        ArgKind.App => "App to switch to (path or name, e.g. brave.exe)",
        _ => "",
    };

    /// <summary>An action's title in the chosen language, with the app or command it is for.</summary>
    internal static string Describe(string id, string arg)
    {
        var action = Find(id);
        if (action == null) return Loc.T("Unknown action");
        return action.Arg == ArgKind.None || string.IsNullOrWhiteSpace(arg) ? Loc.T(action.Title) : Loc.T(action.Title) + ": " + arg;
    }

    /// <summary>All of a shortcut, for the list in Settings: the app it is for, and every step.</summary>
    internal static string Describe(ShortcutBinding b)
    {
        string what = string.Join("  →  ", ShortcutRules.StepsOf(b).Select(s => Describe(s.Action, s.Arg)));
        return ShortcutRules.AppKey(b.App) == null ? what : Loc.F("Only in {0}: {1}", AppName(b.App), what);
    }

    /// <summary>"Brave" for "brave.exe": as the app calls itself when it is open or installed, otherwise the name of the file.</summary>
    internal static string AppName(string app)
    {
        string key = ShortcutRules.AppKey(app);
        var names = WindowTracker.Instance.Apps.Where(a => ShortcutRules.AppKey(a.ExePath) == key).Select(a => a.Name)
            .Concat(AppCatalog.Instance.Apps.Where(a => ShortcutRules.AppKey(a.ExePath) == key).Select(a => a.Name))
            .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(2).ToList();
        return names.Count == 1 ? names[0] : System.IO.Path.GetFileNameWithoutExtension(app.Trim().Trim('"'));   // two programs can share a file name
    }

    /// <summary>Shows what an action has to say, if anything, once it is done.</summary>
    private static async void Tell(string keys, Task<ActionResult> running)
    {
        try
        {
            var result = await running;
            if (result.Message != null) ShortcutToast.Show(keys, result.Message, longer: !result.Ok);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>Changing or moving to a desktop is obvious on screen (Windows shows nothing for it either): no popup.</summary>
    internal static bool IsSilent(string id) => id is "copytext" or "screenshot" /* the popup would be in the picture */ || id.StartsWith("desktop-") || id.StartsWith("movedesktop-") || id.Contains("workspace") || id.StartsWith("tile-");

    /// <summary>Runs a binding on the UI thread. Errors are swallowed: a shortcut must never crash the shell.</summary>
    public static void Run(ShortcutBinding b)
    {
        if (ShortcutRules.IsChain(b)) { ShortcutChain.Run(b); return; }
        var action = Find(b.Action);
        if (action == null) return;

        // Window actions need a window to act on. PearUI's own windows (such as Settings) never count.
        // ("Show the desktop" and "Switch to window N" do not act on the window in front, so they always run.)
        if (action.Group == GroupWindows && action.Id != "desktop" && !action.Id.StartsWith("slot-") && !action.Id.StartsWith("desktop-") && WindowActions.Target() == IntPtr.Zero)
        {
            ShortcutToast.Show(b.Keys, Loc.T("No window to act on (click the window first)"));
            return;
        }

        if (action.SaysResult) { Tell(b.Keys, action.Do(b.Arg ?? "")); return; }
        if (!IsSilent(action.Id)) ShortcutToast.Show(b.Keys, Describe(b.Action, b.Arg));
        try { action.Run(b.Arg ?? ""); } catch { }
    }

    // ---------- actions that need a little code ----------
    private static void ToggleStageManager()
    {
        bool on = !StageManager.StageManager.Instance.Enabled;
        StageManager.StageManager.Instance.SetEnabled(on);
        SettingsStore.Current.StageManager = on;
        SettingsStore.Save(raiseEvent: false);
    }

    /// <summary>Turns the desktop widgets on or off. The save raises the settings event, so App applies it like a Settings change.</summary>
    private static void ToggleWidgets()
    {
        SettingsStore.Current.WidgetsEnabled = !SettingsStore.Current.WidgetsEnabled;
        SettingsStore.Save();
    }

    private static void ChangeBrightness(int delta)
    {
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);   // the display the pointer is on
        Task.Run(() => ScreenBrightness.Set(screen, ScreenBrightness.Get(screen) + delta));
    }

    /// <summary>With /s, cmd takes off only the outer quotes added here. Without it, a command that has quotes itself loses its own first and last one.</summary>
    internal static Process RunCommand(string command) => string.IsNullOrWhiteSpace(command) ? null :
        Process.Start(new ProcessStartInfo("cmd.exe", "/s /c \"" + command + "\"") { CreateNoWindow = true, UseShellExecute = false });

    /// <summary>"Run or raise" from tiling window managers: jump to the app if it is open, otherwise start it.</summary>
    private static void RunOrRaise(string app)
    {
        if (!string.IsNullOrWhiteSpace(app) && !Raise(app)) Core.Launch.Open(app);
    }

    /// <summary>Brings an app to the front. False when it has no window.</summary>
    internal static bool Raise(string app)
    {
        var running = WindowTracker.Instance.Apps.FirstOrDefault(a => IsApp(a, app));
        if (running == null || running.Windows.Count == 0) return false;
        foreach (var w in running.Windows.Where(w => w.Minimized)) Win32.ShowWindowAsync(w.Hwnd, Win32.SW_RESTORE);
        WindowTracker.ActivateApp(running);
        return true;
    }

    internal static bool IsApp(RunningApp a, string wanted) =>
        (a.ExePath != null && string.Equals(System.IO.Path.GetFileName(a.ExePath), System.IO.Path.GetFileName(wanted.Trim().Trim('"')), StringComparison.OrdinalIgnoreCase)) ||
        string.Equals(a.Name, wanted, StringComparison.OrdinalIgnoreCase);
}
