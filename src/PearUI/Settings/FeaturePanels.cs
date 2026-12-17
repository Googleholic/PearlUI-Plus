using System.Windows;

namespace PearUI.Settings;

/// <summary>Settings sections that features bring themselves, added at the end of a page of the Settings window when it opens.</summary>
internal static class FeaturePanels
{
    /// <summary>Page = the page's Tag in SettingsWindow.xaml ("Desktop", "MenuBar", "Launcher"...).</summary>
    public static readonly (string Page, Func<FrameworkElement> Create)[] All =
    {
        ("Desktop", Workspaces.WorkspacesPanel.Create),
        ("Desktop", Tiling.TilingPanel.Create),
        ("MenuBar", MenuBar.ActivitiesPanel.Create),
        ("Launcher", Launcher.SearchSettings.Panel),
        ("General", Finder.FinderCloudPanel.Create),
    };
}
