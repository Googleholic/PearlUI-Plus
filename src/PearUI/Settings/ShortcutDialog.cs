using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Settings;

/// <summary>Adds or edits one keyboard shortcut: record the keys, pick what they do and in which app, and give each action its program or command.</summary>
internal sealed class ShortcutDialog : Window
{
    private readonly TextBox _keys = new() { IsReadOnly = true, Padding = new Thickness(9, 6, 9, 6), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, Text = "" };
    private readonly Button _record = new() { Content = "Record", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
    private readonly ComboBox _app = Combo();
    private readonly List<string> _apps = new() { null };   // the programs in the list, in its order; the first is every app
    private readonly StepEditor _first = new(removable: false);
    private readonly StackPanel _then = new();
    private readonly Button _add = new() { Content = "Add a step", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x44, 0x3A)), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly IEnumerable<ShortcutBinding> _others;
    private bool _recording;

    public ShortcutBinding Result { get; private set; }

    public ShortcutDialog(ShortcutBinding existing, IEnumerable<ShortcutBinding> others)
    {
        _others = others;
        Title = existing == null ? "New Shortcut" : "Edit Shortcut";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.SetResourceReference(BackgroundProperty, "Brush.Window");
        this.SetResourceReference(ForegroundProperty, "Brush.Text");
        Shell.PearLogo.ApplyWindowIcon(this);

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };

