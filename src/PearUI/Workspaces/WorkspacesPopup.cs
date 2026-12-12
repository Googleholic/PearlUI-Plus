using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.ControlCenter;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Workspaces;

/// <summary>The switcher: every workspace, then the ordinary desktops, each with the windows that are open there.</summary>
internal sealed class WorkspacesPopup : BarPopup
{
    private const int MaxIcons = 6;

    private readonly IntPtr _window = WindowTracker.Instance.ForegroundWindow;      // what "move" means: the window you were in
    private readonly RunningApp _app = WindowTracker.Instance.ForegroundApp;

    public WorkspacesPopup() : base(320)
    {
        var windows = WindowTracker.Instance.WindowsOnAllDesktops().ToLookup(w => DesktopState.Of(w.Window.Hwnd));
        var root = new StackPanel { Margin = new Thickness(8) };
        root.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text");

        foreach (var mode in WorkspaceManager.All.Where(WorkspaceManager.Engine.IsWorkspace))
        {
            var open = mode.DesktopId == Guid.Empty ? Enumerable.Empty<(RunningApp, AppWindow)>() : windows[mode.DesktopId];
            root.Children.Add(Line(WorkspaceUi.Plate(mode, 28), mode.Name, mode == WorkspaceManager.Here, open,
                bring => WorkspaceManager.Go(mode, bring), () => MenuFor(mode)));
        }

        var plain = DesktopState.All.Where(d => WorkspaceManager.Engine.OwnerOf(d) == null).ToList();
        if (plain.Count > 0 && root.Children.Count > 0) root.Children.Add(Separator());
        foreach (Guid id in plain)
        {
            string name = WindowsDesktops.NameOf(id);
            root.Children.Add(Line(WorkspaceUi.Plate(null, 28), name, id == DesktopState.Current, windows[id],
                bring => VirtualDesktops.GoTo(id, bring), () => new() { new("Make This a Workspace…", Action: () => FocusEditor.Edit(null, id, name)) }));
        }

        root.Children.Add(Separator());
        var add = new TextBlock { Text = Loc.T("New Workspace…"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        root.Children.Add(WorkspaceUi.Row(add, () => Then(() => FocusEditor.Edit(null)), 32));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 900 };
    }

    /// <summary>From a shortcut: in the middle of the display the pointer is on, near the top.</summary>
    public static void ShowAtPointer()
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        new WorkspacesPopup().ShowAt(area.Left + area.Width / 2, area.Top + area.Height / 6, centered: true);
    }

    private static Border Separator()
    {
        var line = new Border { Height = 1, Margin = new Thickness(8, 6, 8, 6) };
        line.SetResourceReference(Border.BackgroundProperty, "Brush.Separator");
        return line;
    }

    private void Then(Action run)
    {
        CloseMenu();
        Dispatcher.BeginInvoke(run);      // after the popup is gone, so the keyboard goes where the action puts it
    }

    /// <summary>For going to another desktop: closing must not give the keyboard back to a window on this one (see <see cref="VirtualDesktops.LetGo"/>).</summary>
    private void Leave(Action go)
    {
        VirtualDesktops.LetGo();
        Then(go);
    }

    private Border Line(Border plate, string name, bool current, IEnumerable<(RunningApp App, AppWindow Window)> windows, Action<IntPtr> go, Func<List<GlassMenu.Entry>> menu)
    {
        var line = new DockPanel();
        DockPanel.SetDock(plate, Side.Left);
        line.Children.Add(plate);

        var more = WorkspaceUi.Mark("", null, () => OpenMenu(menu));
        more.Visibility = Visibility.Hidden;
        DockPanel.SetDock(more, Side.Right);
        line.Children.Add(more);

        var open = windows.ToList();
        var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
        foreach (var (app, window) in open.Take(open.Count > MaxIcons ? MaxIcons - 1 : MaxIcons))
        {
            var icon = new Image { Width = 18, Height = 18, Margin = new Thickness(2.5, 0, 2.5, 0), ToolTip = window.Title };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            string source = app.IconSource;
            ShellIcons.LoadInto(icon, source == null ? null : AppCatalog.Instance.IconFor(source), 64);
            IntPtr hwnd = window.Hwnd;
            icon.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (current) Then(() => Win32.ActivateWindow(hwnd)); else Leave(() => go(hwnd)); };
            icons.Children.Add(icon);
        }
        if (open.Count > MaxIcons)
        {
            var rest = new TextBlock
            {
                Text = "+" + (open.Count - MaxIcons + 1), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0),
                ToolTip = string.Join("\n", open.Skip(MaxIcons - 1).Select(w => w.Window.Title)),
            };
            rest.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
            icons.Children.Add(rest);
        }
        DockPanel.SetDock(icons, Side.Right);
        line.Children.Add(icons);
        line.Children.Add(new TextBlock
        {
            Text = name, FontSize = 13, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0),
        });

        var row = WorkspaceUi.Row(line, () => Leave(() => go(IntPtr.Zero)));
        if (current)
        {
            // The one you are in keeps its background, also after the pointer has passed over it.
            row.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
            row.MouseLeave += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        }
        row.MouseEnter += (_, _) => more.Visibility = Visibility.Visible;
        row.MouseLeave += (_, _) => more.Visibility = Visibility.Hidden;
        row.MouseRightButtonUp += (_, e) => { e.Handled = true; OpenMenu(menu); };
        return row;
    }

    private void OpenMenu(Func<List<GlassMenu.Entry>> menu)
    {
        var at = Forms.Cursor.Position;
        Then(() => new GlassMenu(menu()).ShowAt(at.X, at.Y));
    }

    private List<GlassMenu.Entry> MenuFor(FocusMode mode)
    {
        var list = new List<GlassMenu.Entry>();
        if (_window != IntPtr.Zero && _app != null)
        {
            list.Add(new(Loc.F("Move {0} Here", _app.Name), Action: () => WorkspaceManager.MoveWindow(_window, mode)));
            var always = mode.Always.Where(t => WindowTracker.Matches(WorkspaceManager.PinFor(t), _app)).ToList();
            string target = WorkspaceManager.TargetOf(_app);
            if (target != null || always.Count > 0)
                list.Add(new(Loc.F("Always Open {0} Here", _app.Name), Checked: always.Count > 0, Action: () =>
                {
                    if (always.Count > 0) mode.Always.RemoveAll(always.Contains);
                    else
                    {
                        foreach (var other in WorkspaceManager.All) other.Always.Remove(target);    // one app, one home
                        mode.Always.Add(target);
                    }
                    WorkspaceManager.Engine.Edited(mode, mode.Name);
                }));
            list.Add(null);
        }
        list.Add(new("Edit…", Action: () => FocusEditor.Edit(mode)));
        return list;
    }
}
