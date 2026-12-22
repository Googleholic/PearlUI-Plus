using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.Shell;

/// <summary>OLED care, in Settings → Desktop.</summary>
internal static class OledCarePanel
{
    private static readonly int[] Choices = { 2, 5, 10, 15, 30 };

    public static FrameworkElement Create()
    {
        var s = SettingsStore.Current;
        var box = new CheckBox { Content = "Protect an OLED screen from burn-in", IsChecked = s.OledCare };
        var hint = new TextBlock { Text = "The menu bar, Dock and widgets go out of sight when nobody uses the PC, and come back with the first key or mouse move. They stay while a video plays. While you work they move by a pixel now and then. The monitor's own settings are never changed." };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");

        var minutes = Choices.Append(s.OledCareMinutes).Distinct().OrderBy(m => m).ToList();
        var after = new ComboBox { MinWidth = 110, ItemsSource = minutes.Select(m => Loc.F("{0} min", m)).ToList(), SelectedIndex = minutes.IndexOf(s.OledCareMinutes), IsEnabled = s.OledCare, VerticalAlignment = VerticalAlignment.Center };
        after.SetResourceReference(FrameworkElement.StyleProperty, "MacCombo");
        after.SelectionChanged += (_, _) =>
        {
            if (after.SelectedIndex < 0) return;
            SettingsStore.Current.OledCareMinutes = minutes[after.SelectedIndex];
            SettingsStore.Save();
        };
        box.Click += (_, _) => { after.IsEnabled = SettingsStore.Current.OledCare = box.IsChecked == true; SettingsStore.Save(); };
        DockPanel.SetDock(after, System.Windows.Controls.Dock.Right);
        var line = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        line.Children.Add(after);
        line.Children.Add(new TextBlock { Text = "Out of sight after", VerticalAlignment = VerticalAlignment.Center });

        var rows = new StackPanel();
        foreach (var part in new UIElement[] { box, hint, line }) rows.Children.Add(part);
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var label = new TextBlock { Text = "OLED CARE" };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var all = new StackPanel();
        all.Children.Add(label);
        all.Children.Add(card);
        return all;
    }
}
