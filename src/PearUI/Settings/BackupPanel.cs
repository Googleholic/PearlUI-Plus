using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Settings;

/// <summary>Settings backup on the General page: the daily copies, and one file to take along. What an import changes is shown before it happens.</summary>
internal static class BackupPanel
{
    private static AppSettings S => SettingsStore.Current;

    public static FrameworkElement Create()
    {
        var rows = new StackPanel();
        var daily = new CheckBox { Content = Loc.T("Keep a copy for each day the settings change"), IsChecked = S.DailySettingsCopy };
        daily.Click += (_, _) => { S.DailySettingsCopy = daily.IsChecked == true; SettingsStore.Save(); };
        rows.Children.Add(daily);
        rows.Children.Add(Hint(Loc.T("The copies stay on this PC for two weeks.")));

        var copies = new ComboBox { MinWidth = 220, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetName(copies, Loc.T("Copies of the settings"));
        var restore = Button(Loc.T("Restore…"));
        rows.Children.Add(Line(copies, restore));
        rows.Children.Add(new Separator());

        var export = Button(Loc.T("Export…"));
        var import = Button(Loc.T("Import…"));
        rows.Children.Add(Hint(Loc.T("One file with your settings and Finder tags, to take to another PC. The names of your apps and folders are in it.")));
        var secrets = new CheckBox { Content = Loc.T("Also export passwords and keys") };
        rows.Children.Add(secrets);
        rows.Children.Add(Hint(Loc.T("Anyone who has the file can read them.")));
        rows.Children.Add(Line(export, import));

        var status = Hint("");
        status.Visibility = Visibility.Collapsed;
        rows.Children.Add(status);
        var ask = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        rows.Children.Add(ask);

        void Say(string text) { status.Text = text; status.Visibility = Visibility.Visible; ask.Visibility = Visibility.Collapsed; }

        void Fill()
        {
            copies.Items.Clear();
            try
            {
                foreach (var c in SettingsBackup.Copies(SettingsStore.Folder))
                    copies.Items.Add(new ComboBoxItem { Content = c.Made.ToString("g") + (c.BeforeChange ? " · " + Loc.T("before an import or restore") : ""), Tag = c.Path });
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            copies.SelectedIndex = copies.Items.Count > 0 ? 0 : -1;
            copies.IsEnabled = restore.IsEnabled = copies.Items.Count > 0;
        }

        void Ask(string what, IEnumerable<FrameworkElement> details, string yes, Action act)
        {
            status.Visibility = Visibility.Collapsed;
            ask.Children.Clear();
            ask.Children.Add(new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap });
            foreach (var d in details) ask.Children.Add(d);
            var go = Button(yes, "AccentButton");
            var cancel = Button(Loc.T("Cancel"));
            cancel.Click += (_, _) => ask.Visibility = Visibility.Collapsed;
            go.Click += (_, _) =>
            {
                go.IsEnabled = false;
                try { act(); }
                catch (Exception ex)
                {
                    ErrorLog.Note(ex);
                    SettingsStore.Load();   // saves again
                    Say(Loc.T("The settings could not be replaced."));
                    return;
                }
                App.Instance.Restart();
                // Still here a while later: it could not start again, so go on with the new settings and keep saving them.
                var stayed = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                stayed.Tick += (_, _) => { stayed.Stop(); SettingsStore.Load(); };
                stayed.Start();
            };
            ask.Children.Add(Line(go, cancel));
            ask.Visibility = Visibility.Visible;
            ask.BringIntoView();
        }

        restore.Click += (_, _) =>
        {
            if (copies.SelectedItem is not ComboBoxItem { Tag: string path } chosen) return;
            Ask(Loc.F("Go back to the settings of {0}? PearUI first makes a copy of the ones you have now, then starts again.", chosen.Content),
                Array.Empty<FrameworkElement>(), Loc.T("Restore and Restart"), () => SettingsCopies.Restore(path));
        };

        export.Click += async (_, _) =>
        {
            bool with = secrets.IsChecked == true;
            try
            {
                string path = await WpfThread.Run(() =>
                {
                    var d = new Microsoft.Win32.SaveFileDialog { FileName = "PearlUI+" + SettingsBackup.Extension, DefaultExt = SettingsBackup.Extension, Filter = Filter };
                    return d.ShowDialog() == true ? d.FileName : null;
                });
                if (path == null) return;
                int left = await Task.Run(() =>
                {
                    string text = SettingsBackup.Export(Now(), Text("finder-tags.json"), with, out int n);
                    File.WriteAllText(path, text);
                    return n;
                });
                Say(left == 0 ? Loc.T("Exported.") : Loc.F("Exported. Passwords and keys left out: {0}.", left));
            }
            catch (Exception ex) { ErrorLog.Note(ex); Say(Loc.T("The file could not be saved.")); }
        };

        import.Click += async (_, _) =>
        {
            if (await Pick.File(Loc.T("Import…"), Filter) is not { } path) return;
            SettingsBackup.Import found;
            try { found = await Task.Run(() => SettingsBackup.Read(File.ReadAllText(path), Now())); }
            catch (Exception ex)
            {
                if (ex is not FormatException) ErrorLog.Note(ex);
                Say(Loc.T("This is not a settings file, or a newer version of PearUI made it."));
                return;
            }
            if (found.Changes.Count == 0 && found.Tags == null) { Say(Loc.T("The settings in this file are the ones you have.")); return; }

            var details = new List<FrameworkElement> { List(found.Changes.Select(c => $"{c.Name}: {Loc.T(c.From)} → {Loc.T(c.To)}")) };
            if (found.Commands.Count > 0)
            {
                details.Add(new TextBlock { Text = Loc.T("The file also brings search actions that open or run these. Import it only if you know who made it."), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
                details.Add(List(found.Commands));
            }
            Ask(Loc.F("Settings that change: {0}. PearUI first makes a copy of the ones you have now, then starts again.", found.Changes.Count),
                details, Loc.T("Import and Restart"), () => SettingsCopies.Import(found));
        };

        var label = new TextBlock { Text = Loc.T("SETTINGS BACKUP") };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var panel = new StackPanel { Children = { label, card } };

        void Changed() => panel.Dispatcher.BeginInvoke(() => daily.IsChecked = S.DailySettingsCopy);
        panel.Loaded += (_, _) => SettingsStore.Changed += Changed;
        panel.Unloaded += (_, _) => SettingsStore.Changed -= Changed;
        panel.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) Fill(); };
        Fill();
        return panel;
    }

    private static string Filter => "PearlUI+|*" + SettingsBackup.Extension;

    private static string Now() { SettingsStore.Flush(); return Text("settings.json") ?? throw new FileNotFoundException("settings.json"); }

    private static string Text(string name)
    {
        string path = Path.Combine(SettingsStore.Folder, name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static TextBlock Hint(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        return t;
    }

    private static ScrollViewer List(IEnumerable<string> lines) => new()
    {
        MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 6),
        Content = Hint(string.Join(Environment.NewLine, lines)),
    };

    private static StackPanel Line(params FrameworkElement[] controls)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var c in controls) line.Children.Add(c);
        return line;
    }

    private static Button Button(string text, string style = "FlatButton")
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        return b;
    }
}
