using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Settings;
using PearUI.Shell;
using static PearUI.Automation.PanelParts;

namespace PearUI.Automation;

/// <summary>A glass window that makes or edits a rule: what starts it, and what it does.</summary>
internal sealed class RuleDialog : GlassDialog
{
    private static RuleDialog _open;

    private readonly TextBox _name, _network, _time;
    private readonly FrameworkElement _networkField, _timeField;
    private readonly StackPanel _more = new();
    private readonly List<StepBox> _steps = new();
    private readonly StackPanel _stepList = new();
    private readonly Button _add;
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0x44, 0x3A)), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly AutomationRule _old;
    private readonly Action<AutomationRule> _then;
    private RuleTrigger _when;
    private RuleDays _days;
    private string _app;

    /// <param name="old">null: a new one.</param>
    /// <param name="then">Gets the rule when it is saved.</param>
    public static void Ask(Window from, AutomationRule old, Action<AutomationRule> then)
    {
        _open?.Close();
        _open = new RuleDialog(old, then);
        _open.ShowOver(from);
    }

    private RuleDialog(AutomationRule old, Action<AutomationRule> then) : base("PearUI Rule", Loc.T(old == null ? "New Rule" : "Edit Rule"), 520)
    {
        (_old, _then) = (old, then);
        _when = old?.When is { } w and not RuleTrigger.None ? w : RuleTrigger.AppOpens;
        _days = old?.Days ?? RuleDays.Every;
        _app = _when is RuleTrigger.AppOpens or RuleTrigger.AppQuits ? ShortcutRules.AppKey(old?.Value) : null;
        _networkField = ActionUi.Field("Network name (empty: any network)", _when is RuleTrigger.WifiJoined or RuleTrigger.WifiLeft ? old?.Value : "", out _network);
        _timeField = ActionUi.Field("", _when == RuleTrigger.Time ? old?.Value : "08:30", out _time);
        _timeField.Width = 90;
        AutomationProperties.SetName(_time, Loc.T("Time, for example 08:30 or 17:05"));

        var panel = Panel;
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

        var name = ActionUi.Field("Name (if you like)", old?.Name, out _name);
        name.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(name);
        panel.Children.Add(_error);

        panel.Children.Add(ActionUi.Buttons((Loc.T("Save"), true, Save), (Loc.T("Cancel"), false, Close)));
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not (ComboBoxItem or ComboBox { IsDropDownOpen: true })) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && e.OriginalSource is TextBox) { e.Handled = true; Save(); }
        };
        Closed += (_, _) => { if (_open == this) _open = null; };

        ShowMore();
        var steps = old == null ? new() : RuleLogic.StepsOf(old);
        if (steps.Count == 0) steps.Add(null);
        foreach (var s in steps) AddStep(s);
    }

    // ---------- parts ----------
    private static TextBlock Above(string text, double space) => new() { Text = text, Margin = new Thickness(2, space, 0, 4) };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 11.5, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 2, 0) };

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
        if (_timeField.Parent is Panel row) row.Children.Remove(_timeField);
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
                _networkField.Margin = new Thickness(0, 10, 0, 0);
                _more.Children.Add(_networkField);
                break;
            case RuleTrigger.Time:
                _more.Children.Add(Above(Loc.T("Time, for example 08:30 or 17:05"), 10));
                _more.Children.Add(Beside(_timeField, Combo(Loc.T("Days"),
                    new[] { (RuleDays.Every, Loc.T("Every day")), (RuleDays.Weekdays, Loc.T("Monday to Friday")), (RuleDays.Weekend, Loc.T("Saturday and Sunday")) }, _days, d => _days = d)));
                break;
            case RuleTrigger.CallStarts or RuleTrigger.CallEnds:
                _more.Children.Add(Note(Loc.T("A call is when one of the apps listed under Focus uses the microphone or the camera.")));
                break;
            case RuleTrigger.VpnConnects or RuleTrigger.VpnDisconnects:
                _more.Children.Add(Note(Loc.T("Needs the VPN item in the menu bar, for Private Internet Access.")));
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
        private readonly TextBox _arg;
        private readonly TextBlock _label = Above("", 8);
        private readonly Button _browse, _remove;
        private readonly Grid _argRow;
        private ShortcutAction _action;

        public event Action Removed;

        public StepBox(ShortcutStep step)
        {
            Margin = new Thickness(0, 0, 0, 8);
            _action = ShortcutActions.Find(step?.Action ?? "") ?? ShortcutActions.All[0];
            _browse = Button(Loc.T("Browse…"), Browse);
            _remove = Button(Loc.T("Remove"), () => Removed?.Invoke());
            _argRow = WithButton(ActionUi.Field("", step?.Arg, out _arg), _browse);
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
            AutomationProperties.SetName(_arg, _label.Text);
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
        Close();
        _then(rule);
    }
}
