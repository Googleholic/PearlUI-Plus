using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Launcher;
using PearUI.Native;
using PearUI.Shell;
using Side = System.Windows.Controls.Dock;

namespace PearUI.ControlCenter;

/// <summary>A way of working: what to silence and which apps to have open.</summary>
public class FocusMode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Silence { get; set; } = true;
    /// <summary>Apps to open, as in the Dock (<see cref="AppEntry.Target"/>).</summary>
    public List<string> Apps { get; set; } = new();
}

/// <summary>The Focus tile's menu: Do Not Disturb, and the modes the user made.</summary>
internal static class FocusModes
{
    private static AppSettings S => SettingsStore.Current;

    /// <summary>The mode that is on. One that silences ends when notifications are turned back on, wherever that was done.</summary>
    public static FocusMode Active
    {
        get
        {
            var m = S.FocusModes?.FirstOrDefault(x => x.Id == S.ActiveFocus);
            return m != null && (!m.Silence || SystemStatus.GetDoNotDisturb()) ? m : null;
        }
    }

    public static bool IsOn => Active != null || SystemStatus.GetDoNotDisturb();
    public static string Label => Active?.Name ?? (SystemStatus.GetDoNotDisturb() ? Loc.T("Do Not Disturb") : Loc.T("Off"));

    /// <summary>Two to start with; once, so deleting them is for good.</summary>
    private static void Seed()
    {
        if (S.FocusModesSeeded || AppCatalog.Instance.Apps.Count == 0) return;
        S.FocusModesSeeded = true;
        S.FocusModes ??= new();
        if (S.FocusModes.Count == 0)
        {
            var editor = AppCatalog.Instance.Apps.FirstOrDefault(a => a.Name.Equals("DaVinci Resolve", StringComparison.OrdinalIgnoreCase));
            S.FocusModes.Add(new FocusMode { Name = "Editing", Apps = editor == null ? new() : new() { editor.Target } });
            S.FocusModes.Add(new FocusMode { Name = "Client Work", Silence = false });
        }
        SettingsStore.Save(raiseEvent: false);
    }

    public static void ShowMenu(int x, int y)
    {
        Seed();
        var active = Active;
        bool quiet = SystemStatus.GetDoNotDisturb();
        var list = new List<GlassMenu.Entry>
        {
            new("Do Not Disturb", Icons: "", Checked: quiet && active == null, Action: () =>
            {
                if (active != null) { Off(); SystemStatus.SetDoNotDisturb(true); }
                else SystemStatus.SetDoNotDisturb(!quiet);
            }),
            null,
        };
        foreach (var mode in S.FocusModes ?? new())
            list.Add(new(mode.Name, Checked: mode == active, Gesture: Describe(mode), Action: () => { if (mode == active) Off(); else On(mode); }));
        if (S.FocusModes?.Count > 0)
        {
            list.Add(null);
            list.Add(new("Edit Focus", Sub: () => S.FocusModes.Select(m => new GlassMenu.Entry(m.Name, Action: () => FocusEditor.Edit(m))).ToList()));
        }
        list.Add(new("New Focus…", Action: () => FocusEditor.Edit(null)));
        new GlassMenu(list).ShowAt(x, y);
    }

    private static string Describe(FocusMode m)
    {
        if (m.Apps.Count == 0) return m.Silence ? null : "Set Up…";
        return m.Apps.Count == 1 ? AppCatalog.Instance.Apps.FirstOrDefault(a => a.Target == m.Apps[0])?.Name ?? "1 app" : m.Apps.Count + " apps";
    }

