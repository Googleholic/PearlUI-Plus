using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.Automation;

/// <summary>The building blocks of the settings sections for rules, away alerts and window layouts. Texts come in translated.</summary>
internal static class PanelParts
{
    public static T Styled<T>(T e, string style) where T : FrameworkElement { e.SetResourceReference(FrameworkElement.StyleProperty, style); return e; }
    public static TextBlock Label(string text) => Styled(new TextBlock { Text = text }, "GroupLabel");
    public static Border Card(UIElement content) => Styled(new Border { Child = content }, "Card");
    public static TextBlock Hint(string text) { var t = Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "Hint"); t.Margin = new Thickness(4, 8, 0, 0); return t; }

    public static Button Button(string text, Action click)
    {
        var b = Styled(new Button { Content = text, VerticalAlignment = VerticalAlignment.Center }, "FlatButton");
        b.Click += (_, _) => click();
        return b;
    }

    public static CheckBox Switch(bool on, string name, Action<bool> changed)
    {
        var s = Styled(new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center }, "Switch");
        AutomationProperties.SetName(s, name);
        s.Click += (_, _) => changed(s.IsChecked == true);
        return s;
    }

    /// <summary>Several controls beside each other, for the end of a row.</summary>
    public static StackPanel Beside(params FrameworkElement[] parts)
    {
        var all = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var p in parts)
        {
            if (all.Children.Count > 0) p.Margin = new Thickness(8, p.Margin.Top, 0, p.Margin.Bottom);
            all.Children.Add(p);
        }
        return all;
    }

    public static Grid Row(string name, string about, FrameworkElement control = null)
    {
        var grid = Styled(new Grid(), "Row");
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(about)) text.Children.Add(Styled(new TextBlock { Text = about, Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap }, "Hint"));
        grid.Children.Add(text);
        if (control != null) { Grid.SetColumn(control, 1); grid.Children.Add(control); }
        return grid;
    }

    public static ComboBox Combo<T>(string name, IEnumerable<(T Value, string Text)> items, T chosen, Action<T> changed)
    {
        var c = Styled(new ComboBox { VerticalAlignment = VerticalAlignment.Center }, "MacCombo");
        foreach (var (value, text) in items)
        {
            var item = new ComboBoxItem { Content = text, Tag = value };
            c.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, chosen)) c.SelectedItem = item;
        }
        if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
        AutomationProperties.SetName(c, name);
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is ComboBoxItem { Tag: T value }) changed(value); };
        return c;
    }

    /// <summary>Fills the panel now, when it is shown and at each <paramref name="listen"/>ed event, and stops listening when it goes.</summary>
    public static void Keep(FrameworkElement panel, Action fill, Action<Action> listen, Action<Action> stop)
    {
        Action again = () => panel.Dispatcher.BeginInvoke(() => { if (panel.IsLoaded) fill(); });
        fill();
        panel.Loaded += (_, _) => { stop(again); listen(again); fill(); };
        panel.Unloaded += (_, _) => stop(again);
    }
}
