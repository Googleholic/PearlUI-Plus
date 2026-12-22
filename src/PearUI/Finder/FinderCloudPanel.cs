using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>Finder's Cloud folders in Settings, on the General page: found ones on or off, renamed, taken off, or folders added.</summary>
internal static class FinderCloudPanel
{
    private static AppSettings S => SettingsStore.Current;

    public static FrameworkElement Create()
    {
        var rows = new StackPanel();

        var find = new CheckBox { IsChecked = S.FinderCloudFindOneDrive, VerticalAlignment = VerticalAlignment.Center };
        rows.Children.Add(Row(Loc.T("Show work OneDrive and SharePoint folders"), Loc.T("Found from OneDrive's own accounts, with the names OneDrive gives them."), find));
        rows.Children.Add(new Separator());

        var list = new StackPanel();
        rows.Children.Add(list);

        var add = Button(Loc.T("Add Folder…"));
        rows.Children.Add(Row(Loc.T("Add a folder to Cloud"), null, add));

        void Fill()
        {
            list.Children.Clear();
            foreach (var f in CloudFolders.Shown())
            {
                var name = new TextBox { Text = f.Name, Width = 220, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                void Commit() { if (name.Text.Trim() != f.Name) CloudFolders.Rename(f, name.Text); }
                name.LostKeyboardFocus += (_, _) => Commit();
                name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } };
                var remove = Button(Loc.T("Remove"));
                remove.Click += (_, _) => CloudFolders.Remove(f);
                list.Children.Add(Row(f.Found ? Loc.T("Found by OneDrive") : Loc.T("Added"), f.Path, name, remove));
                list.Children.Add(new Separator());
            }
            foreach (var f in CloudFolders.Hidden())
            {
                var show = Button(Loc.T("Show"));
                show.Click += (_, _) => CloudFolders.Restore(f);
                list.Children.Add(Row(f.Name, f.Path + " · " + Loc.T("removed"), show));
                list.Children.Add(new Separator());
            }
        }
        CloudFolders.Look();
        Fill();

        find.Click += (_, _) => { S.FinderCloudFindOneDrive = find.IsChecked == true; SettingsStore.Save(); };
        add.Click += async (_, _) =>
        {
            if (await Settings.Pick.Folder(Loc.T("Choose a folder for Cloud")) is { } folder) CloudFolders.Add(folder);
        };

        var label = new TextBlock { Text = Loc.T("FINDER CLOUD") };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var panel = new StackPanel { Children = { label, card } };

        void Changed() => panel.Dispatcher.BeginInvoke(() => { find.IsChecked = S.FinderCloudFindOneDrive; if (!list.IsKeyboardFocusWithin) Fill(); });
        panel.Loaded += (_, _) => { SettingsStore.Changed += Changed; Places.Changed += Changed; };
        panel.Unloaded += (_, _) => { SettingsStore.Changed -= Changed; Places.Changed -= Changed; };
        panel.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) { CloudFolders.Look(); Fill(); } };
        return panel;
    }

    private static Grid Row(string name, string sub, params FrameworkElement[] controls)
    {
        var grid = new Grid();
        grid.SetResourceReference(FrameworkElement.StyleProperty, "Row");
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        text.Children.Add(new TextBlock { Text = name });
        if (sub != null)
        {
            var small = new TextBlock { Text = sub, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            small.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
            text.Children.Add(small);
        }
        grid.Children.Add(text);
        foreach (var c in controls)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(c, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(c);
        }
        return grid;
    }

    private static Button Button(string text)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        return b;
    }
}