    public static void On(FocusMode mode)
    {
        if (!mode.Silence && mode.Apps.Count == 0) { FocusEditor.Edit(mode); return; }   // it would do nothing yet
        bool quiet = SystemStatus.GetDoNotDisturb();
        if (Active == null) S.QuietBeforeFocus = quiet;
        if (mode.Silence && !quiet) SystemStatus.SetDoNotDisturb(true);
        else if (!mode.Silence && quiet && !S.QuietBeforeFocus) SystemStatus.SetDoNotDisturb(false);   // from a mode that silenced
        S.ActiveFocus = mode.Id;
        SettingsStore.Save(raiseEvent: false);

        foreach (string target in mode.Apps)
        {
            var app = AppCatalog.Instance.Apps.FirstOrDefault(a => a.Target == target);
            var pin = new PinnedApp { Name = app?.Name ?? "", Target = target, ExePath = app?.ExePath };
            if (!WindowTracker.Instance.Apps.Any(r => WindowTracker.Matches(pin, r))) Launch.Open(target);
        }
        ShortcutToast.Show(Loc.T("Focus"), mode.Name);
    }

    /// <summary>Ends the mode. The apps stay open; notifications go back to what they were.</summary>
    public static void Off()
    {
        var mode = Active;
        S.ActiveFocus = null;
        SettingsStore.Save(raiseEvent: false);
        if (mode is { Silence: true } && !S.QuietBeforeFocus) SystemStatus.SetDoNotDisturb(false);
    }
}

/// <summary>A small glass window to make or change a focus mode.</summary>
internal sealed class FocusEditor : OverlayWindow
{
    private static FocusEditor _open;

    private readonly FocusMode _mode;
    private readonly bool _new;
    private readonly List<string> _apps;
    private readonly TextBox _name, _find;
    private readonly CheckBox _silence;
    private readonly StackPanel _chosen = new(), _found = new();

    /// <param name="mode">null: a new one.</param>
    public static void Edit(FocusMode mode)
    {
        _open?.Close();
        var w = _open = new FocusEditor(mode);
        var b = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Show();
        w.UpdateLayout();
        double s = w.DpiScale;
        Win32.SetWindowPos(w.Handle, Win32.HWND_TOPMOST, b.Left + (b.Width - (int)(w.ActualWidth * s)) / 2, b.Top + (int)(b.Height * 0.2), 0, 0, Win32.SWP_NOSIZE);
        w.Activate();
        Win32.ActivateWindow(w.Handle);
        (w._new ? w._name : w._find).Focus();
    }

