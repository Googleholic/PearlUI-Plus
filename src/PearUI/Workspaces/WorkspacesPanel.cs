using System.Windows;
using System.Windows.Controls;
using PearUI.ControlCenter;
using PearUI.Core;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Workspaces;

/// <summary>Settings, Desktop page: the switch, and the workspaces to edit.</summary>
internal static class WorkspacesPanel
{
    public static FrameworkElement Create()
    {
        var root = new StackPanel();
        var label = new TextBlock { Text = Loc.T("WORKSPACES") };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        root.Children.Add(label);

        var body = new StackPanel();
        var card = new Border { Child = body };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        root.Children.Add(card);

        var on = new CheckBox { Content = Loc.T("Workspaces: focus modes with a desktop, wallpaper and Dock of their own"), IsChecked = SettingsStore.Current.WorkspacesEnabled, Margin = new Thickness(0, 9, 0, 9) };
        on.Click += (_, _) => WorkspaceManager.Engine.SetEnabled(on.IsChecked == true);
        body.Children.Add(on);

        var list = new StackPanel { Margin = new Thickness(-8, 0, -8, 0) };
        body.Children.Add(list);
        var hint = new TextBlock { Text = Loc.T("Win+Alt+1 to 9 goes to a workspace; with Shift, the window in front comes along. These shortcuts start, and your desktops change, only once you use one.") };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        hint.Margin = new Thickness(0, 6, 0, 8);
        body.Children.Add(hint);

        void Show()
        {
            list.Children.Clear();
            foreach (var mode in WorkspaceManager.All)
            {
                var line = new DockPanel();
                var plate = WorkspaceUi.Plate(mode, 24);
                DockPanel.SetDock(plate, Side.Left);
                line.Children.Add(plate);
                var go = new TextBlock { Text = "", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };
                go.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
                DockPanel.SetDock(go, Side.Right);
                line.Children.Add(go);
                line.Children.Add(new TextBlock { Text = mode.Name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
                list.Children.Add(WorkspaceUi.Row(line, () => FocusEditor.Edit(mode), 36));
            }
            list.Children.Add(WorkspaceUi.Row(new TextBlock { Text = Loc.T("New Workspace…"), VerticalAlignment = VerticalAlignment.Center }, () => FocusEditor.Edit(null), 36));
        }
        Show();
        root.Loaded += (_, _) => { WorkspaceManager.Changed -= Show; WorkspaceManager.Changed += Show; };
        root.Unloaded += (_, _) => WorkspaceManager.Changed -= Show;
        return root;
    }
}
