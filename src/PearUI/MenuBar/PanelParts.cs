using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>The pieces the bar's own Settings sections are made of.</summary>
internal static class PanelParts
{
    public static StackPanel Section(string label, params UIElement[] rows)
    {
        var inside = new StackPanel();
        foreach (var row in rows) inside.Children.Add(row);
        var card = new Border { Child = inside };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var head = new TextBlock { Text = label };
        head.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var all = new StackPanel();
        all.Children.Add(head);
        all.Children.Add(card);
        return all;
    }

    public static CheckBox Check(string text, bool on, Action<bool> set, bool first = false)
    {
        var box = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, first ? 0 : 12, 0, 0) };
        box.Click += (_, _) => { set(box.IsChecked == true); SettingsStore.Save(); };
        return box;
    }

    public static TextBlock Hint(string text)
    {
        var hint = new TextBlock { Text = text };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        return hint;
    }

    /// <summary>A text box with its name before it. What was typed is taken over with Enter or when the box is left.</summary>
    public static Grid Field(string name, string value, Action<string> set)
    {
        var line = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) });
        var box = Box(value, set);
        System.Windows.Automation.AutomationProperties.SetName(box, Loc.T(name));
        Grid.SetColumn(box, 1);
        line.Children.Add(box);
        return line;
    }

    public static TextBox Box(string value, Action<string> set)
    {
        var box = new TextBox { Text = value ?? "", Padding = new Thickness(6, 3, 6, 3) };
        string saved = box.Text;
        void Commit()
        {
            string text = box.Text.Trim();
            if (text == saved) return;
            saved = text;
            set(text);
            SettingsStore.Save();
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        return box;
    }

    public static Button Button(string text, Action click)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        button.Click += (_, _) => click();
        return button;
    }
}
