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

/// <summary>Going to a folder, reading it, and following its changes.</summary>
internal sealed partial class FinderWindow
{
    // ---------------------------------------------------------------- showing a folder
    /// <param name="at">Back and Forward: which place in the history it is. Otherwise it is added there.</param>
    private void NavigateTo(string path, int? at = null)
    {
        if (path == null) return;
        var was = new Place(_path, _history.ToList(), _at);
        if (at is { } place) _at = place;
        else
        {
            if (_at < _history.Count - 1) _history.RemoveRange(_at + 1, _history.Count - _at - 1);
            if (_history.Count == 0 || !string.Equals(_history[^1], path, StringComparison.OrdinalIgnoreCase)) _history.Add(path);
            _at = _history.Count - 1;
        }
        int visit = ++_visit;
        if (!IsSpecial(path)) Check(path, visit, was);
        Show(path);
    }

    private void Show(string path)
    {
        _path = path;
        _waiting = null;
        _search.Text = "";
        ShowView(ViewFor(path));   // the view this folder was last seen in
        if (!_columns)
        {
            Watch(path);
            Reload();
        }
        ShowPlace();
    }

    /// <summary>The window's title and everything else that says where it is.</summary>
    private void ShowPlace()
    {
        string name = PlaceName(_path);
        _titleText.Text = name;
        Title = name;
        if (_tabs.Count > 1) BuildTabs();
        UpdateSidebarSelection();
        BuildPathBar();
        (_pathBar.Parent as ScrollViewer)?.ScrollToRightEnd();   // a long path: its end is what matters
        if (!Same(_sizingFor, _path)) StopSizes();
        KeepGit();
        KeepTidy();
        UpdateNavButtons();
        if (_emptyBtn != null) _emptyBtn.Visibility = InTrash ? Visibility.Visible : Visibility.Collapsed;
        UpdateHeader();
    }

    private void GoBack() { if (_at > 0) NavigateTo(_history[_at - 1], _at - 1); }
    private void GoForward() { if (_at < _history.Count - 1) NavigateTo(_history[_at + 1], _at + 1); }
    private void GoUp()
    {
        if (_columns && ColumnLeft()) return;
        if (IsVirtual) return;
        var parent = Directory.GetParent(_path.TrimEnd('\\'));
        NavigateTo(parent?.FullName ?? ThisPc);
    }

    private void UpdateNavButtons()
    {
        if (_backBtn != null) _backBtn.Opacity = _at > 0 ? 1 : 0.35;
        if (_forwardBtn != null) _forwardBtn.Opacity = _at < _history.Count - 1 ? 1 : 0.35;
    }

    /// <summary>Reads the folder on a worker thread and shows it; the selection is kept for the items that are still there.</summary>
    private async void Reload()
    {
        _missedChange = false;
        if (_columns) { foreach (var c in _cols.ToList()) ReadColumn(c); return; }
        int id = ++_loadId;
        string path = _path;
        bool hidden = _showHidden;
        var keep = new HashSet<string>(Selected.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        bool elsewhere = _shownPath != path;
        List<FinderItem> list;
        try
        {
            list = await ReadPlace(path, hidden, _watch, () => id == Volatile.Read(ref _loadId), (part, wait) =>
            {
                _waiting = wait;
                // The files of the place before do not stay under the name of this one. Read again, the ones that are there stay until all are read.
                if (elsewhere)
                {
                    Quietly(() => _items.Refill(part));
                    if (_shownPath != path) { _shownPath = path; ScrollOf(_list)?.ScrollToTop(); }
                    UpdatePreview();
                }
                UpdateCount();
            });
        }
        catch { list = new List<FinderItem>(); }
        if (id != _loadId || _instance != this) return;   // another folder was asked for meanwhile
        _waiting = null;
        if (list == null)
        {
            if (_shownPath != path) { UpdateCount(); return; }   // not there: Check goes back to where the window was
            list = new List<FinderItem>();
        }

        bool changed = false;
        Quietly(() => changed = _items.Refill(list));
        if (_shownPath != path) { _shownPath = path; ScrollOf(_list)?.ScrollToTop(); }   // another folder starts at its beginning
        if (_selectAfter != null)
        {
            var made = _items.FirstOrDefault(i => string.Equals(i.Path, _selectAfter, StringComparison.OrdinalIgnoreCase));
            _selectAfter = null;
            if (made != null) { _list.SelectedItems.Clear(); _list.SelectedItems.Add(made); _list.ScrollIntoView(made); if (IsActive && !_search.IsKeyboardFocused) FocusFiles(); }
        }
        else if (_selectMany is { } many && _items.Where(it => many.Contains(it.Path)).ToList() is { Count: > 0 } back) { _list.Select(back); _list.ScrollIntoView(back[0]); }
        else if (keep.Count > 0 && changed) _list.Select(_items.Where(it => keep.Contains(it.Path)));
        _selectMany = null;
        UpdatePreview();
        UpdateCount();
        ShowSizes();
        ShowGit();
        SuggestTidy();
    }

    private static List<FinderItem> ReadFolder(string dir, bool hidden, Func<bool> wanted)
    {
        var result = new List<FinderItem>();
        foreach (var fi in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            if (!wanted()) return result;
            try
            {
                var a = fi.Attributes;
                // Like Finder, files whose name starts with a dot are hidden too (the Hidden attribute alone misses them on Windows).
                if (!hidden && ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0 || fi.Name.StartsWith('.'))) continue;
                result.Add(ItemOf(fi));
            }
            catch { }
        }
        return result;
    }

