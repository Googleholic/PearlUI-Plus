using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using PearUI.Native;

namespace PearUI.Launcher;

/// <summary>
/// Our own index of the names on one drive (or in one folder), for drives the Windows Search index does not cover. It is built once, on a
/// thread that gives way to everything else, and kept right by Windows saying what changes. Only names are read, never what is in a file.
/// Plain C# so the tests can link it.
/// </summary>
internal sealed class FileIndex : IDisposable
{
    /// <summary>After changes were missed, it is gone through again, but not sooner than this after the last time.</summary>
    private static readonly TimeSpan Rest = TimeSpan.FromMinutes(20);
    private const int MostWaiting = 20_000, MostGone = 200_000;

    private readonly object _gate = new();
    private readonly string[] _leaveAlone;
    private readonly TimeSpan _pause;
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    private volatile FileIndexStore _store;
    private QuietWatcher _watcher;
    private bool _building, _missed;
    private DateTime _built;
    private volatile bool _closed;

    public string Root { get; }
    public int Count => _store.Count;
    /// <summary>It has been gone through at least once.</summary>
    public bool Ready { get; private set; }
    public bool Building { get { lock (_gate) return _building; } }
    /// <summary>The drive tells about changes. Not every kind can.</summary>
    public bool Watched { get; private set; }

    /// <summary>Building has started or ended. On any thread.</summary>
    public event Action Changed;

    /// <param name="pause">How often changes are taken in at most, in milliseconds. On a busy drive there are hundreds a second, day and night.</param>
    public FileIndex(string root, IEnumerable<string> leaveAlone, int pause = 5000)
    {
        Root = root;
        _leaveAlone = leaveAlone.ToArray();
        _pause = TimeSpan.FromMilliseconds(pause);
        _store = new FileIndexStore(root);
    }

    public List<FileHit> Search(IReadOnlyList<string> words, int most, CancellationToken ct) => _store.Search(words, most, DateTime.UtcNow, ct);

