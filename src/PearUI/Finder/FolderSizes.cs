using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace PearUI.Finder;

/// <summary>
/// How much is in a folder, everything below it included. Worked out from the listings alone: no file is opened, so nothing in the cloud is
/// fetched. Links are not followed, one drive is walked once at a time, and what was found is remembered for a while. Plain C# so the tests can link it.
/// </summary>
internal sealed class FolderSizes
{
    /// <param name="Online">The part of <paramref name="Size"/> that is only in the cloud.</param>
    /// <param name="Partial">Some of it could not be looked into.</param>
    public readonly record struct Total(long Size, long Online, bool Partial);

    /// <param name="Done">Otherwise it is what was counted so far.</param>
    public readonly record struct Found(string Path, Total Total, bool Done);

    public readonly record struct Child(string Path, string Name, bool IsDir, bool IsLink, long Size, bool Online);

    public static readonly FolderSizes Shared = new();

    private const int Deep = 3;            // how far below the folder asked for totals are remembered, so going into it shows them at once
    private const int BatchEvery = 300;    // ms
    private static readonly TimeSpan Keeps = TimeSpan.FromMinutes(10), Settles = TimeSpan.FromSeconds(30);

    private readonly int _most;
    private readonly Func<DateTime> _now;
    private readonly Dictionary<string, (Total Total, DateTime At)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _doors = new(StringComparer.OrdinalIgnoreCase);

    public FolderSizes(int most = 20_000, Func<DateTime> now = null) => (_most, _now) = (most, now ?? (() => DateTime.UtcNow));

    // ---------------------------------------------------------------- what is remembered
    /// <param name="changed">When the folder itself last changed (UTC): a total from before that is out of date, unless it is only seconds old, for folders that change all the time.</param>
    public Total? Known(string folder, DateTime changed = default)
    {
        lock (_known)
        {
            if (!_known.TryGetValue(Key(folder), out var known)) return null;
            var age = _now() - known.At;
            return age > Keeps || changed > known.At && age > Settles ? null : known.Total;
        }
    }

    private Total? Since(string folder, DateTime when)
    {
        lock (_known) return _known.TryGetValue(Key(folder), out var known) && known.At >= when ? known.Total : null;
    }

    public int Count { get { lock (_known) return _known.Count; } }

    /// <summary>Forgets a folder, what is in it, and those it is in.</summary>
    public void Forget(string folder)
    {
        string key = Key(folder);
        lock (_known)
            foreach (string k in _known.Keys.Where(k => Inside(k, key) || Inside(key, k)).ToList()) _known.Remove(k);
    }

    private void Keep(string folder, Total total, DateTime at)
    {
        lock (_known)
        {
            _known[Key(folder)] = (total, at);
            if (_known.Count <= _most) return;
            foreach (string k in _known.OrderBy(k => k.Value.At).Take(_known.Count - _most * 3 / 4).Select(k => k.Key).ToList()) _known.Remove(k);
        }
    }

