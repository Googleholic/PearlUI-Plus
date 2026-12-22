using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Terminal: keep the commands that are typed for the next time. Off: nothing new is written down.</summary>
        public bool TerminalKeepHistory { get; set; } = true;
    }
}

namespace PearUI.Terminal
{
    /// <summary>The Terminal's command history in Settings: on or off, and a button to forget what is kept.</summary>
    internal static class TerminalHistoryPanel
    {
        private static AppSettings S => SettingsStore.Current;

        public static FrameworkElement Create()
        {
            var keep = new CheckBox { Content = Loc.T("Keep the commands I type for next time"), IsChecked = S.TerminalKeepHistory };
            keep.Click += (_, _) => { S.TerminalKeepHistory = keep.IsChecked == true; SettingsStore.Save(); };

            var hint = new TextBlock { Text = Loc.T("Kept on this PC, where only your account can read them. Lines with a password, token or key in them are left out, and so are lines that start with a space. Turning this off leaves the commands kept so far until you clear them.") };
            hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");

            var clear = new Button { Content = Loc.T("Clear Command History"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 10) };
            clear.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            clear.Click += (_, _) => { TerminalHistory.Clear(); clear.IsEnabled = false; };

            var label = new TextBlock { Text = Loc.T("TERMINAL HISTORY") };
            label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
            var card = new Border { Child = new StackPanel { Children = { keep, new Separator(), hint, clear } } };
            card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            var panel = new StackPanel { Children = { label, card } };

            void Changed() => panel.Dispatcher.BeginInvoke(() => keep.IsChecked = S.TerminalKeepHistory);
            panel.Loaded += (_, _) => { SettingsStore.Changed += Changed; clear.IsEnabled = true; };
            panel.Unloaded += (_, _) => SettingsStore.Changed -= Changed;
            return panel;
        }
    }
}
