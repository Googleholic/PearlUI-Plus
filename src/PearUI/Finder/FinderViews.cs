using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using PearUI.Core;
using Path = System.IO.Path;

namespace PearUI.Finder;

/// <summary>The items of a list, exchanged all at once: one change for ten thousand files instead of ten thousand.</summary>
internal sealed class BulkItems : ObservableCollection<FinderItem>
{
    public void ReplaceAll(IReadOnlyList<FinderItem> items)
    {
        Items.Clear();
        ((List<FinderItem>)Items).AddRange(items);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// The folder as it was just read. Files that did not change keep their item, and with it their picture. False when nothing changed at all:
    /// a file that is being written makes Windows report its folder many times over.
    /// </summary>
    public bool Refill(List<FinderItem> fresh)
    {
        var old = new Dictionary<string, FinderItem>(Count);
        foreach (var it in this) old[it.Path] = it;
        int kept = 0;
        for (int i = 0; i < fresh.Count; i++)
            if (!fresh[i].IsDrive && old.TryGetValue(fresh[i].Path, out var was) && was.Size == fresh[i].Size && was.Modified == fresh[i].Modified && was.IsDir == fresh[i].IsDir && was.MetaPath == fresh[i].MetaPath)
            {
                fresh[i] = was;
                kept++;
            }
        if (kept == fresh.Count && kept == Count && kept > 0) return false;
        ReplaceAll(fresh);
        return true;
    }
}

internal sealed class FinderList : ListBox
{
    public FinderList()
    {
        TextSearch.SetTextPath(this, nameof(FinderItem.Name));   // typing the first letters finds a file
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        // The rows of a virtualizing list that scroll away let go of their pictures (TilePanel does the same for the tiles).
        AddHandler(VirtualizingStackPanel.CleanUpVirtualizedItemEvent, new CleanUpVirtualizedItemEventHandler((_, e) => (e.Value as FinderItem)?.LeftScreen()));
    }

    /// <summary>All of these and nothing else, in one go.</summary>
    public void Select(IEnumerable<FinderItem> items) => SetSelectedItems(items);
}

/// <summary>Icons, list or columns, which one a folder was last seen in, and the preview beside them.</summary>
internal sealed partial class FinderWindow
{
    private enum View { Icons, List, Columns }

    private View CurrentView => _columns ? View.Columns : _icons ? View.Icons : View.List;
    private ListBox FilesList => _columns && CurrentColumn is { } c ? c.List : _list;
    private ListCollectionView ShownView => _columns ? (_filtered ?? (_cols.Count > 0 ? _cols[^1] : null))?.View : _view;
    /// <summary>The folder the selected files are in, which in columns is not always the one that is open.</summary>
    private string SelectionFolder => _columns && CurrentColumn is { } c ? c.Path : _path;

    private static bool IsSpecial(string path) => path == ThisPc || path == TrashPath || FinderTags.TagOf(path) >= 0;