        // keys
        panel.Children.Add(new TextBlock { Text = "Keys", Margin = new Thickness(0, 0, 0, 4) });
        var keysRow = new Grid();
        keysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        keysRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_record, 1);
        keysRow.Children.Add(Field(_keys));
        keysRow.Children.Add(_record);
        panel.Children.Add(keysRow);
        panel.Children.Add(new TextBlock { Text = "Press Record, then the keys you want. Esc cancels.", FontSize = 11.5, Opacity = 0.6, Margin = new Thickness(0, 4, 0, 0) });

        // app
        panel.Children.Add(new TextBlock { Text = "Works in", Margin = new Thickness(0, 14, 0, 4) });
        var browseApp = new Button { Content = "Browse…", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
        panel.Children.Add(StepEditor.Row(_app, browseApp));
        FillApps(existing?.App);

        // actions
        panel.Children.Add(new TextBlock { Text = "Does this", Margin = new Thickness(0, 14, 0, 4) });
        var steps = new StackPanel();
        steps.Children.Add(_first);
        steps.Children.Add(_then);
        panel.Children.Add(new ScrollViewer { Content = steps, MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(_add);
        panel.Children.Add(new TextBlock { Text = "Steps run one after the other and stop at the first one that fails. A step that opens an app waits for its window before the next one places it.", FontSize = 11.5, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        panel.Children.Add(_error);

        // buttons
        var ok = new Button { Content = "Save", IsDefault = true, Padding = new Thickness(22, 7, 22, 7), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(18, 7, 18, 7) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;

        foreach (var b in new[] { _record, browseApp, _add, ok, cancel })
            if (TryFindResource("FlatButton") is Style flat) b.Style = flat;

        if (existing != null)
        {
            _keys.Text = existing.Keys;
            _first.Set(existing.Action, existing.Arg);
            foreach (var step in ShortcutRules.StepsOf(existing).Skip(1)) AddStep(step);
        }
        UpdateAdd();

        _record.Click += (_, _) => StartRecording();
        browseApp.Click += (_, _) => BrowseApp();
        _add.Click += (_, _) => { AddStep(null); UpdateAdd(); };
        ok.Click += (_, _) => Save();
        SourceInitialized += (_, _) => Backdrop.SetDarkFrame(new WindowInteropHelper(this).Handle, ThemeManager.IsDark);
        Closed += (_, _) => StopRecording();
        Deactivated += (_, _) => StopRecording();
    }

    // ---------- the look ----------
    private static ComboBox Combo()
    {
        var c = new ComboBox { VerticalAlignment = VerticalAlignment.Center };
        c.SetResourceReference(StyleProperty, "MacCombo");
        return c;
    }

    private static Border Field(TextBox box)
    {
        box.BorderThickness = new Thickness(0);
        box.Background = Brushes.Transparent;
        box.SetResourceReference(ForegroundProperty, "Brush.Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
        var field = new Border { CornerRadius = new CornerRadius(9), Child = box, VerticalAlignment = VerticalAlignment.Center };
        field.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        return field;
    }

    // ---------- the app ----------
    private void FillApps(string chosen)
    {
        _app.Items.Add(Loc.T("Every app"));
        string own = ShortcutRules.AppKey(Environment.ProcessPath);
        var open = WindowTracker.Instance.Apps.Where(a => a.ExePath != null).Select(a => ShortcutRules.AppKey(a.ExePath)).Where(k => k != own).Distinct();
        foreach (var (key, name) in open.Select(k => (k, ShortcutActions.AppName(k))).OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase)) AddApp(key, name);
        ChooseApp(chosen);
    }

    private void AddApp(string key, string name)
    {
        _apps.Add(key);
        _app.Items.Add(Loc.F("Only in {0}", name) + "  ·  " + key);
    }

    private void ChooseApp(string app)
    {
        string key = ShortcutRules.AppKey(app);
        if (!_apps.Contains(key)) AddApp(key, ShortcutActions.AppName(app));   // not open now
        _app.SelectedIndex = _apps.IndexOf(key);
    }

    private async void BrowseApp()
    {
        if (await Pick.File(Loc.T("Choose a program"), Loc.T("Programs") + "|*.exe") is { } file) ChooseApp(file);
    }

    // ---------- the steps ----------
    private void AddStep(ShortcutStep step)
    {
        var editor = new StepEditor(removable: true) { Margin = new Thickness(0, 10, 0, 0) };
        if (step != null) editor.Set(step.Action, step.Arg);
        editor.Removed += () => { _then.Children.Remove(editor); UpdateAdd(); };
        _then.Children.Add(editor);
        if (IsLoaded) { Loc.TranslateTree(editor); editor.BringIntoView(); }
    }

    private void UpdateAdd() => _add.IsEnabled = _then.Children.Count + 1 < ShortcutRules.MostSteps;

    /// <summary>One thing the shortcut does: the action, and the program or command it needs.</summary>
    private sealed class StepEditor : StackPanel
    {
        private readonly ComboBox _action = Combo();
        private readonly TextBlock _argLabel = new() { Margin = new Thickness(0, 8, 0, 4) };
        private readonly TextBox _arg = new() { Padding = new Thickness(9, 6, 9, 6) };
        private readonly Button _browse = new() { Content = "Browse…", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
        private readonly Grid _argRow;

        public event Action Removed;

        public StepEditor(bool removable)
        {
            foreach (var a in ShortcutActions.All) _action.Items.Add($"{Loc.T(a.Group)}  ·  {Loc.T(a.Title)}");
            if (removable)
            {
                var remove = new Button { Content = "Remove", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0) };
                remove.SetResourceReference(StyleProperty, "FlatButton");
                remove.Click += (_, _) => Removed?.Invoke();
                Children.Add(new TextBlock { Text = "Then", Margin = new Thickness(0, 0, 0, 4) });
                Children.Add(Row(_action, remove));
            }
            else Children.Add(_action);
            _browse.SetResourceReference(StyleProperty, "FlatButton");
            _argRow = Row(Field(_arg), _browse);
            Children.Add(_argLabel);
            Children.Add(_argRow);
            _action.SelectionChanged += (_, _) => UpdateArgRow();
            _browse.Click += (_, _) => Browse();
            _action.SelectedIndex = 0;
        }

        public static Grid Row(UIElement wide, UIElement button)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(button, 1);
            row.Children.Add(wide);
            row.Children.Add(button);
            return row;
        }

        public void Set(string action, string arg)
        {
            _action.SelectedIndex = Math.Max(0, IndexOf(action));
            _arg.Text = arg ?? "";
        }

        private ShortcutAction Selected => _action.SelectedIndex >= 0 ? ShortcutActions.All[_action.SelectedIndex] : null;

        public ShortcutStep Step => new() { Action = Selected.Id, Arg = Selected.Arg == ArgKind.None ? "" : _arg.Text.Trim() };

        /// <summary>What is missing, or null.</summary>
        public string Problem =>
            Selected == null ? "Choose what the shortcut should do."
            : Selected.Arg != ArgKind.None && string.IsNullOrWhiteSpace(_arg.Text) ? ShortcutActions.ArgLabel(Selected.Arg) + " is needed." : null;

        private static int IndexOf(string id)
        {
            for (int i = 0; i < ShortcutActions.All.Count; i++) if (ShortcutActions.All[i].Id == id) return i;
            return -1;
        }

        private void UpdateArgRow()
        {
            var kind = Selected?.Arg ?? ArgKind.None;
            var show = kind == ArgKind.None ? Visibility.Collapsed : Visibility.Visible;
            _argLabel.Visibility = show;
            _argRow.Visibility = show;
            _argLabel.Text = Loc.T(ShortcutActions.ArgLabel(kind));
            _browse.Visibility = kind == ArgKind.Command ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Browse()
        {
            if (await Pick.File("Choose a program or file") is { } file) _arg.Text = file;
        }
    }

    // ---------- recording ----------
    private void StartRecording()
    {
        _recording = true;
        _record.Content = "Press keys…";
        _error.Visibility = Visibility.Collapsed;
        StartMenuBlocker.Capture = spec =>
        {
            StopRecording();
            if (spec.Equals("Esc", StringComparison.OrdinalIgnoreCase) || spec.Equals("Escape", StringComparison.OrdinalIgnoreCase)) return;
            _keys.Text = spec;
        };
    }

    private void StopRecording()
    {
        if (!_recording) return;
        _recording = false;
        StartMenuBlocker.Capture = null;
        _record.Content = "Record";
    }

    // ---------- saving ----------
    private void Save()
    {
        StopRecording();
        string keys = _keys.Text.Trim();
        string app = _apps[Math.Max(0, _app.SelectedIndex)];
        var editors = new[] { _first }.Concat(_then.Children.OfType<StepEditor>()).ToList();

        string problem = null;
        if (keys.Length == 0 || !Shell.Shortcuts.TryParse(keys, out _, out _)) problem = "Record the keys for this shortcut first.";
        else if (!Shell.Shortcuts.IsSafe(keys)) problem = "Add Ctrl, Alt, Shift or the Windows key, so normal typing never triggers it (function keys can stand alone).";
        else if (Shell.Shortcuts.IsTyping(keys)) problem = "Shift with a letter or a sign is normal typing. Add Ctrl, Alt or the Windows key.";
        else if (_others.Any(o => ShortcutRules.SamePlace(o.App, app) && string.Equals(Normalize(o.Keys), Normalize(keys), StringComparison.OrdinalIgnoreCase))) problem = "Another shortcut already uses these keys.";
        else problem = editors.Select(e => e.Problem).FirstOrDefault(p => p != null);

        if (problem != null)
        {
            _error.Text = Loc.T(problem);
            _error.Visibility = Visibility.Visible;
            return;
        }

        var steps = editors.Select(e => e.Step).ToList();
        Result = new ShortcutBinding { Keys = Normalize(keys), Action = steps[0].Action, Arg = steps[0].Arg, App = app, Steps = steps.Count > 1 ? steps.Skip(1).ToList() : null, Enabled = true };
        DialogResult = true;
    }

    private static string Normalize(string spec) =>
        Shell.Shortcuts.TryParse(spec, out var mods, out int vk) ? Shell.Shortcuts.Format(mods, vk) : spec;
}
