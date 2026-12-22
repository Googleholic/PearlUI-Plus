using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Settings;

namespace PearUI.Launcher;

/// <summary>Settings → Search: which drives and cloud folders are searched, which folders are left alone, the web search engine and Claude.</summary>
internal static class SearchPlacesPanel
{
    private static AppSettings S => SettingsStore.Current;

    public static FrameworkElement Create()
    {
        var panel = new StackPanel();

        // ---- where files are looked for ----
        var places = new StackPanel();
        var alone = new StackPanel();
        panel.Children.Add(Label(Loc.T("SEARCH FOR FILES IN")));
        panel.Children.Add(Styled(new Border { Child = places }, "Card"));
        panel.Children.Add(Hint(Loc.T("Drives that Windows Search does not cover in full get an index of PearlUI+'s own: only the names, kept in memory, made once after a start and then kept up to date as files change. Build output, packages, caches and installed programs are left out.")));
        panel.Children.Add(Label(Loc.T("FOLDERS LEFT ALONE")));
        panel.Children.Add(Styled(new Border { Child = alone }, "Card"));

        void FillPlaces()
        {
            places.Children.Clear();
            foreach (var p in FileSearch.Places)
            {
                if (places.Children.Count > 0) places.Children.Add(new Separator());
                var on = Switch(p.On, p.Name);
                on.Click += (_, _) =>
                {
                    PlaceChoice.Set(S.SearchPlacesOn ??= new(), S.SearchPlacesOff ??= new(), p.Path, p.Far, on.IsChecked == true);
                    SettingsStore.Save();
                };
                places.Children.Add(Row(p.Name, About(p), on));
            }
            if (places.Children.Count == 0) places.Children.Add(Row(Loc.T(S.LauncherSearchFiles ? "Looking for drives…" : "Searching for files is off."), null));
        }

        void FillAlone()
        {
            alone.Children.Clear();
            foreach (string folder in (S.SearchLeaveAlone ?? new()).ToList())
            {
                var remove = Button(Loc.T("Remove"));
                remove.Click += (_, _) => { S.SearchLeaveAlone.Remove(folder); SettingsStore.Save(); };
                alone.Children.Add(Row(folder, null, remove));
                alone.Children.Add(new Separator());
            }
            var add = Button(Loc.T("Add Folder…"));
            add.Click += async (_, _) =>
            {
                add.IsEnabled = false;
                string folder = await Pick.Folder(Loc.T("Choose a folder to leave out of search"));
                add.IsEnabled = true;
                if (folder == null || (S.SearchLeaveAlone ??= new()).Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
                S.SearchLeaveAlone.Add(folder);
                SettingsStore.Save();
            };
            alone.Children.Add(Row(Loc.T("Leave out another folder"), null, add));
        }

        // ---- the web ----
        var engine = new ComboBox { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
        Styled(engine, "MacCombo");
        foreach (string name in WebSearch.Engines.Select(e => e.Name).Append(WebSearch.Custom))
        {
            var item = new ComboBoxItem { Content = name == WebSearch.Custom ? Loc.T("Another address") : name, Tag = name };
            engine.Items.Add(item);
            if (name == S.SearchEngine) engine.SelectedItem = item;
        }
        if (engine.SelectedItem == null) engine.SelectedIndex = 0;
        System.Windows.Automation.AutomationProperties.SetName(engine, Loc.T("Search the web with"));
        var address = new TextBox { Text = S.SearchEngineAddress, Width = 300, VerticalAlignment = VerticalAlignment.Center };
        var addressRow = Row(Loc.T("Address"), Loc.T("With {q} where the words go"), address);
        void ShowAddress() => addressRow.Visibility = S.SearchEngine == WebSearch.Custom ? Visibility.Visible : Visibility.Collapsed;
        engine.SelectionChanged += (_, _) =>
        {
            S.SearchEngine = (string)((ComboBoxItem)engine.SelectedItem).Tag;
            SettingsStore.Save(raiseEvent: false);
            ShowAddress();
        };
        void KeepAddress()
        {
            string typed = address.Text.Trim();
            bool works = typed.Length == 0 || WebSearch.Works(typed);
            address.ToolTip = works ? null : Loc.T("This is not a web address with {q} in it, so Google is used.");
            address.SetResourceReference(Control.ForegroundProperty, works ? "Brush.Text" : "Brush.SecondaryText");
            if (typed == S.SearchEngineAddress) return;
            S.SearchEngineAddress = typed;
            SettingsStore.Save(raiseEvent: false);
        }
        address.LostKeyboardFocus += (_, _) => KeepAddress();
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter) KeepAddress(); };
        ShowAddress();
        panel.Children.Add(Label(Loc.T("WEB AND CLAUDE")));
        var web = new StackPanel();
        web.Children.Add(Row(Loc.T("Search the web with"), null, engine));
        web.Children.Add(addressRow);
        web.Children.Add(new Separator());
        var claude = Switch(S.ClaudeActions, Loc.T("Start Claude Here"));
        claude.Click += (_, _) => { S.ClaudeActions = claude.IsChecked == true; SettingsStore.Save(raiseEvent: false); };
        var claudeRow = Row(Loc.T("Start Claude Here"), "", claude, out var claudeAbout);
        web.Children.Add(claudeRow);
        void ShowClaude()
        {
            claude.IsEnabled = AskClaude.Installed;
            claudeAbout.Text = Loc.T(AskClaude.Installed ? "In Finder's right-click menu and in search: a folder starts a Claude Code session there, and “claude” with a question starts a chat." : "The Claude app is not installed.");
        }
        ShowClaude();
        web.Children.Add(new Separator());
        var bookmarks = Switch(S.SearchBookmarks, Loc.T("Browser bookmarks"));
        bookmarks.Click += (_, _) => { S.SearchBookmarks = bookmarks.IsChecked == true; SettingsStore.Save(raiseEvent: false); };
        web.Children.Add(Row(Loc.T("Browser bookmarks"), Loc.T("From Chrome, Edge, Brave, Vivaldi, Opera and Chromium. Only their bookmark files are read, never the history or passwords, and nothing leaves this PC."), bookmarks));
        panel.Children.Add(Styled(new Border { Child = web }, "Card"));

        void Fill() => panel.Dispatcher.BeginInvoke(() => { FillPlaces(); FillAlone(); });
        FillPlaces();
        FillAlone();
        panel.Loaded += (_, _) => { FileSearch.Changed -= Fill; FileSearch.Changed += Fill; SettingsStore.Changed -= Fill; SettingsStore.Changed += Fill; FileSearch.Wake(); Fill(); ShowClaude(); };
        panel.Unloaded += (_, _) => { FileSearch.Changed -= Fill; SettingsStore.Changed -= Fill; };
        return panel;
    }

