using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>The Live Activities part of Settings → Menu Bar.</summary>
internal static class ActivitiesPanel
{
    public static FrameworkElement Create()
    {
        var s = SettingsStore.Current;
        var sources = new StackPanel();
        sources.Children.Add(new Separator());
        sources.Children.Add(Switch("Progress of other apps", s.LiveActivitiesFromApps, on => SettingsStore.Current.LiveActivitiesFromApps = on));
        sources.Children.Add(Hint("Whatever an app shows on its taskbar button: renders, downloads, copies, installers."));
        sources.Children.Add(new Separator());
        sources.Children.Add(Switch("Files arriving in Downloads", s.LiveActivitiesDownloads, on => SettingsStore.Current.LiveActivitiesDownloads = on));
        sources.IsEnabled = s.LiveActivities;

        var rows = new StackPanel();
        rows.Children.Add(Switch("Show live activities", s.LiveActivities, on => { SettingsStore.Current.LiveActivities = on; sources.IsEnabled = on; }));
        rows.Children.Add(sources);
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");

        var label = new TextBlock { Text = "LIVE ACTIVITIES" };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var all = new StackPanel();
        all.Children.Add(label);
        all.Children.Add(card);
        return all;
    }

    private static CheckBox Switch(string text, bool on, Action<bool> set)
    {
        var box = new CheckBox { Content = text, IsChecked = on };
        box.Click += (_, _) => { set(box.IsChecked == true); SettingsStore.Save(); };
        return box;
    }

    private static TextBlock Hint(string text)
    {
        var hint = new TextBlock { Text = text };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        return hint;
    }
}
