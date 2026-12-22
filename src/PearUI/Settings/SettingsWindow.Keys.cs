using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Themes;

namespace PearUI.Settings;

/// <summary>Keyboard shortcuts, the keys of the Terminal, and hot corners.</summary>
public partial class SettingsWindow
{
    // ---------- keyboard shortcuts ----------
    private void BuildShortcuts()
    {
        ShortcutsList.Children.Clear();
        var list = S.Shortcuts ??= Shell.Shortcuts.Defaults();
        if (list.Count == 0)
            ShortcutsList.Children.Add(new TextBlock { Text = "No shortcuts yet. Add one to get started.", Style = (Style)FindResource("Hint"), Margin = new Thickness(2, 6, 2, 6) });

        foreach (var b in list.ToList())
        {
            if (ShortcutsList.Children.Count > 0) ShortcutsList.Children.Add(new Separator());

            var keys = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), MinWidth = 120, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = b.Keys, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center },
            };
            keys.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");

            string what = Shell.ShortcutActions.Describe(b);
            var label = new TextBlock { Text = what, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 12, 0), ToolTip = what };
            Grid.SetColumn(label, 1);

            var on = new CheckBox { IsChecked = b.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Turn this shortcut on or off", Margin = new Thickness(0, 0, 8, 0) };
            on.Click += (_, _) => { b.Enabled = on.IsChecked == true; Changed(); };
            Grid.SetColumn(on, 2);

            var edit = new Button { Content = "Edit", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 6, 0) };
            edit.Click += (_, _) => EditShortcut(b);
            Grid.SetColumn(edit, 3);
            var remove = new Button { Content = "Remove", Style = (Style)FindResource("FlatButton") };
            remove.Click += (_, _) => { S.Shortcuts.Remove(b); Changed(); BuildShortcuts(); };
            Grid.SetColumn(remove, 4);

            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(keys); row.Children.Add(label); row.Children.Add(on); row.Children.Add(edit); row.Children.Add(remove);
            ShortcutsList.Children.Add(row);
        }
    }

    /// <summary>A pill-shaped Dock: the value is cut down to half the plate's height, so it stays a capsule at any icon size.</summary>
    // ---------- terminal shortcuts ----------
    private void BuildTerminalKeys()
    {
        TerminalKeysList.Children.Clear();
        foreach (var def in Terminal.TerminalKeys.All)
        {
            if (TerminalKeysList.Children.Count > 0) TerminalKeysList.Children.Add(new Separator());
            string id = def.Id;
            string keys = Terminal.TerminalKeys.Get(id);

            var label = new TextBlock { Text = def.Title, VerticalAlignment = VerticalAlignment.Center };
            var chip = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), MinWidth = 130, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = keys, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center },
            };
            chip.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
            Grid.SetColumn(chip, 1);
            var change = new Button { Content = "Change…", Style = (Style)FindResource("FlatButton") };
            change.Click += (_, _) => ChangeTerminalKey(def);
            Grid.SetColumn(change, 2);

            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(label); row.Children.Add(chip); row.Children.Add(change);
            TerminalKeysList.Children.Add(row);
        }
    }

    /// <summary>Fills a corner's list: the actions, the recorded shortcut if there is one, and "Custom Shortcut…" to record a new one.</summary>
    private void FillHotCorner(ComboBox box, string value)
    {
        bool wasLoading = _loading;
        _loading = true;   // rebuilding the list must not count as a choice
        box.Items.Clear();
        bool custom = Shell.Features.IsKeys(value);
        string sel = Shell.Features.HotCornerActions.Contains(value) ? value : custom ? value : "None";
        foreach (var a in Shell.Features.HotCornerActions)
        {
            var item = new ComboBoxItem { Tag = a, Content = Loc.T(a) };
            box.Items.Add(item);
            if (a == sel) box.SelectedItem = item;
        }
        if (custom)
        {
            var current = new ComboBoxItem { Tag = value, Content = Loc.F("Shortcut: {0}", value[Shell.Features.KeysPrefix.Length..]) };
            box.Items.Add(current);
            box.SelectedItem = current;
        }
        box.Items.Add(new ComboBoxItem { Tag = "custom", Content = Loc.T("Custom Shortcut…") });
        _loading = wasLoading;
    }

    private void HotCornerPicked(ComboBox box, Func<string> get, Action<string> set)
    {
        if (_loading) return;
        string tag = (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "None";
        if (tag == "custom")
        {
            string now = get();
            var dialog = new KeyRecordDialog(Loc.T("Hot corner shortcut"), Shell.Features.IsKeys(now) ? now[Shell.Features.KeysPrefix.Length..] : "",
                keys => Shell.Shortcuts.IsSafe(keys) ? null : Loc.T("Add Ctrl, Alt, Shift or the Windows key (function keys can stand alone).")) { Owner = this };
            if (dialog.ShowDialog() != true) { FillHotCorner(box, now); return; }   // cancelled: keep what it was
            tag = Shell.Features.KeysPrefix + dialog.Result;
        }
        set(tag);
        FillHotCorner(box, tag);
        Changed();
    }

    private void ChangeTerminalKey(Terminal.TerminalKeys.Def def)
    {
        var dialog = new KeyRecordDialog(def.Title, Terminal.TerminalKeys.Get(def.Id), keys =>
        {
            if (!Shell.Shortcuts.IsSafe(keys)) return Loc.T("Add Ctrl, Alt, Shift or the Windows key (function keys can stand alone).");
            if (Shell.Shortcuts.IsTyping(keys)) return Loc.T("Shift with a letter or a sign is normal typing. Add Ctrl, Alt or the Windows key.");
            var other = Terminal.TerminalKeys.Conflict(def.Id, keys);
            return other == null ? null : $"\"{other.Title}\" already uses these keys.";
        }) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        Terminal.TerminalKeys.Set(def.Id, dialog.Result);
        Changed();
        BuildTerminalKeys();
    }

    private void ResetTerminalKeys_Click(object sender, RoutedEventArgs e)
    {
        Terminal.TerminalKeys.ResetAll();
        Changed();
        BuildTerminalKeys();
    }

    private void AddShortcut_Click(object sender, RoutedEventArgs e) => EditShortcut(null);

    private void EditShortcut(Shell.ShortcutBinding existing)
    {
        var dialog = new ShortcutDialog(existing, S.Shortcuts.Where(x => x != existing)) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (existing == null) S.Shortcuts.Add(dialog.Result);
        else { existing.Keys = dialog.Result.Keys; existing.Action = dialog.Result.Action; existing.Arg = dialog.Result.Arg; existing.App = dialog.Result.App; existing.Steps = dialog.Result.Steps; existing.Enabled = true; }
        Changed();
        BuildShortcuts();
    }

    private void ResetShortcuts_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Replace all your shortcuts with the defaults?", "PearUI", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        S.Shortcuts = Shell.Shortcuts.Defaults();
        Changed();
        BuildShortcuts();
    }
}
