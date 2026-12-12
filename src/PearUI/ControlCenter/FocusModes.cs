using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Launcher;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Workspaces;
using Side = System.Windows.Controls.Dock;

namespace PearUI.ControlCenter;

/// <summary>The Focus tile's menu: Do Not Disturb, and the modes the user made.</summary>
internal static class FocusModes
{
    private static AppSettings S => SettingsStore.Current;

    /// <summary>The mode that is on. One that silences ends when notifications are turned back on, wherever that was done.</summary>
    public static FocusMode Active => WorkspaceManager.Engine.Active;

    public static bool IsOn => Active != null || SystemStatus.GetDoNotDisturb();
    public static string Label => Active?.Name ?? (SystemStatus.GetDoNotDisturb() ? Loc.T("Do Not Disturb") : Loc.T("Off"));

    /// <summary>Two to start with; once, so deleting them is for good.</summary>
    internal static void Seed()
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
        WorkspaceLook.Upgrade(S.FocusModes);
        SettingsStore.Save(raiseEvent: false);
        Shortcuts.Reload();      // Win+Alt+1 and 2 exist now
    }

    public static void ShowMenu(int x, int y)
    {
        Seed();
        var active = Active;
        var here = WorkspaceManager.Here ?? active;
        bool quiet = SystemStatus.GetDoNotDisturb();
        var list = new List<GlassMenu.Entry>
        {
            new("Do Not Disturb", Icons: "", Checked: quiet && active == null, Action: () => WorkspaceManager.SetQuiet(active != null || !quiet)),
            null,
        };
        foreach (var mode in S.FocusModes ?? new())
            list.Add(new(mode.Name, Checked: mode == here, Icons: mode.Glyph, Action: () => WorkspaceManager.Toggle(mode)));
        if (S.FocusModes?.Count > 0)
        {
            list.Add(null);
            list.Add(new("Edit", Sub: () => S.FocusModes.Select(m => new GlassMenu.Entry(m.Name, Action: () => FocusEditor.Edit(m))).ToList()));
        }
        list.Add(new("New Workspace…", Action: () => FocusEditor.Edit(null)));
        new GlassMenu(list).ShowAt(x, y);
    }
}

/// <summary>A small glass window to make or change a focus mode, which is also a workspace.</summary>
internal sealed class FocusEditor : OverlayWindow
{
    private static FocusEditor _open;

    private readonly FocusMode _mode;
    private readonly bool _new;
    private readonly List<string> _apps, _always;
    private readonly TextBox _name, _find;
    private readonly CheckBox _silence, _pins;
    private readonly StackPanel _chosen = new(), _found = new(), _desktopOnly = new();
    private readonly ComboBox _desktop;
    private readonly ContentControl _plate = new() { Focusable = false, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Border _picture = new() { Width = 64, Height = 28, CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand }, _clearPicture;
    private string _glyph, _color, _wallpaper;

    /// <param name="mode">null: a new one.</param>
    /// <param name="desktop">For a new one: the desktop that becomes it, and its name.</param>
    public static void Edit(FocusMode mode, Guid desktop = default, string name = null)
    {
        _open?.Close();
        var w = _open = new FocusEditor(mode, desktop, name);
        var b = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Show();
        w.UpdateLayout();
        double s = w.DpiScale;
        Win32.SetWindowPos(w.Handle, Win32.HWND_TOPMOST, b.Left + (b.Width - (int)(w.ActualWidth * s)) / 2, b.Top + (int)(b.Height * 0.15), 0, 0, Win32.SWP_NOSIZE);
        w.Activate();
        Win32.ActivateWindow(w.Handle);
        (w._new ? w._name : w._find).Focus();
    }

    private FocusEditor(FocusMode mode, Guid desktop, string name) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        _new = mode == null;
        _mode = mode ?? new FocusMode { Name = name ?? "", DesktopId = desktop, Silence = false };
        _apps = _mode.Apps.ToList();
        _always = _mode.Always.ToList();
        var look = WorkspaceLook.For(_mode.Name, WorkspaceManager.All.Count);
        _glyph = _mode.Glyph ?? look.Glyph;
        _color = _mode.Color ?? look.Color;
        _wallpaper = _mode.Wallpaper;
        bool workspaces = SettingsStore.Current.WorkspacesEnabled;
        Title = "PearUI Workspace";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };

        // The icon, which opens the choice of icons, and the name.
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(_plate, Side.Left);
        top.Children.Add(_plate);
        var nameHost = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _name = Field(nameHost, "Name", _mode.Name);
        top.Children.Add(nameHost);
        panel.Children.Add(top);
        var looks = LookPicker();
        looks.Visibility = Visibility.Collapsed;
        panel.Children.Add(looks);
        _plate.ToolTip = Loc.T("Icon and colour");
        _plate.MouseLeftButtonUp += (_, _) => looks.Visibility = looks.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        ShowLook();

