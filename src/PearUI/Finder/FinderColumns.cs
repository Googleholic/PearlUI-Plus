using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// The column view: each folder in a column of its own, the one selected in it open in the next, and a file's preview at the end.
/// While it is on, <see cref="_path"/> is the last folder that is open and <see cref="Selected"/> is the selection of the column in use.
/// </summary>
internal sealed partial class FinderWindow
{
    private sealed class Column
    {
        public string Path;
        public readonly BulkItems Items = new();
        public ListCollectionView View;
        public FinderList List;
        public Grid Root;
        public FolderWatch Watch;
        public readonly DispatcherTimer Later = new() { Interval = TimeSpan.FromMilliseconds(350) };
        public int LoadId;
        public bool Loaded, FocusWhenLoaded;
        public string Select;   // once it has been read
    }

    private bool _columns;
    private readonly List<Column> _cols = new();
    private int _col;           // the column in use
    private Column _filtered;   // the one the search box narrows down
    private bool _quiet;        // selections made by code, not by the user
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _stripScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Visibility = Visibility.Collapsed };
    private PreviewCard _columnPreview;
    private DispatcherTimer _walk;
    private long _walkedAt;

    private Column CurrentColumn => _col >= 0 && _col < _cols.Count ? _cols[_col] : null;

    // ---------------------------------------------------------------- opening and closing columns
    /// <summary>Shows a folder: in the columns that are there when it is one of them, otherwise from the place in the sidebar it belongs to.</summary>
    private void OpenColumns(string path, string select = null)
    {
        int at = _cols.FindIndex(c => Same(c.Path, path));
        if (at >= 0)
        {
            CloseColumns(at + 1);
            _cols[at].Select = select;
            if (select == null) Quietly(() => _cols[at].List.UnselectAll()); else ReadColumn(_cols[at]);
            _col = at;
            FocusList(_cols[at].List);
        }
        else
        {
            CloseColumns(0);
            var chain = new List<string> { path };
            if (!IsSpecial(path))
            {
                string start = _sidebarRows.Select(r => r.Path).Where(p => !IsSpecial(p) && IsInside(path, p)).OrderByDescending(p => p.Length).FirstOrDefault() ?? Path.GetPathRoot(path);
                while (!Same(chain[0], start) && Directory.GetParent(chain[0].TrimEnd('\\'))?.FullName is { } parent) chain.Insert(0, parent);
            }
            for (int i = 0; i < chain.Count; i++) AddColumn(chain[i], i + 1 < chain.Count ? chain[i + 1] : select);
            _col = _cols.Count - 1;
            _cols[^1].FocusWhenLoaded = true;
        }
        UpdatePreview();
        ScrollToLast();
    }

    private static bool Same(string a, string b) => string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private static bool IsInside(string path, string folder) => Same(path, folder) || path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>The search box narrows down the column it was first typed for, also once a folder found there has opened the next one.</summary>
    private void FilterColumn()
    {
        var column = _filtered ?? CurrentColumn;
        _filtered = _search.Text.Length == 0 ? null : column;
        column?.View.Refresh();
    }

    /// <summary>Takes away the columns from <paramref name="from"/> on.</summary>
    private void CloseColumns(int from)
    {
        for (int i = _cols.Count - 1; i >= from; i--)
        {
            var c = _cols[i];
            c.LoadId++;
            c.Later.Stop();
            c.Watch?.Dispose();
            _waiting = null;
            _strip.Children.Remove(c.Root);
            if (_filtered == c) _filtered = null;
            _cols.RemoveAt(i);
        }
    }

    private Column AddColumn(string path, string select = null)
    {
        _waiting = null;
        var c = new Column { Path = path, Select = select };
        c.View = (ListCollectionView)CollectionViewSource.GetDefaultView(c.Items);
        c.View.Filter = o => _filtered != c || Matches(o);
        c.View.CustomSort = new ItemComparer { Key = _sortKey, Asc = _sortAsc };
        c.List = new FinderList { ItemTemplate = ColumnRow, ItemContainerStyle = ColumnRowStyle, ItemsSource = c.View };
        ConfigureColumn(c);

        var edge = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right, Background = InkBrush(0.09), IsHitTestVisible = false };
        var grip = new Thumb { Width = 7, HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.SizeWE, Template = ClearThumb };
        grip.DragDelta += (_, e) =>
        {
            SettingsStore.Current.FinderColumnWidth = Math.Clamp(SettingsStore.Current.FinderColumnWidth + e.HorizontalChange, 140, 600);
            foreach (var other in _cols) other.Root.Width = SettingsStore.Current.FinderColumnWidth;
            FitColumnPreview();
        };
        grip.DragCompleted += (_, _) => SettingsStore.Save(raiseEvent: false);
        c.Root = new Grid { Width = SettingsStore.Current.FinderColumnWidth };
        // A row that is brought into view moves its own column only, never the strip the columns are on.
        c.Root.RequestBringIntoView += (_, e) => { if (e.TargetObject != c.Root) e.Handled = true; };
        c.Root.Children.Add(c.List);
        c.Root.Children.Add(edge);
        c.Root.Children.Add(grip);
        _strip.Children.Insert(_cols.Count, c.Root);
        _cols.Add(c);

        c.Later.Tick += (_, _) => { c.Later.Stop(); ReadColumn(c); };
        WatchColumn(c);
        ReadColumn(c);
        return c;
    }

    private void WatchColumn(Column c)
    {
        if (!IsSpecial(c.Path)) c.Watch = new FolderWatch(c.Path, () => Dispatcher.BeginInvoke(() => { if (_cols.Contains(c)) ReadAgain.Soon(c.Later); }));
    }

    /// <summary>Reads a column's folder in the background. A folder that is gone takes its column, and those after it, away.</summary>
    private async void ReadColumn(Column c)
    {
        int id = ++c.LoadId;
        bool hidden = _showHidden;
        string path = c.Path;
        List<FinderItem> list = null;
        try
        {
            list = await ReadPlace(path, hidden, c.Watch, () => id == Volatile.Read(ref c.LoadId), (_, wait) =>
            {
                if (_cols.Count > 0 && _cols[^1] == c) { _waiting = wait; UpdateCount(); }
            });
        }
        catch { list = new(); }   // not allowed in: an empty column
        if (id != c.LoadId || _instance != this) return;
        int at = _cols.IndexOf(c);
        if (at < 0) return;
        if (at == _cols.Count - 1) _waiting = null;
        if (list == null)
        {
            if (at == 0) { NavigateTo(ThisPc); return; }
            CloseColumns(at);
            _col = Math.Min(_col, at - 1);
            FollowPath();
            return;
        }

        var keep = c.List.SelectedItems.Cast<FinderItem>().Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool had = keep.Count > 0, follow = false;
        if (_selectAfter != null && Same(Path.GetDirectoryName(_selectAfter), c.Path)) { c.Select = _selectAfter; _selectAfter = null; follow = true; _col = at; }
        if (c.Select != null) keep = new(StringComparer.OrdinalIgnoreCase) { c.Select.TrimEnd('\\'), c.Select };
        bool many = _selectMany != null && list.Any(i => _selectMany.Contains(i.Path));
        if (many) { keep = _selectMany; _selectMany = null; follow = true; _col = at; }
        bool focused = c.List.IsKeyboardFocusWithin;
        Quietly(() =>
        {
            if (!c.Items.Refill(list) && c.Select == null && !many) return;
            c.List.Select(c.Items.Where(i => keep.Contains(i.Path)));
        });
        c.Loaded = true;
        if (c.Select != null && c.List.SelectedItem is { } chosen) c.List.ScrollIntoView(chosen);
        c.Select = null;
        if (c.FocusWhenLoaded || follow || focused && !c.List.IsKeyboardFocusWithin) { c.FocusWhenLoaded = false; if (IsActive) FocusList(c.List); }
        if (follow || had && c.List.SelectedItems.Count == 0 && at == _col) FollowSelection(c);
        UpdateCount();
        ShowGit();
        SuggestTidy();
    }

    private void Quietly(Action act)
    {
        bool was = _quiet;
        _quiet = true;
        try { act(); } finally { _quiet = was; }
    }

    private void LeaveColumns()
    {
        _walk?.Stop();
        CloseColumns(0);
        _col = 0;
        _columnPreview?.Clear();
    }

    // ---------------------------------------------------------------- walking through them
    /// <summary>A selection by the user. With an arrow key held down, only where it ends up is opened.</summary>
    private void OnColumnSelection(Column c)
    {
        if (_quiet) return;
        _col = _cols.IndexOf(c);
        if (_walk == null)
        {
            _walk = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _walk.Tick += (_, _) => { _walk.Stop(); if (CurrentColumn is { } now) FollowSelection(now); };
        }
        long now = Environment.TickCount64;
        bool fast = now - _walkedAt < 150;
        _walkedAt = now;
        _walk.Stop();
        if (fast) _walk.Start(); else FollowSelection(c);
    }

    /// <summary>Opens what is selected in a column: a folder in the next column, a file in the preview.</summary>
    private void FollowSelection(Column c)
    {
        _walk?.Stop();
        int at = _cols.IndexOf(c);
        if (at < 0) return;
        var one = c.List.SelectedItems.Count == 1 ? (FinderItem)c.List.SelectedItem : null;
        if (one is { IsDir: true })
        {
            if (at + 1 < _cols.Count && Same(_cols[at + 1].Path, one.Path))
            {
                CloseColumns(at + 2);
                Quietly(() => _cols[at + 1].List.UnselectAll());
            }
            else
            {
                CloseColumns(at + 1);
                AddColumn(one.Path);
            }
        }
        else CloseColumns(at + 1);
        FollowPath();
        UpdatePreview();
        ScrollToLast();
    }

    /// <summary>The window's folder is the last column's. Walking does not add to Back: that goes to where the columns were opened from.</summary>
    private void FollowPath()
    {
        if (_cols.Count == 0) return;
        _path = _cols[^1].Path;
        if (_at >= 0 && _at < _history.Count) _history[_at] = _path;
        ShowPlace();
        UpdateCount();
    }

    private bool ColumnRight()
    {
        if (CurrentColumn is not { } c) return false;
        if (_walk?.IsEnabled == true) FollowSelection(c);
        if (_col + 1 >= _cols.Count) return c.List.SelectedItems.Count > 0;   // a file: nowhere to go
        var next = _cols[++_col];
        if (!next.Loaded) { next.FocusWhenLoaded = true; return true; }
        if (next.List.SelectedItem == null && next.List.Items.Count > 0) next.List.SelectedIndex = 0;
        FocusList(next.List);
        return true;
    }

    private bool ColumnLeft()
    {
        if (_col <= 0 || _col >= _cols.Count) return false;
        _walk?.Stop();
        Quietly(() => _cols[_col].List.UnselectAll());
        CloseColumns(_col + 1);
        _col--;
        FollowPath();
        UpdatePreview();
        _cols[_col].Root.BringIntoView();
        FocusList(_cols[_col].List);
        return true;
    }

    private static void FocusList(ListBox list)
    {
        if (list.SelectedItem is { } item)
        {
            list.ScrollIntoView(item);
            list.UpdateLayout();   // the row may not exist yet
            if (list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem row) { row.Focus(); return; }
        }
        list.Focus();
    }

    // ---------------------------------------------------------------- the look
    private void ScrollToLast() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { FitColumnPreview(); _stripScroll.ScrollToRightEnd(); });

    /// <summary>The preview takes the room the columns leave, and never less than it needs.</summary>
    private void FitColumnPreview()
    {
        if (_columnPreview == null) return;
        _columnPreview.Width = Math.Max(260, _stripScroll.ActualWidth - _cols.Count * SettingsStore.Current.FinderColumnWidth - 2);
    }

    /// <summary>The app's scroll bar, which is only made to stand, lying down.</summary>
    private static Style LyingScrollBar()
    {
        var style = new Style(typeof(ScrollBar), Application.Current.TryFindResource(typeof(ScrollBar)) as Style);
        var lying = new Trigger { Property = ScrollBar.OrientationProperty, Value = Orientation.Horizontal };
        lying.Setters.Add(new Setter(WidthProperty, double.NaN));
        lying.Setters.Add(new Setter(MinWidthProperty, 0.0));
        lying.Setters.Add(new Setter(HeightProperty, 8.0));
        lying.Setters.Add(new Setter(MinHeightProperty, 8.0));
        lying.Setters.Add(new Setter(TemplateProperty, XamlReader.Parse(
            $"<ControlTemplate {Xmlns} TargetType='ScrollBar'><Track x:Name='PART_Track'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
            "<Border CornerRadius='3' Margin='1' Background='{DynamicResource Brush.Track}'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate>")));
        style.Triggers.Add(lying);
        return style;
    }

    private static readonly ControlTemplate ClearThumb = (ControlTemplate)XamlReader.Parse($"<ControlTemplate {Xmlns} TargetType='Thumb'><Border Background='Transparent'/></ControlTemplate>");

    private static readonly DataTemplate ColumnRow = (DataTemplate)XamlReader.Parse(
        $"<DataTemplate {Xmlns}><Grid Height='26' Background='Transparent'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='14'/></Grid.ColumnDefinitions>" +
        Slot(18, 16) +
        "<TextBlock Grid.Column='1' Text='{Binding Name}' Margin='5,0,6,0' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>" +
        "<StackPanel Grid.Column='2' Orientation='Horizontal' VerticalAlignment='Center'><Image Source='{Binding TagDots}' Height='10' Margin='0,0,5,0'/>" +
        "<Image Source='{Binding GitSign}' ToolTip='{Binding GitTip}' Visibility='{Binding GitVisibility}' Height='9' Margin='0,0,5,0'/></StackPanel>" +
        "<TextBlock Grid.Column='3' Text='&#xE76C;' FontFamily='{DynamicResource Font.Icons}' FontSize='9' Opacity='0.5' VerticalAlignment='Center' Visibility='{Binding ChevronVisibility}'/>" +
        "</Grid></DataTemplate>");

    // Blue in the column that has the keyboard; grey in those it came through.
    private static readonly Style ColumnRowStyle = (Style)XamlReader.Parse(
        $"<Style {Xmlns} TargetType='ListBoxItem'>" +
        "<Setter Property='Padding' Value='0'/><Setter Property='Margin' Value='0'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>" +
        "<Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>" +
        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
        "<Border x:Name='Bd' CornerRadius='7' Background='Transparent' Padding='4,0,2,0'><ContentPresenter/></Border>" +
        "<ControlTemplate.Triggers>" +
        "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#14808080'/></Trigger>" +
        "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#40808080'/></Trigger>" +
        "<MultiTrigger><MultiTrigger.Conditions><Condition Property='IsSelected' Value='True'/><Condition Property='Selector.IsSelectionActive' Value='True'/></MultiTrigger.Conditions>" +
        "<Setter TargetName='Bd' Property='Background' Value='#800A84FF'/></MultiTrigger>" +
        "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");

    private void ConfigureColumn(Column c)
    {
        var list = c.List;
        list.SetResourceReference(ForegroundProperty, "Brush.Text");
        list.Background = Brushes.Transparent;
        list.BorderThickness = new Thickness(0);
        list.Padding = new Thickness(4, 2, 6, 2);
        list.SelectionMode = SelectionMode.Extended;
        list.AllowDrop = true;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SelectionChanged += (_, _) => OnColumnSelection(c);
        list.PreviewMouseDown += (_, _) =>
        {
            // Back to a column on the left: what is open after it stays, as in macOS, but the keyboard and the menu are for this one.
            if (_cols.IndexOf(c) is var i and >= 0) _col = i;
        };
        list.PreviewMouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(null);
        list.PreviewMouseMove += OnListMouseMove;
        list.MouseLeftButtonUp += (_, e) =>
        {
            // A click on the folder that is already open here closes what was opened from it.
            if (ItemFrom(e.OriginalSource) is { IsDir: true } && _cols.IndexOf(c) is var i and >= 0 && i + 2 < _cols.Count && _walk?.IsEnabled != true) FollowSelection(c);
        };
        list.MouseDoubleClick += (_, e) => { if (ItemFrom(e.OriginalSource) is { IsDir: false } it) { OpenItem(it); e.Handled = true; } };
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (ContainerFrom(e.OriginalSource) is { } row) { if (!row.IsSelected) { list.UnselectAll(); row.IsSelected = true; } }
            else list.UnselectAll();
        };
        list.ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            list.ContextMenu = BuildContextMenu();
            list.ContextMenu.PlacementTarget = list;
            list.ContextMenu.Placement = PlacementMode.MousePoint;
            list.ContextMenu.IsOpen = true;
        };
        list.DragOver += (_, e) => { e.Effects = DropEffect(e, c.Path); e.Handled = true; };
        list.Drop += (_, e) => { e.Handled = true; DropInto(e, c.Path); };
        WireFiles(list);
    }
}
