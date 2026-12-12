using System.IO;
using System.Windows;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Tiling;

/// <summary>Automatic tiling in Settings, on the Desktop page.</summary>
internal static class TilingPanel
{
    private static AppSettings S => SettingsStore.Current;

    // Win+Alt with arrows and letters: Windows itself has nothing important there, and its own Win+arrows keep working.
    private static readonly (string Keys, string Action)[] Suggested =
    {
        ("Win+Alt+T", "tiling"), ("Win+Alt+L", "tiling-layout"), ("Win+Alt+F", "tile-float"), ("Win+Alt+Enter", "tile-main"),
        ("Win+Alt+Left", "tile-left"), ("Win+Alt+Right", "tile-right"), ("Win+Alt+Up", "tile-up"), ("Win+Alt+Down", "tile-down"),
        ("Win+Alt+Shift+Left", "tile-swap-left"), ("Win+Alt+Shift+Right", "tile-swap-right"),
        ("Win+Alt+Shift+Up", "tile-swap-up"), ("Win+Alt+Shift+Down", "tile-swap-down"),
        ("Win+Alt+=", "tile-grow"), ("Win+Alt+-", "tile-shrink"),
    };

    public static FrameworkElement Create()
    {
        var rows = new StackPanel();
        rows.Children.Add(Hint(Loc.T("Windows share the screen instead of overlapping. Each desktop and display has its own switch; these are for the desktop you are on."), new Thickness(0, 10, 0, 4)));

        var screens = Tiler.Screens().OrderBy(s => s.Bounds.X).ToList();
        var fill = new List<Action>();
        for (int i = 0; i < screens.Count; i++)
        {
            string id = screens[i].Id;
            var b = screens[i].Bounds;
            var layout = Combo(Tiler.NameOf(TileStyle.Main), Tiler.NameOf(TileStyle.Dwindle));
            var on = new CheckBox { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            bool filling = false;
            void Fill()
            {
                filling = true;
                layout.SelectedIndex = (int)Tiler.StyleOf(id);
                on.IsChecked = Tiler.IsOn(id);
                filling = false;
            }
            Fill();
            fill.Add(Fill);
            layout.SelectionChanged += (_, _) => { if (!filling) Tiler.SetStyle(id, (TileStyle)layout.SelectedIndex); };
            on.Click += (_, _) => Tiler.Set(id, on.IsChecked == true);
            string name = screens.Count == 1 ? Loc.T("Tile windows") : Loc.T("Display") + " " + (i + 1);
            rows.Children.Add(Row(name, b.W + " × " + b.H, layout, on));
            rows.Children.Add(new Separator());
        }

        int[] gaps = { 0, 4, 8, 12, 16, 24, 32 };
        var gap = Combo(gaps.Select(g => g == 0 ? Loc.T("None") : g + " px").ToArray());
        gap.SelectedIndex = Array.IndexOf(gaps, gaps.MinBy(g => Math.Abs(g - S.TilingGap)));
        gap.SelectionChanged += (_, _) => { S.TilingGap = gaps[gap.SelectedIndex]; SettingsStore.Save(); };
        rows.Children.Add(Row(Loc.T("Space between windows"), null, gap));
        rows.Children.Add(new Separator());

        var apps = Button(Loc.T("Choose…"));
        var appsRow = Row(Loc.T("Apps that always float"), "", apps);
        var names = (TextBlock)appsRow.Tag;
        void ShowApps()
        {
            names.Text = string.Join(", ", (S.TilingFloatingApps ?? new()).Select(a => Path.GetFileNameWithoutExtension(a)));
            names.Visibility = names.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowApps();
        apps.Click += (_, _) =>
        {
            var at = apps.PointToScreen(new Point(0, apps.ActualHeight + 4));
            new GlassMenu(AppEntries(ShowApps)).ShowAt((int)at.X, (int)at.Y);
        };
        rows.Children.Add(appsRow);
        rows.Children.Add(new Separator());

        var add = Button(Loc.T("Add suggested"));
        var keysRow = Row(Loc.T("Keyboard shortcuts"), "", add);
        var keys = (TextBlock)keysRow.Tag;
        void ShowKeys()
        {
            var mine = (S.Shortcuts ?? new()).Where(b => b.Action.StartsWith("tile-") || b.Action.StartsWith("tiling")).ToList();
            add.Visibility = Missing().Any() ? Visibility.Visible : Visibility.Collapsed;
            keys.Text = mine.Count == 0 ? Loc.T("Win+Alt with the arrow keys to go to a window, with Shift to swap, and T, F, L, Enter, + and −.")
                                        : Loc.T("Change them on the Shortcuts page.");
        }
        ShowKeys();
        add.Click += (_, _) =>
        {
            foreach (var (k, action) in Missing().ToList()) (S.Shortcuts ??= new()).Add(new ShortcutBinding { Keys = k, Action = action });
            SettingsStore.Save();
            ShowKeys();
        };
        rows.Children.Add(keysRow);

        var label = new TextBlock { Text = Loc.T("TILING") };
        label.SetResourceReference(FrameworkElement.StyleProperty, "GroupLabel");
        var card = new Border { Child = rows };
        card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        var panel = new StackPanel { Children = { label, card } };

        // Another desktop came to the front, or a shortcut switched it, while this was open.
        void Refresh() { foreach (var f in fill) f(); }
        panel.IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) { Refresh(); ShowKeys(); } };
        panel.Loaded += (_, _) => { DesktopState.Changed += Refresh; Tiler.Changed += Refresh; };
        panel.Unloaded += (_, _) => { DesktopState.Changed -= Refresh; Tiler.Changed -= Refresh; };
        return panel;
    }

