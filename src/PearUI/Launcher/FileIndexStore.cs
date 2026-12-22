using System.Text;

namespace PearUI.Launcher;

/// <summary>
/// The names of everything on one drive, kept small: each name once, as bytes behind each other, and a few numbers per entry instead of an
/// object. Going through half a million names takes some milliseconds. Safe to search while it is being filled or changed. Plain C# so the tests can link it.
/// </summary>
internal sealed class FileIndexStore
{
    [Flags]
    private enum Is : byte { Folder = 1, Closed = 2, Gone = 4, Unseen = 8 }

    private struct Entry
    {
        public int Parent, Name, FirstChild, Next;
        public ushort Day, Length;
        public Is Is;
    }

    private const int Root = 0;
    private static readonly DateTime DayZero = new(1990, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly object _gate = new();
    private readonly string _root;
    private readonly int _most;
    private Entry[] _entries = new Entry[1024];
    private byte[] _names = new byte[32 * 1024];
    private int _count, _bytes, _gone;

    /// <param name="root">"F:\", or a folder.</param>
    public FileIndexStore(string root, int most = 1_000_000)
    {
        _root = root.EndsWith('\\') ? root : root + "\\";
        _most = most;
        _entries[0] = new Entry { Parent = -1, FirstChild = -1, Next = -1, Is = Is.Folder | Is.Unseen };
        _count = 1;
    }

    public int Count { get { lock (_gate) return _count - 1 - _gone; } }
    /// <summary>Entries that are gone but still take room.</summary>
    public int Gone { get { lock (_gate) return _gone; } }
    /// <summary>No more is taken: the drive holds more than is worth keeping in memory.</summary>
    public bool Full { get { lock (_gate) return _count > _most; } }

    /// <summary>Adds what is in one folder. Returns the number of each, in the same order; -1 for one that was not taken.</summary>
    /// <param name="closed">Its contents are never looked at. <paramref name="unseen"/>: it is not shown as a result either.</param>
    public int[] Add(int parent, IReadOnlyList<(string Name, bool Folder, DateTime Changed, bool Closed, bool Unseen)> items)
    {
        var ids = new int[items.Count];
        lock (_gate)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                var (name, folder, changed, closed, unseen) = items[i];
                ids[i] = AddOne(parent, name, folder, changed, (closed ? Is.Closed : 0) | (unseen ? Is.Unseen : 0));
            }
        }
        return ids;
    }

    private int AddOne(int parent, string name, bool folder, DateTime changed, Is more)
    {
        int bytes = Encoding.UTF8.GetByteCount(name);
        if (_count > _most || parent < 0 || (_entries[parent].Is & Is.Gone) != 0 || bytes is 0 or > ushort.MaxValue || _bytes > int.MaxValue / 2 - bytes) return -1;
        if (_count == _entries.Length) Array.Resize(ref _entries, _entries.Length + Math.Max(1024, _entries.Length / 2));
        if (_bytes + bytes + 1 > _names.Length) Array.Resize(ref _names, _names.Length + Math.Max(bytes + 1, _names.Length / 2));
        Encoding.UTF8.GetBytes(name, _names.AsSpan(_bytes));
        _names[_bytes + bytes] = 0;   // between two names, so that nothing is found across them
        ref var parentEntry = ref _entries[parent];
        _entries[_count] = new Entry
        {
            Parent = parent, Name = _bytes, Length = (ushort)bytes, FirstChild = -1, Next = parentEntry.FirstChild,
            Day = (ushort)Math.Clamp((changed - DayZero).TotalDays, 0, ushort.MaxValue), Is = (folder ? Is.Folder : 0) | more,
        };
        parentEntry.FirstChild = _count;
        _bytes += bytes + 1;
        return _count++;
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
                if ((_entries[at].Is & Is.Closed) != 0) { closed = true; return -1; }
                int child = _entries[at].FirstChild;
                while (child >= 0 && !part.Equals(NameOf(child), StringComparison.OrdinalIgnoreCase)) child = _entries[child].Next;
                if (child < 0) return -1;
                at = child;
            }
            return at;
        }
    }

    /// <summary>Takes an entry out, with everything in it.</summary>
    public void Remove(int id)
    {
        lock (_gate)
        {
            if (id <= Root || id >= _count || (_entries[id].Is & Is.Gone) != 0) return;
            ref int link = ref _entries[_entries[id].Parent].FirstChild;
            while (link != id) link = ref _entries[link].Next;
            link = _entries[id].Next;
            var open = new Stack<int>();
            open.Push(id);
            while (open.TryPop(out int e))
            {
                _entries[e].Is |= Is.Gone;
                _gone++;
                for (int c = _entries[e].FirstChild; c >= 0; c = _entries[c].Next) open.Push(c);
            }
        }
    }

    private string NameOf(int id) => Encoding.UTF8.GetString(_names, _entries[id].Name, _entries[id].Length);

    private string PathOf(int id)
    {
        var parts = new Stack<string>();
        for (int e = id; e != Root; e = _entries[e].Parent) parts.Push(NameOf(e));
        return _root + string.Join('\\', parts);
    }

    /// <summary>The best <paramref name="most"/> for these words, best first.</summary>
    public List<FileHit> Search(IReadOnlyList<string> words, int most, DateTime now, CancellationToken ct)
    {
        var best = new PriorityQueue<int, double>();   // the worst of them on top
        if (words.Count == 0 || most <= 0) return new();
        int today = (int)(now - DayZero).TotalDays;
        var ordered = words.OrderByDescending(w => w.Length).ToArray();
        lock (_gate)
        {
            // A name is looked at once, for the first of the words it holds: `seen` says which entries an earlier word has had.
            var seen = words.Count > 1 ? new HashSet<int>() : null;
            foreach (string word in ordered)
            {
                int id = 0, last = 0;
                foreach (int at in Places(word, ct))
                {
                    id = EntryAt(at, id);
                    ref readonly var e = ref _entries[id];
                    if (id == last) continue;   // the word is in this name twice
                    last = id;
                    if ((e.Is & (Is.Gone | Is.Unseen)) != 0 || (seen != null && !seen.Add(id))) continue;
                    double score = ScoreOf(id, words, today);
                    if (score <= 0) continue;
                    if (best.Count < most) best.Enqueue(id, score);
                    else best.EnqueueDequeue(id, score);
                }
                if (ct.IsCancellationRequested) return new();
            }
            var result = new List<FileHit>(best.Count);
            while (best.TryDequeue(out int id, out double score)) result.Add(new FileHit(PathOf(id), (_entries[id].Is & Is.Folder) != 0, score));
            result.Reverse();
            return result;
        }
    }

    private double ScoreOf(int id, IReadOnlyList<string> words, int today)
    {
        ref readonly var e = ref _entries[id];
        Span<char> chars = e.Length <= 512 ? stackalloc char[e.Length] : new char[e.Length];
        var name = chars[..Encoding.UTF8.GetChars(_names.AsSpan(e.Name, e.Length), chars)];
        int depth = 0;
        for (int p = e.Parent; p > Root; p = _entries[p].Parent) depth++;
        Func<string, bool> above = words.Count == 1 ? null : word =>
        {
            for (int p = _entries[id].Parent; p > Root; p = _entries[p].Parent)
                if (NameOf(p).Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        };
        return FileRank.Score(name, words, (e.Is & Is.Folder) != 0, today - e.Day, depth, above);
    }

    /// <summary>The entry a byte belongs to. They lie in order, and the places come in order too.</summary>
    private int EntryAt(int at, int from)
    {
        int low = Math.Max(1, from), high = _count - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (_entries[mid].Name <= at) low = mid; else high = mid - 1;
        }
        return low;
    }

    /// <summary>Where the word is in the names. Capitals count as small letters for a to z; other letters are looked for as typed, and both ways.</summary>
    private IEnumerable<int> Places(string word, CancellationToken ct)
    {
        int from = 0, to = _bytes;
        byte[] small = Encoding.UTF8.GetBytes(word.ToLowerInvariant()), big = Encoding.UTF8.GetBytes(word.ToUpperInvariant());
        bool twoWays = !small.AsSpan().SequenceEqual(big);
        bool ascii = System.Text.Ascii.IsValid(word);
        for (int steps = 0; from < to; steps++)
        {
            if ((steps & 4095) == 0 && ct.IsCancellationRequested) yield break;
            var rest = _names.AsSpan(from, to - from);
            int next = twoWays ? rest.IndexOfAny(small[0], big[0]) : rest.IndexOf(small[0]);
            if (next < 0) yield break;
            from += next;
            rest = _names.AsSpan(from, to - from);
            if (rest.Length >= small.Length && (ascii ? System.Text.Ascii.EqualsIgnoreCase(rest[..small.Length], small) : Same(rest, small, big))) yield return from;
            from++;
        }
    }

    private static bool Same(ReadOnlySpan<byte> here, byte[] small, byte[] big)
    {
        if (small.Length != big.Length) return here.StartsWith(small) || here.StartsWith(big);
        for (int i = 0; i < small.Length; i++) if (here[i] != small[i] && here[i] != big[i]) return false;
        return true;
    }
}
