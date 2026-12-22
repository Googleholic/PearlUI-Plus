using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>Finder's extras in Settings, on the General page.</summary>
internal static class FinderExtrasPanel
{
    private static AppSettings S => SettingsStore.Current;

    public static FrameworkElement Create()
    {
        var rows = new StackPanel();
        var sizes = Switch(() => S.FinderFolderSizes, on => S.FinderFolderSizes = on);
        rows.Children.Add(Row(Loc.T("Show folder sizes"), Loc.T("In the list view, worked out in the background. Not on cloud and network drives."), sizes));
        rows.Children.Add(new Separator());
        var git = Switch(() => S.FinderGit, on => S.FinderGit = on);
        var gitRow = Row(Loc.T("Show Git status"), Loc.T("The branch and marks on changed files, for folders in a Git repository. It only reads."), git);
        rows.Children.Add(gitRow);
        LookForGit();
        rows.Children.Add(new Separator());
        var tidy = Switch(() => S.FinderTidySuggest, on => S.FinderTidySuggest = on);
        rows.Children.Add(Row(Loc.T("Suggest tidying Downloads"), Loc.T("At most once a week, when Finder shows the Downloads folder. Nothing is moved unless you choose to."), tidy));

        var label = new TextBlock { Text = Loc.T("FINDER EXTRAS") };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var panel = new StackPanel { Children = { label, card } };

        // The switch does nothing without git, so it can't be used then.
        async void LookForGit()
        {
            if (await Task.Run(GitRunner.Exe) != null) return;
            git.IsEnabled = false;
            ((TextBlock)((StackPanel)gitRow.Children[0]).Children[1]).Text = Loc.T("Git isn't installed.");
        }

        void Changed() => panel.Dispatcher.BeginInvoke(() => (sizes.IsChecked, git.IsChecked, tidy.IsChecked) = (S.FinderFolderSizes, S.FinderGit, S.FinderTidySuggest));
        panel.Loaded += (_, _) => SettingsStore.Changed += Changed;
        panel.Unloaded += (_, _) => SettingsStore.Changed -= Changed;
        return panel;
    }

    private static CheckBox Switch(Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { IsChecked = get(), VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => { set(box.IsChecked == true); SettingsStore.Save(); };
        return box;
    }

    private static Grid Row(string name, string sub, FrameworkElement control)
    {
        var grid = new Grid();
        grid.SetResourceReference(FrameworkElement.StyleProperty, "Row");
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        text.Children.Add(new TextBlock { Text = name });
        var small = new TextBlock { Text = sub, Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap };
        small.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        text.Children.Add(small);
        grid.Children.Add(text);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }
}
