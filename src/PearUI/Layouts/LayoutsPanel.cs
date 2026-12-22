using System.Windows;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.Shell;
using static PearUI.Automation.PanelParts;

namespace PearUI.Layouts;

/// <summary>Settings → Desktop: the saved window layouts.</summary>
internal static class LayoutsPanel
{
    public static FrameworkElement Create()
    {
        var panel = new StackPanel();
        var list = new StackPanel();
        panel.Children.Add(Label(Loc.T("WINDOW LAYOUTS")));
        panel.Children.Add(Card(list));
        panel.Children.Add(Hint(Loc.T("Put a layout back from the desktop's right-click menu or with a shortcut. When a display is missing, its windows go to the same part of the main one. Windows that are tiled automatically or run as administrator stay where they are. The names of the windows are saved in the settings file, to tell them apart.")));

        void Fill()
        {
            list.Children.Clear();
            int n = 0;
            foreach (var layout in WindowLayouts.All.ToList())
            {
                n++;
                string about = Loc.F("{0} windows", layout.Windows.Count) + (n <= 9 ? "  ·  " + Loc.T("Put back window layout " + n) : "");
                list.Children.Add(Row(layout.Name, about, Beside(
                    Button(Loc.T("Put Back"), async () => { var r = await WindowLayouts.Restore(layout); ShortcutToast.Show("", r.Message, longer: !r.Ok); }),
                    Button(Loc.T("Save Again"), () => WindowLayouts.SaveAgain(layout)),
                    Button(Loc.T("Rename"), () => WindowLayouts.Rename(layout, Window.GetWindow(panel))),
                    Button(Loc.T("Remove"), () => WindowLayouts.Remove(layout)))));
                list.Children.Add(Row(Loc.T("Start the apps that aren't open"), null, Switch(layout.StartMissing, Loc.T("Start the apps that aren't open"), on => WindowLayouts.StartMissing(layout, on))));
                list.Children.Add(new Separator());
            }
            list.Children.Add(Row(Loc.T("Save where the windows of this desktop are"), null, Button(Loc.T("Save…"), () => WindowLayouts.SaveNew(onlyThisScreen: false, Window.GetWindow(panel)))));
        }

        Keep(panel, Fill, a => WindowLayouts.Changed += a, a => WindowLayouts.Changed -= a);
        return panel;
    }
}
