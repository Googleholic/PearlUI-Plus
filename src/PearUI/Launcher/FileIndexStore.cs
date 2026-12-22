using System.Runtime.InteropServices;
using System.Text;

namespace PearUI.Launcher;

/// <summary>
/// The names of everything on one drive, kept small: the names as bytes behind each other in pages, three more bytes for each, and what is in one
/// folder kept as runs of entries, so that no entry has to say where it is. Going through half a million names takes some milliseconds.
/// Safe to search while it is being filled or changed. Plain C# so the tests can link it.
/// </summary>
internal sealed class FileIndexStore
{
    [Flags]
    private enum Is : byte { Folder = 1, Closed = 2, Gone = 4, Unseen = 8 }

    /// <summary>Pages stay below the size from which .NET puts memory in a heap that it rarely tidies, and nothing is copied when the index grows.</summary>
    private const int PageBytes = 64 * 1024, Step = 16;

    private sealed class Page
    {
        public int First, Count, Bytes;
        /// <summary>Each name ends with a 0, so that nothing is found across two.</summary>
        public byte[] Names = new byte[1024];
        /// <summary>Where every 16th name starts.</summary>
        public ushort[] Starts = new ushort[8];
        public ushort[] Day = new ushort[64];
        public Is[] Is = new Is[64];

        /// <summary>No more is added to it.</summary>
        public void Close()
        {
            Array.Resize(ref Names, Bytes);
            Array.Resize(ref Starts, (Count + Step - 1) / Step);
            Array.Resize(ref Day, Count);
            Array.Resize(ref Is, Count);
        }

        public int StartOf(int slot)
        {
            int at = Starts[slot / Step];
            for (int skip = slot % Step; skip > 0; skip--) at += Names.AsSpan(at).IndexOf((byte)0) + 1;
            return at;
        }

        public ReadOnlySpan<byte> Name(int slot)
        {
            var from = Names.AsSpan(StartOf(slot));
            return from[..from.IndexOf((byte)0)];
        }
    }

