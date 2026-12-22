using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

internal sealed partial class FinderItem
{
    /// <summary>What a folder holds, once it has been worked out.</summary>
    public FolderSizes.Total? Inside { get; private set; }
    public string SizeLabel => Inside is { } t ? (t.Partial ? "≥ " : "") + FinderWindow.Bytes(t.Size) : SizeText;
    public long SortSize => Inside?.Size ?? Size;

    public void SetInside(FolderSizes.Total? total)
    {
        if (Inside == total) return;
        Inside = total;
        Tell(nameof(SizeLabel));
    }
}

/// <summary>The sizes of folders in the list view, when that is switched on. Not on cloud and network drives: there it is only done when asked for, see <see cref="DriveUse"/>.</summary>
internal sealed partial class FinderWindow
{
    private CancellationTokenSource _sizing;
    private string _sizingFor;
    private readonly HashSet<string> _sizesAsked = new(StringComparer.OrdinalIgnoreCase);

    private void StopSizes()
    {
        _sizing?.Cancel();
        _sizing = null;
        _sizingFor = null;
        _sizesAsked.Clear();
    }

    /// <summary>Fills in what is known and has the rest worked out. Called whenever the list, the view or the setting changed.</summary>
    private async void ShowSizes()
    {
        bool on = SettingsStore.Current.FinderFolderSizes;
        if (!on || !IsVisible || CurrentView != View.List || IsVirtual || _shownPath != _path || !Same(_sizingFor, _path)) StopSizes();
        if (!on) foreach (var it in _items) it.SetInside(null);
        if (!on || !IsVisible || CurrentView != View.List || IsVirtual || _shownPath != _path) return;

        var ask = new List<string>();
        foreach (var it in _items)
        {
            if (!it.IsDir) continue;
            if (FolderSizes.Shared.Known(it.Path, it.Modified.ToUniversalTime()) is { } known) it.SetInside(known);
            else if (_sizesAsked.Add(it.Path)) ask.Add(it.Path);
        }
        string path = _path;
        _sizingFor = path;
        if (ask.Count > 0)
        {
            var stop = _sizing ??= new CancellationTokenSource();
            try
            {
                string drive = await Disk.Ask(path, () => CloudFiles.LocalDrive(path), () => !stop.IsCancellationRequested);
                if (drive == null || stop.IsCancellationRequested) return;
                await FolderSizes.Shared.Run(drive, ask, found => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!stop.IsCancellationRequested) TakeSizes(found); }), aside: true, stop.Token);
            }
            catch (Exception ex) { ErrorLog.Note(ex); return; }
            if (stop.IsCancellationRequested) return;
        }
        // Sorted by size: put in order once, not with every number that comes in.
        if (_sortKey == "Size") _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_sortKey == "Size" && Same(_sizingFor, _path)) SortAgain(); });
    }

    private void TakeSizes(List<FolderSizes.Found> found)
    {
        var done = found.Where(f => f.Done).ToDictionary(f => f.Path, f => f.Total, StringComparer.OrdinalIgnoreCase);
        if (done.Count == 0) return;
        foreach (var it in _items) if (it.IsDir && done.TryGetValue(it.Path, out var total)) it.SetInside(total);
        foreach (string path in done.Keys) _sizesAsked.Remove(path);   // changed later on: worked out again
    }

    private void SortAgain()
    {
        var folders = _view.Cast<FinderItem>().TakeWhile(i => i.IsDir).ToList();
        var right = new ItemComparer { Key = _sortKey, Asc = _sortAsc };
        if (Enumerable.Range(1, Math.Max(0, folders.Count - 1)).All(i => right.Compare(folders[i - 1], folders[i]) <= 0)) return;
        bool focused = _list.IsKeyboardFocusWithin;
        Quietly(_view.Refresh);
        if (focused && !_list.IsKeyboardFocusWithin) FocusList(_list);
    }

    /// <summary>F5: the sizes too are worked out anew.</summary>
    private void Refresh()
    {
        if (!IsVirtual) FolderSizes.Shared.Forget(_path);
        StopSizes();
        Reload();
    }
}
