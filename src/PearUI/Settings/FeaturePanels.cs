using System.Windows;

namespace PearUI.Settings;

/// <summary>Settings sections that features bring themselves, added at the end of a page of the Settings window when that page is first shown.</summary>
internal static class FeaturePanels
{
    /// <summary>Page = the page's Tag in SettingsWindow.xaml ("Desktop", "MenuBar", "Launcher"...).</summary>
    public static readonly (string Page, Func<FrameworkElement> Create)[] All =
    {
        ("Desktop", Workspaces.WorkspacesPanel.Create),
        ("Desktop", Tiling.TilingPanel.Create),
        ("Desktop", Layouts.LayoutsPanel.Create),
        ("Desktop", Shell.OledCarePanel.Create),
        ("MenuBar", MenuBar.ActivitiesPanel.Create),
        ("MenuBar", MenuBar.ClaudeUsage.ClaudeUsagePanel.Create),
        ("MenuBar", MenuBar.Vpn.VpnPanel.Create),
        ("MenuBar", ControlCenter.AutoFocusPanel.Create),
        ("MenuBar", MenuBar.NotificationRulesPanel.Create),
        ("MenuBar", MenuBar.WebValuePanel.Create),
        ("MenuBar", MenuBar.BarExtrasPanel.Clipboard),
        ("Desktop", MenuBar.BarExtrasPanel.Dock),
        ("Desktop", Widgets.ServerCommandsPanel.Create),
        ("Launcher", Launcher.SearchPlacesPanel.Create),
        ("Launcher", Launcher.SearchSettings.Panel),
        ("General", Finder.FinderCloudPanel.Create),
        ("General", Finder.FinderExtrasPanel.Create),
        ("General", Terminal.TerminalHistoryPanel.Create),
        ("General", BackupPanel.Create),
        ("General", Automation.Away.AwayPanel.Create),
        ("Shortcuts", Automation.RulesPanel.Create),
    };
}
