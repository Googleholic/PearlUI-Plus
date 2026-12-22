using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// Tabs. There is one list of files; a tab is what has to be remembered to show its folder again, its files included, so switching is instant
/// and the folder is read again behind it. With one tab there is no tab bar.
/// </summary>
internal sealed partial class FinderWindow
{
    private sealed class Tab
    {
        public string Path;
        public List<string> History = new();
        public int At;
        public View View;
        public string SortKey = "Name";
        public bool SortAsc = true;
        public List<FinderItem> Items;
        public List<string> Selected = new();
        public double Scroll;
    }

    private readonly List<Tab> _tabs = new() { new Tab() };
    private int _tab;
    private string _shownPath;   // whose files are in the list now
    private readonly Border _tabBar = new() { Height = 30, Margin = new Thickness(12, 0, 12, 6), Padding = new Thickness(2), CornerRadius = new CornerRadius(15), Visibility = Visibility.Collapsed };
    private string NewTabPath => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string PlaceName(string path) =>
        path == ThisPc ? Loc.T("This PC") : path == TrashPath ? Loc.T("Recycle Bin")
        : FinderTags.TagOf(path) is var tag and >= 0 ? Loc.T(FinderTags.Book.NameOf(tag))
        : Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path.TrimEnd('\\');

    private void KeepTab()
    {
        var t = _tabs[_tab];
        t.Path = _path; t.History = _history.ToList(); t.At = _at; t.View = CurrentView; t.SortKey = _sortKey; t.SortAsc = _sortAsc;
        t.Items = _columns ? null : _items.ToList();
        t.Selected = Selected.Select(i => i.Path).ToList();
        t.Scroll = ScrollOf(_list)?.VerticalOffset ?? 0;
    }

    private void OpenTab(string path, bool show)
    {
        KeepTab();
        _tabs.Insert(_tab + 1, new Tab { Path = path, History = { path }, View = ViewFor(path) });
        if (show) ShowTab(_tab + 1, keep: false); else BuildTabs();
    }

