using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Shell;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Launcher;

/// <summary>A small glass window to make or change one of the user's search actions.</summary>
internal sealed class UserActionEditor : OverlayWindow
{
    private static UserActionEditor _open;

    private static readonly (UserActionKind Kind, string Name)[] Kinds =
    {
        (UserActionKind.Open, "Open an app, file or address"), (UserActionKind.Web, "Search a website"), (UserActionKind.Email, "Start an email"),
        (UserActionKind.File, "Do something with files"), (UserActionKind.Text, "Paste a text"), (UserActionKind.Command, "Run a command"), (UserActionKind.Server, "Run a command on a server"),
    };

    private readonly UserAction _action;
    private readonly bool _new;
    private readonly TextBox _name, _key;
    private readonly ComboBox _kind;
    private readonly StackPanel _fields = new();
    private readonly TextBlock _error = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 2, 0), Visibility = Visibility.Collapsed };
    private readonly CheckBox _ask = new(), _terminal = new();
    private TextBox _target, _extra;
    private ComboBox _file;

    /// <param name="action">null: a new one.</param>
    public static void Edit(UserAction action)
    {
        _open?.Close();
        var w = _open = new UserActionEditor(action);
        ActionUi.ShowCentered(w);
        (w._new ? w._name : w._target ?? w._name).Focus();
    }

    private UserActionEditor(UserAction action) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        _new = action == null;
        _action = action ?? new UserAction();
        Title = "PearUI Search Action";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        FallbackCornerRadius = 22;

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
        panel.Children.Add(new TextBlock { Text = Loc.T(_new ? "New Action" : "Edit Action"), FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

        var first = new Grid();
        first.ColumnDefinitions.Add(new ColumnDefinition());
        first.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        first.Children.Add(ActionUi.Field("Name", _action.Name, out _name));
        var key = ActionUi.Field("Quick key", _action.Key, out _key);
        key.Margin = new Thickness(8, 2, 0, 2);
        Grid.SetColumn(key, 1);
        first.Children.Add(key);
        panel.Children.Add(first);

        _kind = Combo(Kinds.Select(k => Loc.T(k.Name)), Array.FindIndex(Kinds, k => k.Kind == _action.Kind));
        _kind.Margin = new Thickness(0, 8, 0, 6);
        panel.Children.Add(_kind);
        panel.Children.Add(_fields);
        panel.Children.Add(_error);

        var buttons = ActionUi.Buttons((Loc.T(_action.Enabled ? "Save" : "Turn On"), true, () => Save(true)));
        if (!_action.Enabled) ActionUi.Add(buttons, Loc.T("Save"), "FlatButton", Side.Right, () => Save(false));
        ActionUi.Add(buttons, Loc.T("Cancel"), "FlatButton", Side.Right, Close);
        if (!_new) ActionUi.Add(buttons, Loc.T("Delete"), "FlatButton", Side.Left, Delete);
        panel.Children.Add(buttons);
        Content = panel;

        _ask.IsChecked = _action.Ask;
        _terminal.IsChecked = _action.InTerminal;
        foreach (var box in new[] { _ask, _terminal }) box.SetResourceReference(StyleProperty, "Switch");
        _kind.SelectionChanged += (_, _) => ShowFields("", "");
        _name.TextChanged += (_, _) => ShowAsk();
        ShowFields(_action.Target, _action.Extra);

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_kind.IsDropDownOpen && _file?.IsDropDownOpen != true) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: false }) { e.Handled = true; Save(_action.Enabled); }
        };
        Closed += (_, _) => { if (_open == this) _open = null; };
    }

    private static ComboBox Combo(IEnumerable<string> items, int selected)
    {
        var c = new ComboBox();
        c.SetResourceReference(StyleProperty, "MacCombo");
        foreach (string i in items) c.Items.Add(new ComboBoxItem { Content = i });
        c.SelectedIndex = Math.Max(0, selected);
        return c;
    }

    private UserActionKind Chosen => Kinds[_kind.SelectedIndex].Kind;

    /// <summary>The fields of the kind that is chosen.</summary>
    private void ShowFields(string target, string extra)
    {
        _error.Visibility = Visibility.Collapsed;
        foreach (var box in new[] { _ask, _terminal }) (box.Parent as Panel)?.Children.Remove(box);
        _fields.Children.Clear();
        _target = _extra = null;
        _file = null;
        string note = null;
        switch (Chosen)
        {
            case UserActionKind.Open:
                Target("App, file, folder or web address");
                var browse = new Button { Content = Loc.T("Choose…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
                browse.SetResourceReference(StyleProperty, "FlatButton");
                browse.Click += (_, _) => Browse();
                _fields.Children.Add(browse);
                break;
            case UserActionKind.Web:
                Target("https://www.example.com/search?q={query}");
                note = "{query} is where the words you type after it go.";
                break;
            case UserActionKind.Email:
                Target("To");
                Extra("Subject");
                note = "{query} is what you type after it, such as an address.";
                break;
            case UserActionKind.Text:
                _fields.Children.Add(ActionUi.Field("Text", target, out _target));
                // Room for a few lines: Enter makes a new one here.
                _target.AcceptsReturn = true;
                _target.TextWrapping = TextWrapping.Wrap;
                _target.VerticalContentAlignment = VerticalAlignment.Top;
                _target.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                _target.Padding = new Thickness(10, 8, 10, 8);
                ((Border)_fields.Children[0]).Height = 130;
                note = "{date}, {time}, {clipboard} and {query} (what you type after the quick key) are filled in, and {cursor} is where you go on typing.";
                break;
            case UserActionKind.File:
                _file = Combo(FileActions.All.Select(k => Loc.T(k.Name)), FileActions.All.ToList().FindIndex(k => k.Id == target));
                _fields.Children.Add(_file);
                break;
            case UserActionKind.Command:
                Target("Command");
                _fields.Children.Add(Switch(_terminal, "Show it in Terminal"));
                _fields.Children.Add(Switch(_ask, "Ask first"));
                break;
            case UserActionKind.Server:
                Extra("Server, such as user@address");
                Target("Command");
                _fields.Children.Add(Switch(_ask, "Ask first"));
                note = "Runs with ssh in Terminal.";
                break;
        }
        if (note != null) _fields.Children.Add(new TextBlock { Text = Loc.T(note), FontSize = 11.5, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 2, 0) });
        ShowAsk();

        void Target(string hint) { _fields.Children.Add(ActionUi.Field(hint, target, out _target)); _target.TextChanged += (_, _) => ShowAsk(); }
        void Extra(string hint) => _fields.Children.Add(ActionUi.Field(hint, extra, out _extra));
    }

    private static DockPanel Switch(CheckBox box, string text)
    {
        var line = new DockPanel { Margin = new Thickness(2, 10, 2, 0) };
        DockPanel.SetDock(box, Side.Right);
        line.Children.Add(box);
        line.Children.Add(new TextBlock { Text = Loc.T(text), VerticalAlignment = VerticalAlignment.Center });
        return line;
    }

    /// <summary>What restarts or deletes always asks, so its switch can't be turned off.</summary>
    private void ShowAsk()
    {
        bool always = ActionTemplate.LooksDestructive(Read());
        _ask.IsEnabled = !always;
        _ask.ToolTip = always ? Loc.T("This looks as if it restarts or deletes something, so search always asks.") : null;
        if (always) _ask.IsChecked = true;
    }

    private UserAction Read() => new()
    {
        Name = _name.Text.Trim(), Key = _key.Text.Trim(), Kind = Chosen, Extra = _extra?.Text.Trim() ?? "",
        Target = _file != null ? FileActions.All[Math.Max(0, _file.SelectedIndex)].Id : (Chosen == UserActionKind.Text ? _target?.Text : _target?.Text.Trim()) ?? "",
        Ask = _ask.IsChecked == true, InTerminal = _terminal.IsChecked == true,
    };

    private async void Browse()
    {
        var into = _target;
        if (await Settings.Pick.File(Loc.T("Choose what to open"), followLinks: false) is not { } file || into != _target) return;   // another kind was chosen meanwhile
        into.Text = file;
        if (_name.Text.Trim().Length == 0) _name.Text = System.IO.Path.GetFileNameWithoutExtension(file);
    }

    private void Save(bool enable)
    {
        var a = Read();
        string wrong = UserActions.Problem(a);
        if (wrong == null && a.Key.Any(char.IsWhiteSpace)) wrong = Loc.T("A quick key is one word.");
        if (wrong == null && a.Key.Length > 0 && UserActions.All.FirstOrDefault(o => o != _action && string.Equals(o.Key, a.Key, StringComparison.CurrentCultureIgnoreCase)) is { } taken)
            wrong = Loc.F("“{0}” already has that quick key.", taken.Name);
        if (wrong != null) { _error.Text = wrong; _error.Visibility = Visibility.Visible; return; }

        (_action.Name, _action.Key, _action.Kind, _action.Target, _action.Extra, _action.Ask, _action.InTerminal, _action.Enabled) = (a.Name, a.Key, a.Kind, a.Target, a.Extra, a.Ask, a.InTerminal, enable);
        if (!UserActions.All.Contains(_action)) UserActions.All.Add(_action);
        Done();
    }

    private void Delete()
    {
        UserActions.All.Remove(_action);
        Done();
    }

    private void Done()
    {
        SettingsStore.Save(raiseEvent: false);
        SearchSettings.Refresh();
        Close();
    }
}
