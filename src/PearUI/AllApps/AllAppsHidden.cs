using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;

namespace PearUI.AllApps;

/// <summary>
/// Apps taken off the All Apps screen with a right-click. They stay installed, search still finds them, and a button at the bottom right
/// shows them so one can be opened or put back. An app keeps its place in its folder while hidden.
/// </summary>
public sealed partial class AllAppsWindow
{
    private bool _showHidden;   // the screen shows only the hidden apps
    private readonly TextBlock _hiddenIcon = new() { FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Border _hiddenButton;

    internal static bool IsHidden(string aumid) => SettingsStore.Current.HiddenApps?.Contains(aumid, StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>The hidden apps that are installed, by name.</summary>
    internal static List<AppEntry> HiddenApps() =>
        AppCatalog.Instance.Apps.Where(a => IsHidden(a.Aumid)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    internal static void SetHidden(string aumid, bool hidden)
    {
        var list = SettingsStore.Current.HiddenApps ??= new List<string>();
        list.RemoveAll(id => id.Equals(aumid, StringComparison.OrdinalIgnoreCase));
        if (hidden) list.Add(aumid);
        SettingsStore.Save(raiseEvent: false);
    }

    private UIElement BuildHiddenButton()
    {
        _hiddenIcon.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        Ink(_hiddenIcon, 0.8);
        _hiddenButton = new Border
        {
            Child = _hiddenIcon, Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 24, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        Paint(_hiddenButton, Border.BackgroundProperty, "Brush.Hover");
        _hiddenButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; ShowHiddenApps(!_showHidden); };
        return _hiddenButton;
    }

    private void ShowHiddenApps(bool show)
    {
        _showHidden = show;
        _page = 0;
        Rebuild();
        LoadIconsInBackground();
    }

    /// <summary>The button is there only when something is hidden, and not over search results (those include hidden apps).</summary>
    private void UpdateHiddenButton(bool searching)
    {
        int count = HiddenApps().Count;
        string label = _showHidden ? Loc.T("Back to All Apps") : Loc.F("Hidden Apps ({0})", count);
        _hiddenIcon.Text = _showHidden ? "\uE72B" /* back arrow */ : "\uE7B3" /* eye */;
        _hiddenButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(_hiddenIcon, label);
        _hiddenButton.Visibility = !searching && (count > 0 || _showHidden) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddHideMenuItem(ContextMenu m, AppEntry app)
    {
        bool hidden = IsHidden(app.Aumid);
        var mi = new MenuItem { Header = hidden ? "Show in All Apps" : "Hide from All Apps" };
        mi.Click += (_, _) =>
        {
            SetHidden(app.Aumid, !hidden);
            var folder = _openFolder;
            if (folder == null) { Rebuild(); return; }
            CloseFolder();
            if (AppsIn(folder).Count >= 2) OpenFolder(folder);
        };
        m.Items.Add(new Separator());
        m.Items.Add(mi);
    }
}