    /// <summary>Goes through the drive when that has not been done, or when changes were missed since. Returns at once.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            if (_closed || _building || (Ready && (!_missed || DateTime.UtcNow - _built < Rest))) return;
            _building = true;
            _missed = false;
        }
        new Thread(Build) { IsBackground = true, Name = "PearUI.FileIndex " + Root, Priority = ThreadPriority.Lowest }.Start();
        Changed?.Invoke();
    }

    private void Build()
    {
        SetThreadPriority(GetCurrentThread(), 0x10000 /* THREAD_MODE_BACKGROUND_BEGIN: its disk use gives way too */);
        try
        {
            if (!Directory.Exists(Root)) { Missed(); return; }
            Watch();   // first, so that nothing changes unseen between reading a folder and watching it
            // The first time results come in as it goes; later the old ones stay until the new ones are complete.
            var store = Ready ? new FileIndexStore(Root) : _store;
            Walk(store, 0, Root);
            if (_closed) return;
            store.Trim();
            _store = store;
            Ready = true;
        }
        catch { Missed(); }   // the drive went away
        finally
        {
            CatchUp();
            Changed?.Invoke();
        }
    }

    private void Missed() { lock (_gate) _missed = true; }

    /// <summary>Takes in everything in a folder, the top ones first.</summary>
    private void Walk(FileIndexStore store, int id, string path)
    {
        var open = new Queue<(int Id, string Path)>();
        open.Enqueue((id, path));
        while (!_closed && !store.Full && open.TryDequeue(out var here))
        {
            var items = Read(here.Path);
            var ids = store.Add(here.Id, items);
            for (int i = 0; i < ids.Length; i++)
                if (ids[i] >= 0 && items[i].Folder && !items[i].Closed) open.Enqueue((ids[i], Path.Combine(here.Path, items[i].Name)));
        }
    }

    private static readonly EnumerationOptions Names = new() { IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };

    private List<(string Name, bool Folder, DateTime Changed, bool Closed, bool Unseen)> Read(string folder)
    {
        List<(string Name, FileAttributes Is, DateTime Changed)> found;
        try
        {
            found = new FileSystemEnumerable<(string, FileAttributes, DateTime)>(folder, (ref FileSystemEntry e) => (e.FileName.ToString(), e.Attributes, e.LastWriteTimeUtc.UtcDateTime), Names).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }   // gone, or not ours to read
        HashSet<string> beside = null;
        bool Beside(string name) => (beside ??= found.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)).Contains(name);
        string parent = Path.GetFileName(folder.TrimEnd('\\'));
        // Programs mark a folder that is only a cache with this file.
        if (found.Any(f => f.Name == "CACHEDIR.TAG")) return new();
        var items = new List<(string, bool, DateTime, bool, bool)>(found.Count);
        foreach (var (name, attributes, changed) in found)
            if (Look(Path.Combine(folder, name), name, attributes, parent, Beside) is { } look)
                items.Add((name, (attributes & FileAttributes.Directory) != 0, changed, look.Closed, look.Unseen));
        return items;
    }

    /// <summary>Null: not to be kept. Closed: kept, but its contents are not.</summary>
    private (bool Closed, bool Unseen)? Look(string path, string name, FileAttributes attributes, string parent, Func<string, bool> beside)
    {
        if ((attributes & FileAttributes.System) != 0 && (attributes & FileAttributes.Hidden) != 0) return null;
        if (FileNoise.LeftAlone(path, _leaveAlone)) return (true, true);
        if ((attributes & FileAttributes.Directory) == 0) return (false, false);
        if (FileNoise.Is(name, parent, beside)) return (true, true);
        // A link to somewhere else is found there. Files kept in the cloud are marked in the same way and are not links.
        return ((attributes & FileAttributes.ReparsePoint) != 0 && IsLink(path), false);
    }

    private static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget != null; } catch { return true; }
    }

    // ---------------------------------------------------------------- changes
    private void Watch()
    {
        lock (_gate) if (_watcher != null || _closed) return;
        QuietWatcher w = null;
        try
        {
            w = new QuietWatcher(Root, true, NotifyFilters.FileName | NotifyFilters.DirectoryName, _pause, Note, Missed, () => { Missed(); Unwatch(); });
            lock (_gate)
            {
                if (!_closed) { _watcher = w; Watched = true; w = null; }
            }
        }
        catch { Watched = false; }   // not every kind of drive can tell
        w?.Dispose();
    }

    private void Unwatch()
    {
        QuietWatcher w;
        lock (_gate) { (w, _watcher) = (_watcher, null); Watched = false; }
        w?.Dispose();
    }

    /// <summary>Takes in what changed, on the watcher's own thread: a drive that hangs holds up nothing else. While the drive is gone through, it is kept for later.</summary>
    private void Note(IReadOnlyCollection<string> paths)
    {
        var kept = new List<string>();
        foreach (string p in paths) if (!FileNoise.Inside(Root, p) && !FileNoise.LeftAlone(p, _leaveAlone)) kept.Add(p);
        if (kept.Count == 0 || _closed) return;
        lock (_gate)
        {
            if (_building)
            {
                if (_changed.Count + kept.Count > MostWaiting) _missed = true; else _changed.UnionWith(kept);
                return;
            }
        }
        Take(kept);
    }

    private void Take(IEnumerable<string> paths)
    {
        try
        {
            foreach (string p in paths.OrderBy(p => p.Length)) { if (_closed) return; Check(p); }
            if (_store.Gone > MostGone) Missed();
        }
        catch { Missed(); }
    }

    /// <summary>The end of going through the drive: what changed meanwhile, until nothing is left. Only then does the watcher take changes in itself.</summary>
    private void CatchUp()
    {
        while (true)
        {
            string[] waiting;
            lock (_gate)
            {
                if (_changed.Count == 0 || _closed) { _building = false; _built = DateTime.UtcNow; return; }
                waiting = _changed.ToArray();
                _changed.Clear();
            }
            Take(waiting);
        }
    }

    /// <summary>Makes the index say about one path what the disk says. Folders come before what is in them, so the parent is known if it is to be known at all.</summary>
    private void Check(string path)
    {
        var store = _store;
        int id = store.Find(path, out bool closed);
        if (closed || id == 0) return;
        var info = new FileInfo(path);   // says what a folder is as well
        bool there = (int)info.Attributes != -1;
        if (id > 0) { if (!there) store.Remove(id); return; }
        if (!there || Path.GetDirectoryName(path) is not { } folder) return;
        int parent = store.Find(folder, out closed);
        if (parent < 0 || closed) return;
        string name = Path.GetFileName(path);
        bool isFolder = (info.Attributes & FileAttributes.Directory) != 0;
        if (Look(path, name, info.Attributes, Path.GetFileName(folder), n => Path.Exists(Path.Combine(folder, n))) is not { } look) return;
        int added = store.Add(parent, new[] { (name, isFolder, info.LastWriteTimeUtc, look.Closed, look.Unseen) })[0];
        if (added >= 0 && isFolder && !look.Closed) Walk(store, added, path);
    }

    public void Dispose()
    {
        _closed = true;
        Unwatch();
        lock (_gate) _changed.Clear();
        _store = new FileIndexStore(Root);
    }

    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr thread, int priority);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
}