    private void ShowTab(int index, bool keep = true)
    {
        if (keep) KeepTab();
        _tab = index;
        var t = _tabs[index];
        int visit = ++_visit;
        if (!IsSpecial(t.Path)) CheckTab(t.Path, visit);
        _history.Clear(); _history.AddRange(t.History); _at = t.At;
        _path = t.Path;
        _waiting = null;
        _sortKey = t.SortKey; _sortAsc = t.SortAsc;
        _loadId++;   // whatever the other tab was still reading is not for this one
        _selectAfter = null;
        _selectMany = null;
        _search.Text = "";
        StopWatching();
        _quiet = true;
        _items.ReplaceAll(t.Items ?? new());
        _shownPath = t.Items == null ? null : _path;
        _quiet = false;
        ApplySort();
        ShowView(t.View);
        if (!_columns)
        {
            var chosen = new HashSet<string>(t.Selected, StringComparer.OrdinalIgnoreCase);
            if (chosen.Count > 0) _list.Select(_items.Where(i => chosen.Contains(i.Path)));
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollOf(_list)?.ScrollToVerticalOffset(t.Scroll));
            Watch(_path);
            Reload();
        }
        ShowPlace();
        BuildTabs();
        FocusFiles();
    }

    private void CloseTab(int index)
    {
        if (_tabs.Count == 1) { Close(); return; }
        _tabs.RemoveAt(index);
        if (index == _tab) ShowTab(Math.Min(index, _tabs.Count - 1), keep: false);
        else { if (index < _tab) _tab--; BuildTabs(); }
    }

    private void StepTab(int by) { if (_tabs.Count > 1) ShowTab((_tab + by + _tabs.Count) % _tabs.Count); }

    private void BuildTabs()
    {
        _tabBar.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _tabBar.Child = null;
        if (_tabs.Count < 2) return;
        _tabBar.Background = InkBrush(Dark ? 0.07 : 0.05);
        var row = new Grid();
        for (int i = 0; i < _tabs.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pill = TabPill(i);
            Grid.SetColumn(pill, i);
            row.Children.Add(pill);
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var plus = ToolButton("\uE710", Loc.T("New Tab (Ctrl+T)"), () => OpenTab(NewTabPath, true));
        ((TextBlock)plus.Child).FontSize = 11;
        Grid.SetColumn(plus, _tabs.Count);
        row.Children.Add(plus);
        _tabBar.Child = row;
    }

    private Border TabPill(int index)
    {
        bool current = index == _tab;
        string path = current ? _path : _tabs[index].Path;
        var name = new TextBlock { Text = PlaceName(path), FontSize = 12, Opacity = current ? 1 : 0.65, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 26, 0), IsHitTestVisible = false };
        var cross = new TextBlock { Text = "\uE711", FontSize = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        cross.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        var close = new Border { Child = cross, Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(5, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Visibility = Visibility.Hidden, ToolTip = Loc.T("Close Tab (Ctrl+W)") };
        close.MouseEnter += (_, _) => close.Background = InkBrush(0.15);
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTab(index); };
        var body = new Grid();
        body.Children.Add(name);
        body.Children.Add(close);
        var rest = current ? InkBrush(Dark ? 0.16 : 0.11) : Brushes.Transparent;
        var pill = new Border { Child = body, CornerRadius = new CornerRadius(13), Background = rest, AllowDrop = true, Tag = "nodrag", ToolTip = IsSpecial(path) ? null : path };
        pill.MouseEnter += (_, _) => { close.Visibility = Visibility.Visible; if (!current) pill.Background = InkBrush(0.06); };
        pill.MouseLeave += (_, _) => { close.Visibility = Visibility.Hidden; pill.Background = rest; };
        pill.MouseLeftButtonUp += (_, _) => { if (!current) ShowTab(index); };
        pill.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(index); } };

        // Files dropped on a tab go into its folder; held over it for a moment, the tab opens so they can be dropped inside.
        var spring = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        spring.Tick += (_, _) => { spring.Stop(); if (index < _tabs.Count && index != _tab) ShowTab(index); };
        pill.DragEnter += (_, _) => { pill.Background = InkBrush(0.22); if (!current) spring.Start(); };
        pill.DragLeave += (_, _) => { pill.Background = rest; spring.Stop(); };
        pill.Unloaded += (_, _) => spring.Stop();
        pill.DragOver += (_, e) => { e.Effects = DropEffect(e, path); e.Handled = true; };
        pill.Drop += (_, e) => { spring.Stop(); pill.Background = rest; e.Handled = true; DropInto(e, path); };
        return pill;
    }

    // ---------------------------------------------------------------- dropping files somewhere
    /// <summary>The folders in the sidebar take files, and open in a new tab with the middle button.</summary>
    private void WireSidebar()
    {
        foreach (var (row, path, _) in _sidebarRows)
        {
            row.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; OpenTab(path, show: false); } };
            if (IsSpecial(path)) continue;
            row.AllowDrop = true;
            row.DragEnter += (_, _) => row.Background = InkBrush(0.22);
            row.DragLeave += (_, _) => row.Background = IsCurrent(path) ? InkBrush(0.13) : Brushes.Transparent;
            row.DragOver += (_, e) => { e.Effects = DropEffect(e, path); e.Handled = true; };
            row.Drop += (_, e) => { e.Handled = true; row.Background = IsCurrent(path) ? InkBrush(0.13) : Brushes.Transparent; DropInto(e, path); };
        }
    }

    private static DragDropEffects DropEffect(DragEventArgs e, string folder) =>
        IsSpecial(folder) || !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
        : (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;

    /// <summary>Copies the dropped files into a folder; with Shift they are moved. Windows does the work and shows how far it is.</summary>
    private async void DropInto(DragEventArgs e, string folder)
    {
        if (DropEffect(e, folder) is var effect && effect == DragDropEffects.None || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        string target = folder.TrimEnd('\\');
        files = files.Where(f => !string.Equals(Path.GetDirectoryName(f)?.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)   // already there
                              && !string.Equals(f.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (files.Length == 0) return;
        try
        {
            if (effect == DragDropEffects.Move)
            {
                await Native.FileOps.MoveAsync(files, folder);
                AfterMove(files, folder);
            }
            else await Native.FileOps.CopyAsync(files, folder);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        Reload();
    }

    /// <summary>Tags follow what was moved. Windows does not say what the user answered to its questions, so the disk is asked.</summary>
    private async void AfterMove(string[] files, string folder)
    {
        _undo.Clear();
        var tagged = files.Where(FinderTags.Book.HasAny).ToList();
        if (tagged.Count == 0) return;
        try
        {
            var moved = await Disk.Ask(folder, () => tagged.Where(f => !Exists(f) && Exists(Path.Combine(folder, Path.GetFileName(f.TrimEnd('\\'))))).ToList());
            foreach (string f in moved) FinderTags.Book.Move(f, Path.Combine(folder, Path.GetFileName(f.TrimEnd('\\'))));
            if (moved.Count > 0) TagsChanged();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}
