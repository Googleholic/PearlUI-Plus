using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>Dragging files out, the menus and the keyboard.</summary>
internal sealed partial class FinderWindow
{
    // ---------------------------------------------------------------- dragging files out
    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || InTrash) return;
        var p = e.GetPosition(null);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (ContainerFrom(e.OriginalSource) == null) return;
        var paths = Selected.Where(i => !i.IsDrive).Select(i => i.Path).ToArray();
        if (paths.Length == 0) return;
        var data = new DataObject(DataFormats.FileDrop, paths);
        DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    // ---------------------------------------------------------------- menus
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var sel = Selected.ToList();
        MenuItem Item(string header, Action act, string gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            mi.Click += (_, _) => act();
            return mi;
        }
        if (InTrash)
        {
            if (sel.Count > 0)
            {
                menu.Items.Add(Item("Put Back", PutBackSelected));
                menu.Items.Add(Item("Delete Immediately", DeleteNowSelected, "Delete"));
                menu.Items.Add(new Separator());
                if (sel.Count == 1) menu.Items.Add(Item("Quick Look", QuickLookSelected, "Space"));
            }
            else
            {
                menu.Items.Add(Item("Empty Recycle Bin", EmptyBin, null, _items.Count > 0));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Refresh", Reload, "F5"));
            }
            return menu;
        }
        if (sel.Count > 0)
        {
            menu.Items.Add(Item("Open", OpenSelected, "Enter"));
            if (sel.Count == 1 && !sel[0].IsDrive) menu.Items.Add(Item("Quick Look", QuickLookSelected, "Space"));
            if (sel.Count == 1 && sel[0].IsDir) menu.Items.Add(Item("Open in Terminal", () => WhenAwake(sel[0].Path, () => Launch.Terminal(true, sel[0].Path))));
            if (sel.Count == 1 && IsArchive(sel[0])) menu.Items.Add(Item("Extract", () => ExtractArchive(sel[0].Path)));
            if (!sel.Any(i => i.IsDrive) && !IsVirtual)
                menu.Items.Add(Item(sel.Count == 1 ? Loc.F("Compress “{0}”", sel[0].Name) : Loc.F("Compress {0} Items", sel.Count), CompressSelected));
            menu.Items.Add(new Separator());
            if (!sel.Any(i => i.IsDrive))
            {
                menu.Items.Add(Item("Copy", CopySelected, "Ctrl+C"));
                menu.Items.Add(Item("Copy as Path", CopyAsPath));
                if (sel.Count == 1) menu.Items.Add(Item("Rename", RenameSelected, "F2"));
                menu.Items.Add(Item("Move to Trash", TrashSelected, "Delete"));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(Item("Show in File Explorer", () => WhenAwake(sel[0].Path, () => Launch.RevealInExplorer(sel[0].Path))));
            menu.Items.Add(Item("Get Info", GetInfo));
        }
        else
        {
            bool real = !IsVirtual;
            menu.Items.Add(Item("New Folder", NewFolder, "Ctrl+Shift+N", real));
            menu.Items.Add(Item("Paste", Paste, "Ctrl+V", real && SafeHasFiles()));
            menu.Items.Add(new Separator());
            var view = new MenuItem { Header = "View" };
            view.Items.Add(Choice("as Icons", () => ChooseView(View.Icons), "Ctrl+1", CurrentView == View.Icons));
            view.Items.Add(Choice("as List", () => ChooseView(View.List), "Ctrl+2", CurrentView == View.List));
            view.Items.Add(Choice("as Columns", () => ChooseView(View.Columns), "Ctrl+3", _columns));
            view.Items.Add(new Separator());
            view.Items.Add(Choice("Show Preview", TogglePreview, "Ctrl+Shift+P", _columns ? SettingsStore.Current.FinderColumnPreview : SettingsStore.Current.FinderPreview));
            view.Items.Add(new Separator());
            var hid = new MenuItem { Header = "Show Hidden Files", IsChecked = _showHidden, InputGestureText = "Ctrl+Shift+." };
            hid.Click += (_, _) => { _showHidden = !_showHidden; Reload(); };
            view.Items.Add(hid);
            menu.Items.Add(view);
            menu.Items.Add(BuildSortMenuItem());
            menu.Items.Add(new Separator());
            if (real) menu.Items.Add(Item("Open in Terminal", () => WhenAwake(_path, () => Launch.Terminal(true, _path))));
            if (real) menu.Items.Add(Item("Show in File Explorer", () => WhenAwake(_path, () => Launch.RevealInExplorer(_path))));
            menu.Items.Add(Item("Refresh", Refresh, "F5"));
            if (real) menu.Items.Add(Item("Get Info", GetInfo));
        }
        return MoreMenu(menu, sel);
    }

    private static bool SafeHasFiles() { try { return Clipboard.ContainsFileDropList(); } catch { return false; } }

    private MenuItem BuildSortMenuItem()
    {
        var sort = new MenuItem { Header = "Sort By" };
        foreach (var (key, label) in new[] { ("Name", "Name"), ("Modified", "Date Modified"), ("Size", "Size"), ("Kind", "Kind") })
        {
            var mi = new MenuItem { Header = label, IsChecked = _sortKey == key };
            string k = key;
            mi.Click += (_, _) => { if (_sortKey == k) _sortAsc = !_sortAsc; else { _sortKey = k; _sortAsc = true; } ApplySort(); UpdateHeader(); };
            sort.Items.Add(mi);
        }
        return sort;
    }

    private ContextMenu BuildSortMenu()
    {
        var m = new ContextMenu();
        // The four choices as a flat list under the toolbar button.
        foreach (var (key, label) in new[] { ("Name", "Name"), ("Modified", "Date Modified"), ("Size", "Size"), ("Kind", "Kind") })
        {
            string k = key;
            var mi = new MenuItem { Header = label, IsChecked = _sortKey == k };
            mi.Click += (_, _) => { if (_sortKey == k) _sortAsc = !_sortAsc; else { _sortKey = k; _sortAsc = true; } ApplySort(); UpdateHeader(); };
            m.Items.Add(mi);
        }
        m.Items.Add(new Separator());
        var asc = new MenuItem { Header = "Ascending", IsChecked = _sortAsc };
        asc.Click += (_, _) => { _sortAsc = true; ApplySort(); UpdateHeader(); };
        var desc = new MenuItem { Header = "Descending", IsChecked = !_sortAsc };
        desc.Click += (_, _) => { _sortAsc = false; ApplySort(); UpdateHeader(); };
        m.Items.Add(asc); m.Items.Add(desc);
        return m;
    }

    private static void ShowMenu(FrameworkElement anchor, ContextMenu menu)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---------------------------------------------------------------- the keyboard
    private void OnKey(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0, alt = (mods & ModifierKeys.Alt) != 0;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (MoreKeys(key, ctrl, shift, alt)) { e.Handled = true; return; }
        if (ctrl && key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; return; }
        if (_search.IsKeyboardFocused)
        {
            if (key == Key.Escape) { _search.Text = ""; FocusFiles(); e.Handled = true; }
            else if (key is Key.Down or Key.Enter) { if (FilesList.SelectedItem == null && FilesList.Items.Count > 0) FilesList.SelectedIndex = 0; FocusFiles(); e.Handled = true; }
            return;
        }

        if (alt && key == Key.Left) { GoBack(); e.Handled = true; }
        else if (alt && key == Key.Right) { GoForward(); e.Handled = true; }
        else if ((alt && key == Key.Up) || key == Key.Back || (ctrl && key == Key.Up)) { GoUp(); e.Handled = true; }
        else if (ctrl && key == Key.D1) { ChooseView(View.Icons); e.Handled = true; }
        else if (ctrl && key == Key.D2) { ChooseView(View.List); e.Handled = true; }
        else if (ctrl && shift && key == Key.OemPeriod) { _showHidden = !_showHidden; Reload(); e.Handled = true; }
        else if (ctrl && shift && key == Key.N) { NewFolder(); e.Handled = true; }
        else if (ctrl && key == Key.W) { Close(); e.Handled = true; }
        else if (ctrl && key == Key.A) { FilesList.SelectAll(); e.Handled = true; }
        else if (ctrl && key == Key.C) { CopySelected(); e.Handled = true; }
        else if (ctrl && key == Key.V) { Paste(); e.Handled = true; }
        else if (key == Key.Enter) { OpenSelected(); e.Handled = true; }
        else if (key == Key.Space && !ctrl) { QuickLookSelected(); e.Handled = true; }
        else if (key == Key.F2) { RenameSelected(); e.Handled = true; }
        else if (key == Key.F5) { Refresh(); e.Handled = true; }
        else if (key == Key.Delete) { if (InTrash) DeleteNowSelected(); else TrashSelected(); e.Handled = true; }
        else if (key == Key.Escape) { if (FilesList.SelectedItems.Count > 0) FilesList.UnselectAll(); else Hide(); e.Handled = true; }
    }
}