    private static string Key(string folder) => folder.TrimEnd('\\');
    private static bool Inside(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');

    // ---------------------------------------------------------------- walking
    /// <summary>
    /// Works out these folders one after the other. Ends early, without an error, when it is stopped. Links among them are left out.
    /// </summary>
    /// <param name="drive">The drive they are on: a second walk there waits for the first.</param>
    /// <param name="found">Called on the walking thread, a few times a second at most.</param>
    /// <param name="aside">Nobody is waiting for it: the disk serves everything else first.</param>
    public async Task Run(string drive, IReadOnlyList<string> folders, Action<List<Found>> found, bool aside, CancellationToken stop)
    {
        var door = _doors.GetOrAdd(drive, _ => new SemaphoreSlim(1));
        var asked = _now();
        try { await door.WaitAsync(stop).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        try
        {
            await Task.Factory.StartNew(() =>
            {
                // A thread of its own, so its priority goes with it.
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                if (aside) SetThreadPriority(GetCurrentThread(), 0x00010000 /* THREAD_MODE_BACKGROUND_BEGIN */);
                try { Walk(folders, asked, found, stop); }
                catch (OperationCanceledException) { }
                finally { if (aside) SetThreadPriority(GetCurrentThread(), 0x00020000 /* THREAD_MODE_BACKGROUND_END */); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
        }
        finally { door.Release(); }
    }

    private void Walk(IReadOnlyList<string> folders, DateTime asked, Action<List<Found>> found, CancellationToken stop)
    {
        var batch = new List<Found>();
        var since = Stopwatch.StartNew();
        void Send()
        {
            if (batch.Count > 0) found(batch);
            batch = new();
            since.Restart();
        }
        foreach (string folder in folders)
        {
            stop.ThrowIfCancellationRequested();
            if (Since(folder, asked) is { } known) { batch.Add(new(folder, known, true)); continue; }   // the walk before this one came by here
            try { if (CloudFiles.IsLink(folder, File.GetAttributes(folder))) continue; } catch { continue; }   // gone
            var total = Measure(folder, stop, soFar =>
            {
                if (since.ElapsedMilliseconds < BatchEvery) return;
                batch.Add(new(folder, soFar, false));
                Send();
            });
            batch.Add(new(folder, total, true));
            if (since.ElapsedMilliseconds >= BatchEvery) Send();
        }
        Send();
    }

    private sealed class Node
    {
        public string Path;
        public Node Up;
        public int Depth, Open;   // Open: folders in it that are not counted yet
        public long Size, Online;
        public bool Partial;
    }

    /// <summary>One folder with everything in it. No recursion: folders can be thousands deep.</summary>
    private Total Measure(string folder, CancellationToken stop, Action<Total> soFar)
    {
        var at = _now();
        var todo = new Stack<Node>();
        todo.Push(new Node { Path = folder });
        long size = 0, online = 0;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var node = todo.Pop();
            var inside = new List<string>();
            try
            {
                foreach (var e in Entries(node.Path))
                {
                    if (e.Folder == null)
                    {
                        node.Size += e.Size;
                        if (CloudFiles.IsPlaceholder(e.Attributes)) node.Online += e.Size;
                        continue;
                    }
                    stop.ThrowIfCancellationRequested();
                    string path = Path.Join(node.Path, e.Folder);
                    if (CloudFiles.IsFarFolder(e.Attributes)) node.Partial = true;
                    else if (!CloudFiles.IsLink(path, e.Attributes)) inside.Add(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { node.Partial = true; }
            size += node.Size;
            online += node.Online;
            node.Open = inside.Count;
            foreach (string path in inside) todo.Push(new Node { Path = path, Up = node, Depth = node.Depth + 1 });

            // A folder is done when the last one in it is, and then perhaps the one it is in.
            for (var n = node; n.Open == 0; n = n.Up)
            {
                var total = new Total(n.Size, n.Online, n.Partial);
                if (n.Depth <= Deep) Keep(n.Path, total, at);
                if (n.Up == null) return total;
                n.Up.Size += n.Size;
                n.Up.Online += n.Online;
                n.Up.Partial |= n.Partial;
                n.Up.Open--;
            }
            soFar(new Total(size, online, false));
        }
    }

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false, BufferSize = 64 * 1024 };

    /// <summary>What the listing says about each thing in a folder. A link to a file has no size of its own there, so it needs no looking at.</summary>
    private static FileSystemEnumerable<(string Folder, long Size, FileAttributes Attributes)> Entries(string folder) =>
        new(folder, (ref FileSystemEntry e) => (e.Attributes & FileAttributes.Directory) != 0 ? (e.FileName.ToString(), 0L, e.Attributes) : (null, e.Length, e.Attributes), Everything);

    /// <summary>What is directly in a folder.</summary>
    public static List<Child> List(string folder)
    {
        var all = new FileSystemEnumerable<(string Name, long Size, FileAttributes Attributes)>(folder, (ref FileSystemEntry e) => (e.FileName.ToString(), e.Length, e.Attributes), Everything);
        return all.Select(e =>
        {
            string path = Path.Join(folder, e.Name);
            bool dir = (e.Attributes & FileAttributes.Directory) != 0;
            return new Child(path, e.Name, dir, dir && CloudFiles.IsLink(path, e.Attributes), dir ? 0 : e.Size, CloudFiles.IsPlaceholder(e.Attributes));
        }).ToList();
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
