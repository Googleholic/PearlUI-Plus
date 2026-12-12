using System.Windows;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.Shell;
using PearUI.Workspaces;

namespace PearUI.MenuBar;

/// <summary>The workspace in front, in the menu bar. Not there until the first workspace has been used.</summary>
public partial class MenuBarWindow
{
    private Button _workspaceButton;

    private Button MakeWorkspaceButton()
    {
        var icon = new GlassIcon { Size = 16 };
        var name = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(icon);
        line.Children.Add(name);
        _workspaceButton = new Button { Style = (Style)FindResource("BarButton"), Content = line };
        _workspaceButton.Click += Workspaces_Click;

        void Show()
        {
            var here = WorkspaceManager.Here;
            _workspaceButton.Visibility = WorkspaceManager.Engine.InUse ? Visibility.Visible : Visibility.Collapsed;
            icon.Text = here?.Glyph ?? WorkspaceLook.Plain;
            name.Text = here?.Name ?? "";
            name.Margin = new Thickness(here == null ? 0 : 6, 0, 0, 0);
            _workspaceButton.ToolTip = here?.Name ?? Loc.T("Workspaces");
        }
        void Update() { Show(); UpdateOverflowButton(); }
        Show();
        WorkspaceManager.Changed += Update;
        Closed += (_, _) => WorkspaceManager.Changed -= Update;
        return _workspaceButton;
    }

    private void Workspaces_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(_workspaceButton, () => new WorkspacesPopup());
}