        _desktop = DesktopBox();
        if (workspaces) panel.Children.Add(Setting("Desktop", _desktop));

        _picture.MouseLeftButtonUp += (_, _) => ChoosePicture();
        _clearPicture = WorkspaceUi.Mark("", Loc.T("The desktop's own wallpaper"), () => { _wallpaper = null; ShowPicture(); });
        var picture = new StackPanel { Orientation = Orientation.Horizontal };
        picture.Children.Add(_clearPicture);
        picture.Children.Add(_picture);
        _desktopOnly.Children.Add(Setting("Wallpaper", picture));
        _pins = Switch(_mode.OwnPins);
        _desktopOnly.Children.Add(Setting("Its own apps in the Dock", _pins));
        if (workspaces) panel.Children.Add(_desktopOnly);
        ShowPicture();

        _silence = Switch(_mode.Silence);
        panel.Children.Add(Setting("Silence notifications", _silence));

        panel.Children.Add(new ScrollViewer { Content = _chosen, MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 2) });
        _find = Field(panel, "Add an app to open", "");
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
        if (!_new) B("Delete", "FlatButton", Side.Left, Delete).ToolTip = Loc.T("Its desktop and windows stay");
        B("Add Open Apps", "FlatButton", Side.Left, AddOpenApps).ToolTip = Loc.T("Adds every app that has a window open now");
        panel.Children.Add(buttons);
        Content = panel;
        _desktop.SelectionChanged += (_, _) => ShowDesktopOnly();
        ShowDesktopOnly();

        PreviewKeyDown += (_, e) =>
        {
            if (_desktop.IsDropDownOpen) return;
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

    // ---------------------------------------------------------------- the settings above the apps
    private static FrameworkElement Setting(string text, FrameworkElement control)
    {
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Side.Right);
        var line = new DockPanel { Height = 38, Margin = new Thickness(2, 0, 2, 0) };
        line.Children.Add(control);
        line.Children.Add(new TextBlock { Text = Loc.T(text), VerticalAlignment = VerticalAlignment.Center });
        return line;
    }

    private static CheckBox Switch(bool on)
    {
        var box = new CheckBox { IsChecked = on };
        if (Application.Current.TryFindResource("Switch") is Style style) box.Style = style;
        return box;
    }

    /// <summary>Own = false: no desktop of its own, only a focus mode.</summary>
    private sealed record DesktopChoice(string Name, Guid Id, bool Own) { public override string ToString() => Name; }

    private ComboBox DesktopBox()
    {
        var choices = new List<DesktopChoice>();
        bool has = DesktopState.All.Contains(_mode.DesktopId);
        if (!has) choices.Add(new(Loc.T("A new one"), Guid.Empty, true));
        foreach (Guid id in DesktopState.All)
            if (WorkspaceManager.Engine.OwnerOf(id) is var owner && (owner == null || owner == _mode)) choices.Add(new(WindowsDesktops.NameOf(id), id, true));
        choices.Add(new(Loc.T("Whichever I am on"), Guid.Empty, false));
        return new ComboBox
        {
            Style = (Style)Application.Current.FindResource("MacCombo"), MinWidth = 170, ItemsSource = choices,
            SelectedItem = !_mode.OwnDesktop ? choices[^1] : choices.First(c => has ? c.Id == _mode.DesktopId : c.Own),
        };
    }

    private bool OwnDesktop => _desktop.SelectedItem is DesktopChoice { Own: true };

    private void ShowDesktopOnly()
    {
        _desktopOnly.Visibility = OwnDesktop ? Visibility.Visible : Visibility.Collapsed;
        ShowChosen();
    }

    private void ShowLook() => _plate.Content = WorkspaceUi.Plate(_glyph, _color, 38);

    private FrameworkElement LookPicker()
    {
        var all = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var glyphs = new System.Windows.Controls.Primitives.UniformGrid { Columns = 8 };
        foreach (string g in WorkspaceLook.Glyphs)
        {
            var cell = new Border { Child = new GlassIcon { Text = g, Size = 19 }, Width = 36, Height = 36, CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            cell.MouseEnter += (_, _) => cell.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
            cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
            cell.MouseLeftButtonUp += (_, _) => { _glyph = g; ShowLook(); };
            glyphs.Children.Add(cell);
        }
        var colors = new System.Windows.Controls.Primitives.UniformGrid { Columns = WorkspaceLook.Colors.Length, Margin = new Thickness(0, 6, 0, 0) };
        foreach (string c in WorkspaceLook.Colors)
        {
            var dot = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = WorkspaceUi.Paint(c), Cursor = Cursors.Hand };
            dot.MouseLeftButtonUp += (_, _) => { _color = c; ShowLook(); };
            colors.Children.Add(dot);
        }
        all.Children.Add(glyphs);
        all.Children.Add(colors);
        return all;
    }

    private void ChoosePicture()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("Choose a wallpaper"), Filter = Loc.T("Pictures") + "|*.jpg;*.jpeg;*.png;*.bmp", CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        _wallpaper = dlg.FileName;
        ShowPicture();
    }

    private async void ShowPicture()
    {
        string file = _wallpaper;
        _clearPicture.Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
        _picture.ToolTip = file;
        _picture.Child = file != null ? null : new TextBlock { Text = Loc.T("Choose…"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _picture.SetResourceReference(Border.BackgroundProperty, "Brush.Field");
        if (file == null) return;
        var image = await Task.Run(() => DesktopWallpaper.LoadFile(file, 160));     // a 4K picture takes a moment to read
        if (image != null && file == _wallpaper) _picture.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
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

    // ---------------------------------------------------------------- the apps
    /// <summary>A row with an app's icon and name, and what can be done with it at the end.</summary>
    private static Border AppRow(string target, Action click, params UIElement[] marks)
    {
        var app = AppCatalog.Instance.Apps.FirstOrDefault(a => a.Target == target);
        var icon = new Image { Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        ShellIcons.LoadInto(icon, app?.IconSource ?? target, 64);
        var end = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var m in marks) end.Children.Add(m);
        DockPanel.SetDock(end, Side.Right);
        DockPanel.SetDock(icon, Side.Left);
        var line = new DockPanel();
        line.Children.Add(end);
        line.Children.Add(icon);
        line.Children.Add(new TextBlock { Text = app?.Name ?? target, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var row = new Border { Child = line, Padding = new Thickness(8, 3, 4, 3), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        if (click != null)
        {
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) => click();
        }
        return row;
    }

    private void ShowChosen()
    {
        _chosen.Children.Clear();
        bool own = OwnDesktop && SettingsStore.Current.WorkspacesEnabled;
        foreach (string target in (own ? _apps.Union(_always) : _apps).ToList())
        {
            bool opens = _apps.Contains(target), stays = _always.Contains(target);
            void Flip(List<string> list) { if (!list.Remove(target)) list.Add(target); ShowChosen(); }
            var remove = WorkspaceUi.Mark("", Loc.T("Remove"), () => { _apps.Remove(target); if (own) _always.Remove(target); ShowChosen(); });
            _chosen.Children.Add(!own ? AppRow(target, null, remove) : AppRow(target, null,
                WorkspaceUi.Mark("", Loc.T(opens ? "Opens with the workspace" : "Open with the workspace"), () => Flip(_apps), opens ? 1 : 0.3),
                WorkspaceUi.Mark(stays ? "" : "", Loc.T(stays ? "Its new windows always open here" : "Always open its windows here"), () => Flip(_always), stays ? 1 : 0.3),
                remove));
        }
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
        foreach (var app in Matches()) _found.Children.Add(AppRow(app.Target, () => Add(app.Target), WorkspaceUi.Mark("", null, () => Add(app.Target))));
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
            if (WorkspaceManager.TargetOf(run) is { } target && !_apps.Contains(target)) _apps.Add(target);
        ShowChosen();
    }

    private void Save()
    {
        string name = _name.Text.Trim(), old = _new ? null : _mode.Name;
        if (name.Length == 0) { _name.Focus(); return; }
        // An app always opens in one workspace: the last one that asks for it.
        foreach (var other in WorkspaceManager.All) if (other != _mode) other.Always.RemoveAll(_always.Contains);
        _mode.Name = name;
        _mode.Silence = _silence.IsChecked == true;
        _mode.Apps = _apps;
        _mode.Always = _always;
        _mode.Glyph = _glyph;
        _mode.Color = _color;
        _mode.Wallpaper = _wallpaper;
        if (SettingsStore.Current.WorkspacesEnabled && _desktop.SelectedItem is DesktopChoice desktop)
        {
            _mode.OwnDesktop = desktop.Own;
            if (desktop.Own) _mode.DesktopId = desktop.Id;
            _mode.OwnPins = _pins.IsChecked == true;
            // Starts as a copy of the Dock, to take things out of and add to.
            if (_mode.OwnPins && _mode.Pins.Count == 0)
                _mode.Pins = (SettingsStore.Current.PinnedApps ?? new()).Select(p => new PinnedApp { Name = p.Name, Target = p.Target, ExePath = p.ExePath }).ToList();
        }
        if (!WorkspaceManager.All.Contains(_mode)) WorkspaceManager.All.Add(_mode);
        Close();
        WorkspaceManager.Engine.Edited(_mode, old);
    }

    private void Delete()
    {
        Close();
        WorkspaceManager.Engine.Remove(_mode);
    }
}