    private static FinderItem ItemOf(FileSystemInfo fi)
    {
        bool isDir = (fi.Attributes & FileAttributes.Directory) != 0;
        long size = isDir ? 0 : ((FileInfo)fi).Length;
        string ext = isDir ? "" : fi.Extension;
        return new FinderItem
        {
            Name = fi.Name, Path = fi.FullName, IsDir = isDir, Size = size, Modified = fi.LastWriteTime,
            Kind = isDir ? Loc.T("Folder") : (string.IsNullOrEmpty(ext) ? Loc.T("Document") : Loc.F("{0} File", ext.TrimStart('.').ToUpperInvariant())),
            DateText = fi.LastWriteTime.ToString("g", CultureInfo.CurrentCulture),
            SizeText = isDir ? "--" : Bytes(size),
        };
    }

    /// <summary>
    /// What is in the Recycle Bin, read from the bin itself: for each deleted item Windows keeps the item ($R…) and a small record ($I…)
    /// with where it came from, its size and when it was deleted. This is one drive's bin, and of that only the part of the user <paramref name="sid"/>.
    /// </summary>
    private static List<FinderItem> ReadTrash(string root, string sid)
    {
        var result = new List<FinderItem>();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            var d = new DriveInfo(root);
            if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.Network) return result;
            string dir = Path.Combine(root, "$Recycle.Bin", sid);
            if (!Directory.Exists(dir)) return result;
            foreach (var meta in Directory.EnumerateFiles(dir, "$I*"))
            {
                try
                {
                    byte[] b = File.ReadAllBytes(meta);
                    if (b.Length < 28) continue;
                    long version = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8), stamp = BitConverter.ToInt64(b, 16);
                    // Version 2 (Windows 10 and later) stores the length of the path, version 1 a fixed 520 bytes.
                    string original = version >= 2
                        ? System.Text.Encoding.Unicode.GetString(b, 28, Math.Max(0, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28))).TrimEnd('\0')
                        : System.Text.Encoding.Unicode.GetString(b, 24, b.Length - 24).TrimEnd('\0');
                    string rPath = Path.Combine(dir, "$R" + Path.GetFileName(meta).Substring(2));
                    bool isDir = Directory.Exists(rPath);
                    if (!isDir && !File.Exists(rPath)) continue;   // the record of something already gone
                    string name = Path.GetFileName(original.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(name)) name = Path.GetFileName(rPath);
                    DateTime deleted = stamp > 0 ? DateTime.FromFileTime(stamp) : File.GetLastWriteTime(meta);
                    string ext = isDir ? "" : Path.GetExtension(name);
                    result.Add(new FinderItem
                    {
                        Name = name, Path = rPath, IsDir = isDir, Size = size, Modified = deleted, OriginalPath = original, MetaPath = meta,
                        Kind = isDir ? Loc.T("Folder") : (string.IsNullOrEmpty(ext) ? Loc.T("Document") : Loc.F("{0} File", ext.TrimStart('.').ToUpperInvariant())),
                        DateText = deleted.ToString("g", culture), SizeText = isDir ? "--" : Bytes(size),
                    });
                }
                catch { }
            }
        }
        catch { }
        return result;
    }

    /// <summary>Drive sizes the way Windows writes them (1 GB = 1024 MB), so they match what This PC shows there.</summary>
    internal static string DriveBytes(long b)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = b; int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{b} bytes" : (v >= 100 ? $"{v:0}" : $"{v:0.#}") + " " + units[u];   // no break between the number and its unit
    }

    internal static string Bytes(long b)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = b; int u = 0;
        while (v >= 1000 && u < units.Length - 1) { v /= 1000; u++; }
        return u == 0 ? $"{b} bytes" : $"{v:0.#} {units[u]}";
    }

    private bool Matches(object o)
    {
        string q = _search.Text?.Trim();
        return string.IsNullOrEmpty(q) || ((FinderItem)o).Name.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    private void UpdateCount()
    {
        if (_waiting != null) { _countText.Text = _waiting; return; }
        int shown = ShownView?.Count ?? 0;
        _countText.Text = shown == 1 ? Loc.T("1 item") : Loc.F("{0} items", shown);
    }

    // ---------------------------------------------------------------- watching the folder
    private void Watch(string path)
    {
        StopWatching();
        if (!IsSpecial(path)) _watch = new FolderWatch(path, () => Dispatcher.BeginInvoke(() => ReadAgain.Soon(_reloadTimer)));
    }

    private void StopWatching()
    {
        _watch?.Dispose();
        _watch = null;
    }
}