    private Border _columnsBtn, _previewBtn;
    private readonly PreviewCard _preview = new();
    private readonly Border _previewPane = new() { BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly List<FinderItem> _noItems = new();

    private void FocusFiles() => FocusList(FilesList);

    // ---------------------------------------------------------------- putting it together
    /// <summary>Everything between the toolbar and the path bar: the tabs, then the files with the preview beside them.</summary>
    private UIElement BuildBody()
    {
        _stripScroll.Content = _strip;
        _stripScroll.Resources[typeof(ScrollBar)] = LyingScrollBar();
        _stripScroll.SizeChanged += (_, _) => FitColumnPreview();

        var files = new Grid();
        // Half of this is the least a scroll bar's handle is long: among ten thousand files it would be too small to grab.
        files.Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = 64.0;
        files.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        files.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_list, 1);
        Grid.SetRow(_stripScroll, 1);
        files.Children.Add(_header);
        files.Children.Add(_list);
        files.Children.Add(_stripScroll);

        var grip = new Thumb { Width = 7, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.SizeWE, Template = ClearThumb };
        grip.DragDelta += (_, e) => _previewPane.Width = SettingsStore.Current.FinderPreviewWidth = Math.Clamp(SettingsStore.Current.FinderPreviewWidth - e.HorizontalChange, 200, 700);
        grip.DragCompleted += (_, _) => SettingsStore.Save(raiseEvent: false);
        var pane = new Grid();
        pane.Children.Add(_preview);
        pane.Children.Add(grip);
        _previewPane.Child = pane;
        _previewPane.Width = SettingsStore.Current.FinderPreviewWidth;

        var body = new DockPanel();
        DockPanel.SetDock(_tabBar, System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(_previewPane, System.Windows.Controls.Dock.Right);
        body.Children.Add(_tabBar);
        var tidy = BuildTidyStrip();
        DockPanel.SetDock(tidy, System.Windows.Controls.Dock.Top);
        body.Children.Add(tidy);
        body.Children.Add(_previewPane);
        body.Children.Add(files);

        _list.SelectionChanged += (_, _) => { if (!_quiet) UpdatePreview(); };
        WireFiles((FinderList)_list);
        _previewPane.Visibility = SettingsStore.Current.FinderPreview ? Visibility.Visible : Visibility.Collapsed;
        return body;
    }

    /// <summary>The columns button, drawn: the icon font has no picture of columns.</summary>
    private Border ColumnsButton()
    {
        _columnsBtn = ToolButton("", "as Columns (Ctrl+3)", () => ChooseView(View.Columns));
        var art = new System.Windows.Shapes.Path { Data = Geometry.Parse("M1.5,0.5 H12.5 A1,1 0 0 1 13.5,1.5 V10.5 A1,1 0 0 1 12.5,11.5 H1.5 A1,1 0 0 1 0.5,10.5 V1.5 A1,1 0 0 1 1.5,0.5 Z M5,0.5 V11.5 M9.2,0.5 V11.5"), StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        art.SetResourceReference(Shape.StrokeProperty, "Brush.Text");
        _columnsBtn.Child = art;
        return _columnsBtn;
    }

    private Border PreviewButton() => _previewBtn = ToolButton("", "Preview (Ctrl+Shift+P)", TogglePreview);

    private void PaintViewButtons()
    {
        if (_columnsBtn == null) return;
        Brush On(bool on) => on ? InkBrush(0.16) : Brushes.Transparent;
        _iconsBtn.Background = On(CurrentView == View.Icons);
        _listBtn.Background = On(CurrentView == View.List);
        _columnsBtn.Background = On(_columns);
        _previewBtn.Background = On(_columns ? SettingsStore.Current.FinderColumnPreview : SettingsStore.Current.FinderPreview);
        _previewPane.BorderBrush = InkBrush(0.09);
    }

    // ---------------------------------------------------------------- the view of a folder
    /// <summary>The user picked a view: it is remembered for this folder and what is in it.</summary>
    private void ChooseView(View view)
    {
        var views = SettingsStore.Current.FinderViews ??= new();
        string key = _path.TrimEnd('\\').ToLowerInvariant();
        // Not for the Recycle Bin in columns: it has nothing to walk into.
        if (view == View.Columns && (InTrash || FinderTags.TagOf(_path) >= 0)) view = View.List;
        views.Remove(key);
        if (ViewFor(_path) != view)
        {
            if (views.Count >= 500) views.Remove(views.Keys.First());
            views[key] = view.ToString();
        }
        SettingsStore.Save(raiseEvent: false);
        ShowView(view);
    }

    /// <summary>The view picked in this folder, or in the nearest one it is in.</summary>
    private static View ViewFor(string path)
    {
        var views = SettingsStore.Current.FinderViews;
        if (views == null || views.Count == 0) return View.Icons;
        string key = path.TrimEnd('\\').ToLowerInvariant();
        while (true)
        {
            if (views.TryGetValue(key, out string name) && Enum.TryParse(name, out View view))
                return view == View.Columns && IsSpecial(path) && path != ThisPc ? View.List : view;
            int cut = key.LastIndexOf('\\');
            if (cut <= 0) return View.Icons;
            key = key[..cut];
        }
    }

    private void ShowView(View view)
    {
        if (view == View.Columns)
        {
            bool entering = !_columns;
            string select = entering && _list.SelectedItems.Count == 1 ? ((FinderItem)_list.SelectedItem).Path : null;
            _columns = true;
            if (entering)
            {
                StopWatching();
                _loadId++;
                _list.Visibility = Visibility.Collapsed;
                _header.Visibility = Visibility.Collapsed;
                _stripScroll.Visibility = Visibility.Visible;
                _previewPane.Visibility = Visibility.Collapsed;
                _items.ReplaceAll(_noItems);
            }
            OpenColumns(_path, select);
        }
        else
        {
            bool leaving = _columns;
            if (leaving)
            {
                string select = CurrentColumn?.List.SelectedItem is FinderItem it && Same(SelectionFolder, _path) ? it.Path : null;
                _columns = false;
                LeaveColumns();
                _stripScroll.Visibility = Visibility.Collapsed;
                _list.Visibility = Visibility.Visible;
                _previewPane.Visibility = SettingsStore.Current.FinderPreview ? Visibility.Visible : Visibility.Collapsed;
                _selectAfter = select;
            }
            if (leaving || _icons != (view == View.Icons)) SetViewMode(view == View.Icons);
            if (leaving) { Watch(_path); Reload(); }
            UpdatePreview();
        }
        PaintViewButtons();
        ShowSizes();
    }

    private static ScrollViewer ScrollOf(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (ScrollOf(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    // ---------------------------------------------------------------- the preview
    internal static readonly DataTemplate FolderTemplate = (DataTemplate)XamlReader.Parse($"<DataTemplate {Xmlns}>{Slot(112, 90)}</DataTemplate>");

    private void TogglePreview()
    {
        var s = SettingsStore.Current;
        if (_columns) s.FinderColumnPreview = !s.FinderColumnPreview;
        else
        {
            s.FinderPreview = !s.FinderPreview;
            _previewPane.Visibility = s.FinderPreview ? Visibility.Visible : Visibility.Collapsed;
        }
        SettingsStore.Save(raiseEvent: false);
        PaintViewButtons();
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (!_columns)
        {
            if (SettingsStore.Current.FinderPreview) _preview.Show(_list.SelectedItems.Cast<FinderItem>().ToList());
            return;
        }
        var chosen = CurrentColumn?.List.SelectedItems.Cast<FinderItem>().ToList();
        bool show = SettingsStore.Current.FinderColumnPreview && chosen is { Count: > 0 } && !(chosen.Count == 1 && chosen[0].IsDir);
        if (show && _columnPreview == null) _strip.Children.Add(_columnPreview = new PreviewCard());
        if (_columnPreview == null) return;
        if (show) _columnPreview.Show(chosen); else _columnPreview.Clear();
        if (!show) _columnPreview.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- the mouse, the same in every view
    /// <summary>Dragging several files at once, dropping on a folder, and the middle button, which opens a folder in a new tab.</summary>
    private void WireFiles(FinderList list)
    {
        FinderItem pressed = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // Pressing on one of several selected files would let go of the others before they can be dragged: that waits until the button comes up.
            pressed = null;
            if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None || list.SelectedItems.Count < 2 || ContainerFrom(e.OriginalSource) is not { IsSelected: true } row) return;
            pressed = (FinderItem)row.DataContext;
            row.Focus();
            e.Handled = true;
        };
        list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (pressed != null && ItemFrom(e.OriginalSource) == pressed) list.SelectedItem = pressed;
            pressed = null;
        };
        list.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || ItemFrom(e.OriginalSource) is not { IsDir: true } it || InTrash) return;
            e.Handled = true;
            OpenTab(it.Path, show: false);
        };

        Border lit = null;
        void Light(ListBoxItem row)
        {
            var plate = row == null ? null : row.Template.FindName("Bd", row) as Border;
            if (plate == lit) return;
            lit?.ClearValue(Border.BackgroundProperty);
            lit = plate;
            if (lit != null) lit.Background = new SolidColorBrush(Color.FromArgb(0x55, 0x0A, 0x84, 0xFF));
        }
        // The folder under the pointer, unless it is one of those being dragged.
        (ListBoxItem Row, string Folder) Over(DragEventArgs e) =>
            ContainerFrom(e.OriginalSource) is { DataContext: FinderItem { IsDir: true } it } row && !InTrash
            && e.Data.GetData(DataFormats.FileDrop) is string[] files && !files.Any(f => Same(f, it.Path)) ? (row, it.Path) : default;
        list.PreviewDragOver += (_, e) =>
        {
            var (row, folder) = Over(e);
            Light(row);
            if (row == null) return;
            e.Effects = DropEffect(e, folder);
            e.Handled = true;
        };
        list.PreviewDragLeave += (_, _) => Light(null);
        list.PreviewDrop += (_, e) =>
        {
            var (row, folder) = Over(e);
            Light(null);
            if (row == null) return;
            e.Handled = true;
            DropInto(e, folder);
        };
    }

    // ---------------------------------------------------------------- the keyboard
    /// <summary>The keys of tabs, columns, preview and undo. True when it was one of them.</summary>
    private bool MoreKeys(Key key, bool ctrl, bool shift, bool alt)
    {
        if (ctrl && !alt)
            switch (key)
            {
                case Key.T when !shift: OpenTab(NewTabPath, true); return true;
                case Key.W when _tabs.Count > 1: CloseTab(_tab); return true;
                case Key.Tab: StepTab(shift ? -1 : 1); return true;
                case Key.D3: ChooseView(View.Columns); return true;
                case Key.P when shift: TogglePreview(); return true;
                case Key.Z when !shift && !_search.IsKeyboardFocused: Undo(); return true;
            }
        if (!_columns || _search.IsKeyboardFocused || ctrl || alt || shift) return false;
        return key switch { Key.Right => ColumnRight(), Key.Left => ColumnLeft(), _ => false };
    }
}
