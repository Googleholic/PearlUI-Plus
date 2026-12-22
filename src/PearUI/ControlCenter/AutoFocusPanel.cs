using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Core;

namespace PearUI.ControlCenter;

/// <summary>Focus during calls, in Settings → Menu Bar.</summary>
internal static class AutoFocusPanel
{
    public static FrameworkElement Create()
    {
        var box = new CheckBox { Content = "Turn on Do Not Disturb during calls", IsChecked = SettingsStore.Current.AutoFocus };
        var hint = new TextBlock { Text = "On after 10 seconds in a call, off 30 seconds after it ends. If you change Focus yourself during the call, it stays as you set it." };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");

        var label2 = new TextBlock { Text = "Apps that count as a call when they use the microphone or camera", Margin = new Thickness(0, 10, 0, 6), TextWrapping = TextWrapping.Wrap };
        var apps = new TextBox { Text = SettingsStore.Current.AutoFocusApps, Padding = new Thickness(6, 3, 6, 3), TextWrapping = TextWrapping.Wrap };
        void Commit()
        {
            string text = apps.Text.Trim();
            if (text.Length == 0) apps.Text = text = AutoFocusPolicy.DefaultApps;
            if (text == SettingsStore.Current.AutoFocusApps) return;
            SettingsStore.Current.AutoFocusApps = text;
            SettingsStore.Save();
        }
        apps.LostKeyboardFocus += (_, _) => Commit();
        apps.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
        apps.IsEnabled = box.IsChecked == true;
        box.Click += (_, _) => { apps.IsEnabled = SettingsStore.Current.AutoFocus = box.IsChecked == true; SettingsStore.Save(); };

        var rows = new StackPanel();
        foreach (var part in new UIElement[] { box, hint, label2, apps }) rows.Children.Add(part);
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var label = new TextBlock { Text = "FOCUS" };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var all = new StackPanel();
        all.Children.Add(label);
        all.Children.Add(card);
        return all;
    }
}
