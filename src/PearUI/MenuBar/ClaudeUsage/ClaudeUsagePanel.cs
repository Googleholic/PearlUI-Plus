using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>The Claude part of Settings → Menu Bar. Not there without Claude Code on this PC.</summary>
internal static class ClaudeUsagePanel
{
    public static FrameworkElement Create()
    {
        var all = new StackPanel();
        if (!ClaudeFiles.Installed) return all;

        var box = new CheckBox { Content = "Claude usage (this week's and this month's limits)", IsChecked = SettingsStore.Current.MenuBarShowClaudeUsage };
        box.Click += (_, _) => { SettingsStore.Current.MenuBarShowClaudeUsage = box.IsChecked == true; SettingsStore.Save(); };
        var hint = new TextBlock { Text = "Asks Anthropic with the sign-in Claude Code keeps on this PC, at most every half hour while you use Claude Code. The sign-in is never saved or sent anywhere else. The month is an estimate: Claude has no monthly limit." };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        var banners = new CheckBox { Content = "Tell me when a Claude session finishes or needs an answer", IsChecked = SettingsStore.Current.ClaudeSessionBanners, Margin = new Thickness(0, 12, 0, 0) };
        banners.Click += (_, _) => { SettingsStore.Current.ClaudeSessionBanners = banners.IsChecked == true; SettingsStore.Save(); };
        var bannersHint = new TextBlock { Text = "Not while a game is in front or notifications are silenced. The mark in the menu bar turns amber either way." };
        bannersHint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        void Show() => banners.IsEnabled = box.IsChecked == true;
        box.Click += (_, _) => Show();
        Show();
        var rows = new StackPanel();
        rows.Children.Add(box);
        rows.Children.Add(hint);
        rows.Children.Add(banners);
        rows.Children.Add(bannersHint);
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var label = new TextBlock { Text = "CLAUDE" };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        all.Children.Add(label);
        all.Children.Add(card);
        return all;
    }
}
