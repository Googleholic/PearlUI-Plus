using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Actions;
using PearUI.Core;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Launcher;

/// <summary>Settings → Search: the user's own actions and their quick keys.</summary>
internal static class SearchSettings
{
    private static event Action Changed;

    /// <summary>The editor changed something: the list in an open Settings window follows.</summary>
    public static void Refresh() => Changed?.Invoke();

    public static FrameworkElement Panel()
    {
        var panel = new StackPanel();
        panel.Children.Add(Styled(new TextBlock { Text = Loc.T("MY ACTIONS") }, "GroupLabel"));
        var list = new StackPanel();
        panel.Children.Add(Styled(new Border { Child = list }, "Card"));
        var hint = Styled(new TextBlock { Text = Loc.T("Type the name or the quick key in search to run one. Search also works on the files you selected: try “resize 1600” or “convert to mp4”. And “timer 10 min”, “10 km to miles”, “emoji heart” or “quit” with an app's name.") }, "Hint");
        hint.Margin = new Thickness(4, 10, 0, 0);
        panel.Children.Add(hint);
        var answers = Styled(new TextBlock { Text = Loc.T("Search answers too: “15% of 240”, “gst 1100”, “days until 14 Feb”, “6 weeks from now” and “3pm London”. An action that pastes text is a snippet: type its quick key in search, press Enter, and the text goes into the app you were in.") }, "Hint");
        answers.Margin = new Thickness(4, 6, 0, 0);
        panel.Children.Add(answers);

        void Fill()
        {
            list.Children.Clear();
            foreach (var a in UserActions.All) { list.Children.Add(Row(a)); list.Children.Add(new Separator()); }
            var add = Styled(new Button { Content = Loc.T("Add Action…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 9) }, "FlatButton");
            add.Click += (_, _) => UserActionEditor.Edit(null);
            list.Children.Add(add);
        }
        Fill();
        panel.Loaded += (_, _) => { Changed -= Fill; Changed += Fill; Fill(); };
        panel.Unloaded += (_, _) => Changed -= Fill;
        return panel;
    }

    private static T Styled<T>(T e, string style) where T : FrameworkElement { e.SetResourceReference(FrameworkElement.StyleProperty, style); return e; }

    private static FrameworkElement Row(UserAction a)
    {
        var line = new DockPanel { MinHeight = 48 };
        var on = Styled(new CheckBox { IsChecked = a.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) }, "Switch");
        System.Windows.Automation.AutomationProperties.SetName(on, a.Name);
        on.Click += (_, _) =>
        {
            bool want = on.IsChecked == true;
            // One that restarts or deletes is looked at before it is turned on.
            if (want && ActionTemplate.AsksFirst(a)) { on.IsChecked = false; UserActionEditor.Edit(a); return; }
            a.Enabled = want;
            SettingsStore.Save(raiseEvent: false);
        };
        DockPanel.SetDock(on, Side.Right);
        line.Children.Add(on);
        if (!string.IsNullOrWhiteSpace(a.Key))
        {
            var key = new Border { Child = new TextBlock { Text = a.Key, FontSize = 12.5, FontFamily = new FontFamily("Cascadia Mono, Consolas") }, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 3), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            key.SetResourceReference(Border.BackgroundProperty, "Brush.Field");
            DockPanel.SetDock(key, Side.Right);
            line.Children.Add(key);
        }
        var icon = ActionUi.Icon(UserActions.Glyph(a.Kind), 16);
        icon.Width = 22;
        icon.TextAlignment = TextAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        line.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = UserActions.Describe(a), FontSize = 11.5, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis });
        var click = new Border { Child = text, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = Loc.T("Click to change it") };
        click.MouseLeftButtonUp += (_, _) => UserActionEditor.Edit(a);
        line.Children.Add(click);
        return line;
    }
}
