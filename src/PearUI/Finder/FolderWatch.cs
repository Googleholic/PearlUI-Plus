using System.IO;

namespace PearUI.Finder;

/// <summary>
/// Says when something in a folder changes. Starting and stopping to watch both open the folder, so both are done in the background. What
/// changed between reading the folder and the watch being ready is noticed too: the folder's own date is then another one.
/// </summary>
internal sealed class FolderWatch : IDisposable
{
    private readonly string _path;
    private readonly Action _changed;
    private readonly string[] _only;
    private readonly object _lock = new();
    private FileSystemWatcher _watcher;
    private DateTime? _read, _ready;
    private volatile bool _closed;

    /// <param name="changed">Called on any thread.</param>
    /// <param name="only">The names that matter; all of them when there are none.</param>
    public FolderWatch(string path, Action changed, params string[] only)
    {
        (_path, _changed, _only) = (path, changed, only);
        _ = Disk.Ask(path, Start, () => !_closed);
    }

    private bool Start()
    {
        FileSystemWatcher w = null;
        try
        {
            w = new FileSystemWatcher(_path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            FileSystemEventHandler h = (_, _) => Tell();
            foreach (string name in _only) w.Filters.Add(name);
            w.Created += h; w.Deleted += h; w.Changed += h;
            w.Renamed += (_, _) => Tell();
            w.Error += (_, _) => Tell();   // more changed at once than Windows could say, or the folder is gone: it is read again
            w.EnableRaisingEvents = true;
            var stamp = Directory.GetLastWriteTimeUtc(_path);
            bool missed;
            lock (_lock)
            {
                if (!_closed) { _watcher = w; w = null; }
                _ready = stamp;
                missed = _read != null && _read != stamp;
            }
            if (missed) Tell();
        }
        catch { }   // gone, or a drive that can't be watched
        try { w?.Dispose(); } catch { }   // closed meanwhile
        return true;
    }

    /// <summary>The folder is about to be read. Asks the disk: not for the UI thread.</summary>
    public void Reading()
    {
        if (_ready != null || _closed) return;
        DateTime stamp;
        try { stamp = Directory.GetLastWriteTimeUtc(_path); } catch { return; }
        lock (_lock) if (_ready == null) _read = stamp;   // ready by now: whatever changes from here on is reported
    }

    private void Tell() { if (!_closed) _changed(); }

    public void Dispose()
    {
        FileSystemWatcher w;
        lock (_lock)
        {
            if (_closed) return;
            _closed = true;
            (w, _watcher) = (_watcher, null);
        }
        if (w != null) _ = Disk.Ask(_path, () => { try { w.Dispose(); } catch { } return true; });
    }
}