    /// <summary>The suggested keys whose action has no key yet, and that are not used for something else.</summary>
    private static IEnumerable<(string Keys, string Action)> Missing()
    {
        var list = S.Shortcuts ?? new();
        static (KeyMods, int) Parse(string keys) => Shortcuts.TryParse(keys, out var mods, out int vk) ? (mods, vk) : default;
        var used = list.Select(b => Parse(b.Keys)).ToHashSet();
        return Suggested.Where(s => list.All(b => b.Action != s.Action) && !used.Contains(Parse(s.Keys)));
    }

    /// <summary>The programs that are open, and the ones chosen before.</summary>
    private static List<GlassMenu.Entry> AppEntries(Action changed)
    {
        var chosen = S.TilingFloatingApps ??= new();
        var open = WindowTracker.Instance.Apps.Where(a => a.ExePath != null).Select(a => (a.Name, File: Path.GetFileName(a.ExePath)))
            .DistinctBy(a => a.File.ToLowerInvariant()).ToList();
        var all = open.Concat(chosen.Where(c => !open.Any(o => TileRules.SameApp(c, o.File))).Select(c => (Name: Path.GetFileNameWithoutExtension(c), File: c)));
        return all.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(a =>
        {
            bool isOn = chosen.Any(c => TileRules.SameApp(c, a.File));
            return new GlassMenu.Entry(a.Name, Checked: isOn, Action: () =>
            {
                if (isOn) chosen.RemoveAll(c => TileRules.SameApp(c, a.File)); else chosen.Add(a.File);
                SettingsStore.Save();
                changed();
            });
        }).ToList();
    }

    // ---------- parts ----------

    /// <summary>A name with something smaller under it, and controls on the right. The Tag is the smaller text.</summary>
    private static Grid Row(string name, string sub, params FrameworkElement[] controls)
    {
        var grid = new Grid();
        grid.SetResourceReference(FrameworkElement.StyleProperty, "Row");
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 12, 6) };
        text.Children.Add(new TextBlock { Text = name });
        if (sub != null)
        {
            var small = Hint(sub, new Thickness(0, 1, 0, 0));
            text.Children.Add(small);
            grid.Tag = small;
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

    private static TextBlock Hint(string text, Thickness margin)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        t.Margin = margin;
        return t;
    }

    private static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { VerticalAlignment = VerticalAlignment.Center };
        c.SetResourceReference(FrameworkElement.StyleProperty, "MacCombo");
        foreach (var i in items) c.Items.Add(new ComboBoxItem { Content = i });
        return c;
    }

    private static Button Button(string text)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
        return b;
    }
}