    private const int Root = 0;
    private static readonly DateTime DayZero = new(1990, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly object _gate = new();
    private readonly string _root;
    private readonly int _most;
    private readonly List<Page> _pages = new();
    private int _count = 1, _gone;   // entry 0 is the drive itself and has no page

    // Runs: entries added one after the other to the same folder. A drive that is gone through folder by folder gives runs whose folders come in
    // order, so those of a folder are looked up by halving. Only what is added out of order later needs a list of its own.
    private readonly List<int> _runStart = new(), _runParent = new();
    private readonly List<byte> _runDepth = new();   // how many folders its entries are in
    private int _inOrder;
    private bool _outOfOrder;
    private readonly Dictionary<int, int> _late = new(), _before = new();   // folder -> its newest late run -> the one before

    /// <param name="root">"F:\", or a folder.</param>
    public FileIndexStore(string root, int most = 1_000_000)
    {
        _root = root.EndsWith('\\') ? root : root + "\\";
        _most = most;
    }

    public int Count { get { lock (_gate) return _count - 1 - _gone; } }
    /// <summary>Entries that are gone but still take room.</summary>
    public int Gone { get { lock (_gate) return _gone; } }
    /// <summary>No more is taken: the drive holds more than is worth keeping in memory.</summary>
    public bool Full { get { lock (_gate) return _count > _most; } }

    /// <summary>What it takes in memory, about.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
                return _pages.Sum(p => (long)p.Names.Length + p.Starts.Length * 2 + p.Day.Length * 2 + p.Is.Length + 150) + _runStart.Capacity * 9L + (_late.Count + _before.Count) * 24L;
        }
    }

    /// <summary>Lets go of the room kept for more. Call when the drive has been gone through.</summary>
    public void Trim()
    {
        lock (_gate)
        {
            _runStart.TrimExcess();
            _runParent.TrimExcess();
            _runDepth.TrimExcess();
        }
    }

    // ---------------------------------------------------------------- entries
    private Page PageOf(int id)
    {
        int low = 0, high = _pages.Count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (_pages[mid].First <= id) low = mid; else high = mid - 1;
        }
        return _pages[low];
    }

    private Is IsOf(int id) { if (id == Root) return Is.Folder | Is.Unseen; var p = PageOf(id); return p.Is[id - p.First]; }

    private string NameOf(int id) { var p = PageOf(id); return Encoding.UTF8.GetString(p.Name(id - p.First)); }

    private string PathOf(int id)
    {
        var parts = new Stack<string>();
        for (int e = id; e != Root; e = ParentOf(e)) parts.Push(NameOf(e));
        return _root + string.Join('\\', parts);
    }

    // ---------------------------------------------------------------- runs
    private int RunOf(int id)
    {
        int at = CollectionsMarshal.AsSpan(_runStart).BinarySearch(id);
        return at >= 0 ? at : ~at - 1;
    }

    private int ParentOf(int id) => _runParent[RunOf(id)];
    private int RunEnd(int run) => run + 1 < _runStart.Count ? _runStart[run + 1] : _count;

    /// <summary>The runs of what is in a folder.</summary>
    private List<int> RunsOf(int folder)
    {
        var runs = new List<int>(1);
        int at = CollectionsMarshal.AsSpan(_runParent)[.._inOrder].BinarySearch(folder);
        if (at >= 0) runs.Add(at);
        if (_late.TryGetValue(folder, out int run))
            do runs.Add(run); while (_before.TryGetValue(run, out run));
        return runs;
    }

    private void StartRun(int parent)
    {
        int run = _runStart.Count;
        _outOfOrder |= run > 0 && parent <= _runParent[run - 1];
        _runDepth.Add((byte)(parent == Root ? 0 : Math.Min(254, _runDepth[RunOf(parent)] + 1)));
        _runStart.Add(_count);
        _runParent.Add(parent);
        if (!_outOfOrder) { _inOrder++; return; }
        if (_late.TryGetValue(parent, out int newest)) _before[run] = newest;
        _late[parent] = run;
    }

    /// <summary>A late run with nothing left in it is not looked through again.</summary>
    private void DropRun(int run)
    {
        if (run < _inOrder) return;
        for (int e = _runStart[run], end = RunEnd(run); e < end; e++) if ((IsOf(e) & Is.Gone) == 0) return;
        if (run == _runStart.Count - 1) return;   // more can still be added to the last one
        int parent = _runParent[run];
        if (!_late.TryGetValue(parent, out int at)) return;
        if (at == run)
        {
            if (_before.Remove(run, out int older)) _late[parent] = older; else _late.Remove(parent);
            return;
        }
        while (_before.TryGetValue(at, out int next))
        {
            if (next == run) { if (_before.Remove(run, out int older)) _before[at] = older; else _before.Remove(at); return; }
            at = next;
        }
    }

    // ---------------------------------------------------------------- changes
    /// <summary>Adds what is in one folder. Returns the number of each, in the same order; -1 for one that was not taken.</summary>
    /// <param name="closed">Its contents are never looked at. <paramref name="unseen"/>: it is not shown as a result either.</param>
    public int[] Add(int parent, IReadOnlyList<(string Name, bool Folder, DateTime Changed, bool Closed, bool Unseen)> items)
    {
        var ids = new int[items.Count];
        lock (_gate)
        {
            bool there = parent >= 0 && parent < _count && (IsOf(parent) & Is.Gone) == 0;
            for (int i = 0; i < ids.Length; i++)
            {
                var (name, folder, changed, closed, unseen) = items[i];
                ids[i] = there ? AddOne(parent, name, changed, (folder ? Is.Folder : 0) | (closed ? Is.Closed : 0) | (unseen ? Is.Unseen : 0)) : -1;
            }
        }
        return ids;
    }

    private int AddOne(int parent, string name, DateTime changed, Is about)
    {
        int bytes = Encoding.UTF8.GetByteCount(name);
        if (_count > _most || bytes is 0 or >= PageBytes || name.Contains('\0')) return -1;
        var page = _pages.Count > 0 ? _pages[^1] : null;
        if (page == null || page.Bytes + bytes + 1 > PageBytes)
        {
            page?.Close();
            _pages.Add(page = new Page { First = _count });
        }
        int slot = page.Count;
        Room(ref page.Names, page.Bytes + bytes + 1, PageBytes);
        Room(ref page.Starts, slot / Step + 1, int.MaxValue);
        Room(ref page.Day, slot + 1, int.MaxValue);
        Room(ref page.Is, slot + 1, int.MaxValue);
        if (slot % Step == 0) page.Starts[slot / Step] = (ushort)page.Bytes;
        Encoding.UTF8.GetBytes(name, page.Names.AsSpan(page.Bytes));
        page.Names[page.Bytes + bytes] = 0;
        page.Day[slot] = (ushort)Math.Clamp((changed - DayZero).TotalDays, 0, ushort.MaxValue);
        page.Is[slot] = about;
        if (_runStart.Count == 0 || _runParent[^1] != parent) StartRun(parent);
        page.Bytes += bytes + 1;
        page.Count++;
        return _count++;
    }

    private static void Room<T>(ref T[] list, int needed, int most)
    {
        if (needed > list.Length) Array.Resize(ref list, Math.Min(most, Math.Max(needed, list.Length * 2)));
    }

    /// <summary>The number of the entry with this path: 0 is the drive itself, -1 is not here. <paramref name="closed"/>: it is in a folder whose contents are not kept.</summary>
    public int Find(string path, out bool closed)
    {
        closed = false;
        if (path.Length + 1 == _root.Length && _root.StartsWith(path, StringComparison.OrdinalIgnoreCase)) return Root;
        if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return -1;
        lock (_gate)
        {
            int at = Root;
            foreach (string part in path[_root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if ((IsOf(at) & Is.Closed) != 0) { closed = true; return -1; }
                if ((at = Child(at, part)) < 0) return -1;
            }
            return at;
        }
    }

    private int Child(int folder, string name)
    {
        Span<char> chars = stackalloc char[512];
        foreach (int run in RunsOf(folder))
            for (int id = _runStart[run], end = RunEnd(run); id < end;)
            {
                // Name after name in one page, without looking for each from the start.
                var page = PageOf(id);
                int slot = id - page.First, to = Math.Min(end - page.First, page.Count);
                for (var rest = page.Names.AsSpan(page.StartOf(slot)); slot < to; slot++)
                {
                    int length = rest.IndexOf((byte)0);
                    // A UTF-16 character takes one to three bytes: most names need not be read.
                    if ((page.Is[slot] & Is.Gone) == 0 && length >= name.Length && length <= name.Length * 3)
                    {
                        var here = length <= chars.Length ? chars : new char[length];
                        if (here[..Encoding.UTF8.GetChars(rest[..length], here)].Equals(name, StringComparison.OrdinalIgnoreCase)) return page.First + slot;
                    }
                    rest = rest[(length + 1)..];
                }
                id = page.First + to;
            }
        return -1;
    }

    /// <summary>Takes an entry out, with everything in it.</summary>
    public void Remove(int id)
    {
        lock (_gate)
        {
            if (id <= Root || id >= _count || (IsOf(id) & Is.Gone) != 0) return;
            var open = new Stack<int>();
            open.Push(id);
            while (open.TryPop(out int e))
            {
                var page = PageOf(e);
                ref var about = ref page.Is[e - page.First];
                if ((about & Is.Gone) != 0) continue;
                about |= Is.Gone;
                _gone++;
                if ((about & Is.Folder) == 0) continue;
                foreach (int run in RunsOf(e))
                    for (int c = _runStart[run], end = RunEnd(run); c < end; c++) open.Push(c);
            }
            DropRun(RunOf(id));
        }
    }

    // ---------------------------------------------------------------- search
    /// <summary>The best <paramref name="most"/> for these words, best first.</summary>
    public List<FileHit> Search(IReadOnlyList<string> words, int most, DateTime now, CancellationToken ct)
    {
        if (words.Count == 0 || most <= 0) return new();
        var best = new PriorityQueue<int, double>();   // the worst of them on top
        int today = (int)(now - DayZero).TotalDays;
        lock (_gate)
        {
            // A name is looked at once, for the first of the words it holds: `seen` says which entries an earlier word has had.
            var seen = words.Count > 1 ? new HashSet<int>() : null;
            var above = words.Count > 1 ? new Dictionary<(int, string), bool>() : null;   // what is in one folder has the same folders above it
            foreach (string word in words.OrderByDescending(w => w.Length))
            {
                var look = new Pattern(word);
                int run = 0;
                foreach (var page in _pages)
                {
                    if (ct.IsCancellationRequested) return new();
                    var names = page.Names.AsSpan(0, page.Bytes);
                    int slot = 0, start = 0;   // the name last found, and where it starts
                    for (int from = 0; from < names.Length;)
                    {
                        int at = look.In(names[from..]);
                        if (at < 0) break;
                        at += from;
                        // Which name that is: from the last 16th before it, or from the last one found.
                        int step = Math.Max(slot / Step, StepAt(page, at, slot / Step));
                        if (step > slot / Step) (slot, start) = (step * Step, page.Starts[step]);
                        int end;
                        while ((end = start + names[start..].IndexOf((byte)0)) < at) (slot, start) = (slot + 1, end + 1);
                        from = end + 1;   // the word can be in this name twice: once is enough
                        int id = page.First + slot;
                        if ((page.Is[slot] & (Is.Gone | Is.Unseen)) != 0 || (seen != null && !seen.Add(id))) continue;
                        while (RunEnd(run) <= id) run++;
                        double score = ScoreOf(id, names[start..end], page.Is[slot], today - page.Day[slot], run, words, above);
                        if (score <= 0) continue;
                        if (best.Count < most) best.Enqueue(id, score);
                        else best.EnqueueDequeue(id, score);
                    }
                }
            }
            var result = new List<FileHit>(best.Count);
            while (best.TryDequeue(out int id, out double score)) result.Add(new FileHit(PathOf(id), (IsOf(id) & Is.Folder) != 0, score));
            result.Reverse();
            return result;
        }
    }

    /// <summary>The last 16th name that starts at or before a byte.</summary>
    private static int StepAt(Page page, int at, int low)
    {
        int high = (page.Count - 1) / Step;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (page.Starts[mid] <= at) low = mid; else high = mid - 1;
        }
        return low;
    }

    private double ScoreOf(int id, ReadOnlySpan<byte> bytes, Is about, int days, int run, IReadOnlyList<string> words, Dictionary<(int, string), bool> above)
    {
        Span<char> chars = bytes.Length <= 512 ? stackalloc char[bytes.Length] : new char[bytes.Length];
        var name = chars[..Encoding.UTF8.GetChars(bytes, chars)];
        return FileRank.Score(name, words, (about & Is.Folder) != 0, days, _runDepth[run], above == null ? null : word =>
            above.TryGetValue((run, word), out bool known) ? known : above[(run, word)] = Above(id, word));
    }

    private bool Above(int id, string word)
    {
        for (int p = ParentOf(id); p > Root; p = ParentOf(p))
            if (NameOf(p).Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>A word to look for in the names. Capitals count as small letters for a to z; other letters are looked for as typed, and both ways.</summary>
    private sealed class Pattern
    {
        private const string Common = "eaoitnsrlcdm_-. 0123upghb";
        private readonly byte[] _small, _big;
        private readonly bool _ascii;
        private readonly int _rare;

        public Pattern(string word)
        {
            (_small, _big) = (Encoding.UTF8.GetBytes(word.ToLowerInvariant()), Encoding.UTF8.GetBytes(word.ToUpperInvariant()));
            _ascii = System.Text.Ascii.IsValid(word);
            // Looking for the letter that is seen least passes over most names at once.
            if (_ascii) _rare = Enumerable.Range(0, _small.Length).MaxBy(i => Common.IndexOf((char)_small[i]) is >= 0 and var often ? often : Common.Length);
        }

        /// <summary>Where it first is, or -1.</summary>
        public int In(ReadOnlySpan<byte> names)
        {
            for (int from = _rare; from < names.Length; from++)
            {
                int next = names[from..].IndexOfAny(_small[_rare], _big[_rare]);
                if (next < 0) return -1;
                from += next;
                var rest = names[(from - _rare)..];
                if (_ascii ? rest.Length >= _small.Length && System.Text.Ascii.EqualsIgnoreCase(rest[.._small.Length], _small) : Same(rest)) return from - _rare;
            }
            return -1;
        }

        private bool Same(ReadOnlySpan<byte> here)
        {
            if (_small.Length != _big.Length) return here.StartsWith(_small) || here.StartsWith(_big);
            if (here.Length < _small.Length) return false;
            for (int i = 0; i < _small.Length; i++) if (here[i] != _small[i] && here[i] != _big[i]) return false;
            return true;
        }
    }
}