    private FocusEditor(FocusMode mode) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        _new = mode == null;
        _mode = mode ?? new FocusMode();
        _apps = _mode.Apps.ToList();
        Title = "PearUI Focus";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        panel.Children.Add(new TextBlock { Text = Loc.T(_new ? "New Focus" : "Edit Focus"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
        _name = Field(panel, "Name", _mode.Name);

        _silence = new CheckBox { IsChecked = _mode.Silence };
        if (Application.Current.TryFindResource("Switch") is Style sw) _silence.Style = sw;
        var silenceLine = new DockPanel { Margin = new Thickness(2, 14, 2, 14) };
        DockPanel.SetDock(_silence, Side.Right);
        silenceLine.Children.Add(_silence);
        silenceLine.Children.Add(new TextBlock { Text = Loc.T("Silence notifications"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(silenceLine);

        panel.Children.Add(new TextBlock { Text = Loc.T("Open these apps"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(2, 0, 0, 6) });
        panel.Children.Add(new ScrollViewer { Content = _chosen, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _find = Field(panel, "Add an app", "");
        panel.Children.Add(_found);
        _find.TextChanged += (_, _) => ShowFound();

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        Button B(string text, string style, Side side, Action click)
        {
            var b = new Button { Content = Loc.T(text), Style = (Style)Application.Current.FindResource(style), Margin = new Thickness(side == Side.Right ? 8 : 0, 0, side == Side.Left ? 8 : 0, 0) };
            b.Click += (_, _) => click();
            DockPanel.SetDock(b, side);
            buttons.Children.Add(b);
            return b;
        }
        B("Save", "AccentButton", Side.Right, Save);
        B("Cancel", "FlatButton", Side.Right, Close);
        if (!_new) B("Delete", "FlatButton", Side.Left, Delete);
        B("Add Open Apps", "FlatButton", Side.Left, AddOpenApps).ToolTip = Loc.T("Adds every app that has a window open now");
        panel.Children.Add(buttons);
        Content = panel;
        ShowChosen();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_find.IsKeyboardFocused && _find.Text.Trim().Length > 0) { if (Matches().FirstOrDefault() is { } first) Add(first.Target); }
                else Save();
            }
        };
        Closed += (_, _) => { if (_open == this) _open = null; };
    }

    private static TextBox Field(Panel panel, string hint, string text)
    {
        var box = new TextBox { Text = text, FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(ForegroundProperty, "Brush.Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
        var placeholder = new TextBlock { Text = Loc.T(hint), FontSize = 14, Opacity = 0.45, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        void Look() => placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Look();
        Look();
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(placeholder);
        var plate = new Border { Child = grid, Height = 34, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 2, 0, 2) };
        plate.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        panel.Children.Add(plate);
        return box;
    }

    /// <summary>A row with an app's icon and name, and a symbol at the end. A click anywhere on it does the one thing it is for.</summary>
    private static Border AppRow(string target, string glyph, Action click)
    {
        var app = AppCatalog.Instance.Apps.FirstOrDefault(a => a.Target == target);
        var icon = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        ShellIcons.LoadInto(icon, app?.IconSource ?? target, 64);
        var mark = new TextBlock { Text = glyph, FontSize = 11, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        mark.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        DockPanel.SetDock(mark, Side.Right);
        DockPanel.SetDock(icon, Side.Left);
        var line = new DockPanel();
        line.Children.Add(mark);
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = app?.Name ?? target, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new Border { Child = line, Padding = new Thickness(8, 5, 10, 5), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => click();
        return row;
    }

    private void ShowChosen()
    {
        _chosen.Children.Clear();
        foreach (string target in _apps)
            _chosen.Children.Add(AppRow(target, "", () => { _apps.Remove(target); ShowChosen(); }));
    }

    private IEnumerable<AppEntry> Matches()
    {
        string q = _find.Text.Trim();
        return q.Length == 0 ? Array.Empty<AppEntry>() : AppCatalog.Instance.Apps.Where(a => !_apps.Contains(a.Target))
            .Select(a => (a, s: SearchProviders.Score(a.Name, q))).Where(t => t.s > 0).OrderByDescending(t => t.s).ThenBy(t => t.a.Name).Take(4).Select(t => t.a);
    }

    private void ShowFound()
    {
        _found.Children.Clear();
        foreach (var app in Matches()) _found.Children.Add(AppRow(app.Target, "", () => Add(app.Target)));
    }

    private void Add(string target)
    {
        if (!_apps.Contains(target)) _apps.Add(target);
        _find.Text = "";
        _find.Focus();
        ShowChosen();
    }

    private void AddOpenApps()
    {
        foreach (var run in WindowTracker.Instance.Apps)
        {
            var app = (run.Aumid == null ? null : AppCatalog.Instance.FindByAumid(run.Aumid)) ?? (run.ExePath == null ? null : AppCatalog.Instance.FindByExe(run.ExePath));
            if (app != null && !_apps.Contains(app.Target)) _apps.Add(app.Target);
        }
        ShowChosen();
    }

    private void Save()
    {
        string name = _name.Text.Trim();
        if (name.Length == 0) { _name.Focus(); return; }
        _mode.Name = name;
        _mode.Silence = _silence.IsChecked == true;
        _mode.Apps = _apps;
        var all = SettingsStore.Current.FocusModes ??= new();
        if (!all.Contains(_mode)) all.Add(_mode);
        SettingsStore.Save(raiseEvent: false);
        Close();
    }

    private void Delete()
    {
        if (FocusModes.Active == _mode) FocusModes.Off();
        SettingsStore.Current.FocusModes?.Remove(_mode);
        SettingsStore.Save(raiseEvent: false);
        Close();
    }
}