    private static string About(FileSearch.Place p) =>
        !p.On ? Loc.T(p.Far ? "Not searched. In the cloud or on the network: turn it on to read its names." : "Not searched")
        : p.Windows ? Loc.T("From the Windows Search index")
        : p.Own == null ? null
        : p.Own.Building ? Loc.F("Going through it… {0} names so far", p.Own.Count.ToString("N0"))
        : !p.Own.Ready ? Loc.T("Can't be read at the moment")
        : p.Own.Watched ? Loc.F("{0} names", p.Own.Count.ToString("N0"))
        : Loc.F("{0} names, as they were when PearlUI+ started", p.Own.Count.ToString("N0"));

    // ---------- parts ----------
    private static T Styled<T>(T e, string style) where T : FrameworkElement { e.SetResourceReference(FrameworkElement.StyleProperty, style); return e; }
    private static TextBlock Label(string text) => Styled(new TextBlock { Text = text }, "GroupLabel");
    private static TextBlock Hint(string text) { var t = Styled(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, "Hint"); t.Margin = new Thickness(4, 8, 0, 0); return t; }
    private static Button Button(string text) => Styled(new Button { Content = text, VerticalAlignment = VerticalAlignment.Center }, "FlatButton");

    private static CheckBox Switch(bool on, string name)
    {
        var s = Styled(new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center }, "Switch");
        System.Windows.Automation.AutomationProperties.SetName(s, name);
        return s;
    }

    private static Grid Row(string name, string about, FrameworkElement control = null) => Row(name, about, control, out _);

    private static Grid Row(string name, string about, FrameworkElement control, out TextBlock hint)
    {
        hint = null;
        var grid = Styled(new Grid(), "Row");
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (about != null) text.Children.Add(hint = Styled(new TextBlock { Text = about, Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap }, "Hint"));
        grid.Children.Add(text);
        if (control != null) { Grid.SetColumn(control, 1); grid.Children.Add(control); }
        return grid;
    }
}
