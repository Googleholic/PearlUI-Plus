using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;
using PearUI.Settings;
using PearUI.Shell;
using PearUI.Themes;
using static PearUI.Automation.PanelParts;

namespace PearUI.Automation;

/// <summary>Makes or edits a rule: what starts it, and what it does.</summary>
internal sealed class RuleDialog : Window
{
    private readonly TextBox _name = Box(), _network = Box(), _time = Box();
    private readonly StackPanel _more = new();
    private readonly List<StepBox> _steps = new();
    private readonly StackPanel _stepList = new();
    private readonly Button _add;
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x44, 0x3A)), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly AutomationRule _old;
    private RuleTrigger _when;
    private RuleDays _days;
    private string _app;

    public AutomationRule Result { get; private set; }

    public RuleDialog(AutomationRule old)
    {
        _old = old;
        Title = Loc.T(old == null ? "New Rule" : "Edit Rule");
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Brush.Window");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        PearLogo.ApplyWindowIcon(this);
        SourceInitialized += (_, _) => Backdrop.SetDarkFrame(new WindowInteropHelper(this).Handle, ThemeManager.IsDark);

        _when = old?.When is { } w and not RuleTrigger.None ? w : RuleTrigger.AppOpens;
        _days = old?.Days ?? RuleDays.Every;
        _name.Text = old?.Name ?? "";
        _app = _when is RuleTrigger.AppOpens or RuleTrigger.AppQuits ? ShortcutRules.AppKey(old?.Value) : null;
        _network.Text = _when is RuleTrigger.WifiJoined or RuleTrigger.WifiLeft ? old?.Value ?? "" : "";
        _time.Text = _when == RuleTrigger.Time ? old?.Value ?? "" : "08:30";

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(Above(Loc.T("When this happens"), 0));
        var triggers = Enum.GetValues<RuleTrigger>().Where(t => t != RuleTrigger.None).Select(t => (t, Loc.T(AutomationHost.Title(t))));
        panel.Children.Add(Combo(Loc.T("When this happens"), triggers, _when, t => { _when = t; ShowMore(); }));
        panel.Children.Add(_more);

        panel.Children.Add(Above(Loc.T("Do this"), 14));
        panel.Children.Add(new ScrollViewer { Content = _stepList, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _add = Button(Loc.T("Add a step"), () => AddStep(null));
        _add.HorizontalAlignment = HorizontalAlignment.Left;
        _add.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(_add);

        panel.Children.Add(Above(Loc.T("Name (if you like)"), 14));
        panel.Children.Add(Field(_name));
        panel.Children.Add(_error);

        var cancel = Button(Loc.T("Cancel"), Close);
        cancel.IsCancel = true;
        var save = Button(Loc.T("Save"), Save);
        save.IsDefault = true;
        var buttons = Beside(cancel, save);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Margin = new Thickness(0, 20, 0, 0);
        panel.Children.Add(buttons);
        Content = panel;

        ShowMore();
        var steps = old == null ? new() : RuleLogic.StepsOf(old);
        if (steps.Count == 0) steps.Add(null);
        foreach (var s in steps) AddStep(s);
    }

    // ---------- parts ----------
    private static TextBox Box()
    {
        var b = new TextBox { Padding = new Thickness(9, 6, 9, 6), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
        b.SetResourceReference(ForegroundProperty, "Brush.Text");
        b.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
        return b;
    }

    private static Border Field(TextBox box)
    {
        if (box.Parent is Border old) old.Child = null;
        var field = new Border { CornerRadius = new CornerRadius(9), Child = box, VerticalAlignment = VerticalAlignment.Center };
        field.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        return field;
    }

    private static TextBlock Above(string text, double space) => new() { Text = text, Margin = new Thickness(0, space, 0, 4) };

    private static Grid WithButton(UIElement wide, Button button)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        button.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(button, 1);
        row.Children.Add(wide);
        row.Children.Add(button);
        return row;
    }

    // ---------- what starts it ----------
    private void ShowMore()
    {
        _more.Children.Clear();
        switch (_when)
        {
            case RuleTrigger.AppOpens or RuleTrigger.AppQuits:
                var apps = WindowTracker.Instance.Apps.Where(a => a.ExePath != null).Select(a => ShortcutRules.AppKey(a.ExePath)).Append(_app).Where(k => k != null).Distinct()
                    .Select(k => (k, ShortcutActions.AppName(k) + "  ·  " + k)).OrderBy(a => a.Item2, StringComparer.CurrentCultureIgnoreCase).ToList();
                _app ??= apps.FirstOrDefault().k;
                _more.Children.Add(Above(Loc.T("App"), 10));
                _more.Children.Add(WithButton(Combo(Loc.T("App"), apps, _app, k => _app = k), Button(Loc.T("Browse…"), BrowseApp)));
                break;
            case RuleTrigger.WifiJoined or RuleTrigger.WifiLeft:
                _more.Children.Add(Above(Loc.T("Network name (empty: any network)"), 10));
                _more.Children.Add(Field(_network));
                break;
            case RuleTrigger.Time:
                _more.Children.Add(Above(Loc.T("Time, for example 08:30 or 17:05"), 10));
                _time.MinWidth = 90;
                _more.Children.Add(Beside(Field(_time), Combo(Loc.T("Days"),
                    new[] { (RuleDays.Every, Loc.T("Every day")), (RuleDays.Weekdays, Loc.T("Monday to Friday")), (RuleDays.Weekend, Loc.T("Saturday and Sunday")) }, _days, d => _days = d)));
                break;
            case RuleTrigger.CallStarts or RuleTrigger.CallEnds:
                _more.Children.Add(Hint(Loc.T("A call is when one of the apps listed under Focus uses the microphone or the camera.")));
                break;
            case RuleTrigger.VpnConnects or RuleTrigger.VpnDisconnects:
                _more.Children.Add(Hint(Loc.T("Needs the VPN item in the menu bar, for Private Internet Access.")));
                break;
        }
    }

    private async void BrowseApp()
    {
        if (await Pick.File(Loc.T("Choose a program"), Loc.T("Programs") + "|*.exe") is not { } file) return;
        _app = ShortcutRules.AppKey(file);
        ShowMore();
    }

    // ---------- what it does ----------
    private void AddStep(ShortcutStep step)
    {
        if (_steps.Count >= ShortcutRules.MostSteps) return;
        var box = new StepBox(step);
        box.Removed += () => { _steps.Remove(box); _stepList.Children.Remove(box); Count(); };
        _steps.Add(box);
        _stepList.Children.Add(box);
        Count();
        if (IsLoaded) box.BringIntoView();
    }

    private void Count()
    {
        _add.IsEnabled = _steps.Count < ShortcutRules.MostSteps;
        foreach (var s in _steps) s.CanRemove = _steps.Count > 1;
    }

    private sealed class StepBox : StackPanel
    {
        private readonly TextBox _arg = Box();
        private readonly TextBlock _label = Above("", 8);
        private readonly Button _browse, _remove;
        private readonly Grid _argRow;
        private ShortcutAction _action;

        public event Action Removed;

        public StepBox(ShortcutStep step)
        {
            Margin = new Thickness(0, 0, 0, 8);
            _action = ShortcutActions.Find(step?.Action ?? "") ?? ShortcutActions.All[0];
            _arg.Text = step?.Arg ?? "";
            _browse = Button(Loc.T("Browse…"), Browse);
            _remove = Button(Loc.T("Remove"), () => Removed?.Invoke());
            _argRow = WithButton(Field(_arg), _browse);
            Children.Add(WithButton(Combo(Loc.T("Do this"), ShortcutActions.All.Select(a => (a, $"{Loc.T(a.Group)}  ·  {Loc.T(a.Title)}")), _action, a => { _action = a; ShowArg(); }), _remove));
            Children.Add(_label);
            Children.Add(_argRow);
            ShowArg();
        }

        public bool CanRemove { set => _remove.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
        public ShortcutStep Step => new() { Action = _action.Id, Arg = _action.Arg == ArgKind.None ? "" : _arg.Text.Trim() };
        public string Problem => _action.Arg != ArgKind.None && string.IsNullOrWhiteSpace(_arg.Text) ? ShortcutActions.ArgLabel(_action.Arg) + " is needed." : null;

        private void ShowArg()
        {
            _label.Visibility = _argRow.Visibility = _action.Arg == ArgKind.None ? Visibility.Collapsed : Visibility.Visible;
            _label.Text = Loc.T(ShortcutActions.ArgLabel(_action.Arg));
            _browse.Visibility = _action.Arg == ArgKind.Command ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Browse()
        {
            if (await Pick.File(Loc.T("Choose a program or file")) is { } file) _arg.Text = file;
        }
    }

    // ---------- saving ----------
    private void Save()
    {
        string value = _when switch
        {
            RuleTrigger.AppOpens or RuleTrigger.AppQuits => _app ?? "",
            RuleTrigger.WifiJoined or RuleTrigger.WifiLeft => _network.Text.Trim(),
            RuleTrigger.Time => RuleLogic.TryTime(_time.Text, out var t) ? t.ToString(@"hh\:mm") : "",
            _ => "",
        };
        // Made anew each time, so the old one stays as it was when this is cancelled.
        var rule = new AutomationRule { Name = _name.Text.Trim(), When = _when, Value = value, Days = _days, Steps = _steps.Select(s => s.Step).ToList() };
        if (_old != null) (rule.Id, rule.Enabled) = (_old.Id, _old.Enabled);

        string problem =
            _when is RuleTrigger.AppOpens or RuleTrigger.AppQuits && value.Length == 0 ? "Choose an app first."
            : _when == RuleTrigger.Time && value.Length == 0 ? "Write the time as hours and minutes, for example 08:30."
            : _steps.Select(s => s.Problem).FirstOrDefault(p => p != null) ?? (RuleLogic.ShutsTheUserOut(rule) ? AutomationHost.ShutOut : null);
        if (problem != null)
        {
            _error.Text = Loc.T(problem);
            _error.Visibility = Visibility.Visible;
            return;
        }
        Result = rule;
        DialogResult = true;
    }
}
