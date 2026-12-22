using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace PearUI.Finder;

/// <summary>What the renaming does to the disk, so a test can stop it anywhere.</summary>
internal class RenameDisk
{
    /// <summary>Never replaces a file that is already there.</summary>
    public virtual void Move(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }

    /// <summary>All of it or nothing, and really on the disk before the next step: the power may go too.</summary>
    public virtual void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        using (var f = new FileStream(file + ".new", FileMode.Create))
        {
            f.Write(System.Text.Encoding.UTF8.GetBytes(text));
            f.Flush(true);
        }
        File.Move(file + ".new", file, true);
    }

    public virtual void Delete(string file) => File.Delete(file);
}

/// <summary>A rename went wrong and not every file could get its old name back.</summary>
internal sealed class RenameFailedException : IOException
{
    /// <summary>The path each of them had, and where it is now.</summary>
    public IReadOnlyList<(string Was, string Now)> Left { get; }
    public RenameFailedException(Exception why, IReadOnlyList<(string, string)> left) : base(why.Message, why) => Left = left;
}

/// <summary>
/// Renames several files, all or none, and keeps on disk what it is doing: a run that was cut off (a crash, the power, an update) is taken back
/// at the next start. Files may take each other's names; then all step aside first, to names that say nothing, which is why this is written down.
/// Plain C# so the tests can link it.
/// </summary>
internal sealed class RenameJournal
{
    private sealed class Step
    {
        public string From { get; set; }
        public string To { get; set; }
        /// <summary>The path in between; null when the file goes straight to its new name.</summary>
        public string Temp { get; set; }
        /// <summary>Where it is when it is not at Temp: false, at the old name; true, at the new one.</summary>
        public bool Named { get; set; }
        /// <summary>To know the file by, whatever it is called.</summary>
        public string Stamp { get; set; }
        internal bool Done;   // this run gave it its new name
        internal string Folder => Path.GetDirectoryName(From);
    }

    private sealed class Saved
    {
        public DateTime Started { get; set; }
        public bool Finished { get; set; }
        public List<Step> Steps { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, bool> Active = new(StringComparer.OrdinalIgnoreCase);   // of this process: not to be repaired

    private readonly string _file;
    private readonly RenameDisk _disk;
    private readonly Saved _saved;

    private RenameJournal(string file, RenameDisk disk, Saved saved) { _file = file; _disk = disk; _saved = saved; }

    public List<(string From, string To)> Names => _saved.Steps.Select(s => (s.From, s.To)).ToList();

    /// <summary>
    /// Renames them all. When one fails, those already done are put back and the reason is thrown. The journal stays until
    /// <see cref="Close"/>: whatever else goes by the names (the tags) has to follow first.
    /// </summary>
    public static RenameJournal Run(string folder, IReadOnlyList<(string From, string To)> names, RenameDisk disk = null)
    {
        var todo = names.Where(n => n.From != n.To).ToList();
        var old = new HashSet<string>(todo.Select(n => n.From), StringComparer.OrdinalIgnoreCase);
        bool aside = todo.Any(n => old.Contains(n.To) && !SameFile(n.From, n.To));
        string id = Guid.NewGuid().ToString("N");
        var steps = todo.Select((n, i) => new Step
        {
            From = n.From, To = n.To, Stamp = StampOf(n.From),
            Temp = aside ? Path.Combine(Path.GetDirectoryName(n.From), $".renaming-{id[..8]}-{i}") : null,
        }).ToList();
        var j = new RenameJournal(Path.Combine(folder, id + ".json"), disk ?? new(), new Saved { Started = DateTime.UtcNow, Steps = steps });
        Active[j._file] = true;
        try
        {
            j.Write();   // can't be written: nothing is renamed
            try
            {
                if (aside)
                {
                    foreach (var s in steps) j._disk.Move(s.From, s.Temp);
                    j.SetNamed(steps, true);
                }
                foreach (var s in steps) { j._disk.Move(s.Temp ?? s.From, s.To); s.Done = true; }
                j._saved.Finished = true;
                j.Write();
                return j;
            }
            catch (Exception ex)
            {
                j._saved.Finished = false;
                var left = j.TakeBack(sure: true);
                if (left.Count > 0) throw new RenameFailedException(ex, left);
                throw;
            }
        }
        catch { Active.TryRemove(j._file, out _); throw; }
    }

    /// <summary>The run is over and everything has followed it.</summary>
    public void Close()
    {
        try { _disk.Delete(_file); } catch { return; }   // stays Active: not taken up again before the next start
        Active.TryRemove(_file, out _);
    }

    /// <summary>
    /// Takes back every run that was cut off. Finished ones are handed over: only the tags had not followed yet. Waiting: how many have to be
    /// tried again later, because a drive is not there or a file is in use.
    /// </summary>
    public static (List<RenameJournal> Finished, int Waiting) Repair(string folder, RenameDisk disk = null)
    {
        var finished = new List<RenameJournal>();
        int waiting = 0;
        if (!Directory.Exists(folder)) return (finished, 0);
        foreach (string file in Directory.GetFiles(folder, "*.json"))
        {
            if (Active.ContainsKey(file)) continue;
            Saved saved = null;
            try { saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)); } catch { }
            if (saved?.Steps == null) continue;   // not one of ours, or damaged: left where it is
            var j = new RenameJournal(file, disk ?? new(), saved);
            if (saved.Finished) { finished.Add(j); continue; }
            j.TakeBack(sure: false);
            if (j._saved.Steps.Count > 0) waiting++;
        }
        return (finished, waiting);
    }

    // ---------------------------------------------------------------- taking it back
    /// <summary>
    /// Gives the files their old names. Never replaces anything: an old name that is taken by now becomes "name 2". What can't be done now stays
    /// in the journal when the file's name would be lost otherwise. Can itself be cut off anywhere and done again.
    /// </summary>
    /// <param name="sure">In the run itself it is known which files have their new names; afterwards a file there has to be recognised.</param>
    /// <returns>The files that do not have their old name.</returns>
    private List<(string Was, string Now)> TakeBack(bool sure)
    {
        var left = new List<(string, string)>();
        var todo = _saved.Steps.ToList();
        var keep = new List<Step>();
        bool Ours(Step s) => sure ? s.Done : s.Stamp != null && StampOf(s.To) == s.Stamp;
        // Nothing to be seen of it. Perhaps a cloud drive that is still filling up, so it is not given up at once.
        void Lost(Step s) { todo.Remove(s); if (!sure && !TooOld) keep.Add(s); }

        // A renamed folder hides the files in it that were to be renamed as well: once it is back, they are looked at again.
        for (bool moved = true; moved && todo.Count > 0;)
        {
            moved = false;
            var here = todo.Where(s => Directory.Exists(s.Folder)).Reverse().ToList();

            // Those with new names step aside again, so that all old names are free.
            var back = new List<Step>();
            foreach (var s in here.Where(s => s.Temp != null && s.Named))
            {
                if (Exists(s.Temp)) { back.Add(s); continue; }
                if (!Directory.Exists(s.Folder)) continue;   // the drive went away just now
                if (Exists(s.To))
                {
                    if (Ours(s))
                        try { _disk.Move(s.To, s.Temp); back.Add(s); moved = true; continue; }
                        catch { left.Add((s.From, s.To)); }
                    todo.Remove(s);   // it has a proper name: nothing is lost
                }
                else if (Exists(s.From)) todo.Remove(s);
                else Lost(s);
            }
            if (back.Count > 0)
            {
                _saved.Steps = todo.Concat(keep).ToList();
                try { SetNamed(back, false); }
                catch { foreach (var s in back) s.Named = false; }   // giving the names back matters more than noting it
            }

            foreach (var s in here.Where(s => s.Temp != null && !s.Named && todo.Contains(s)))
            {
                if (Exists(s.Temp))
                {
                    try
                    {
                        string to = Free(s.From);
                        _disk.Move(s.Temp, to);
                        if (to != s.From) left.Add((s.From, to));
                        moved = true;
                    }
                    catch { keep.Add(s); left.Add((s.From, s.Temp)); }
                    todo.Remove(s);
                }
                else if (Exists(s.From)) todo.Remove(s);
                else if (Directory.Exists(s.Folder)) Lost(s);
            }

            foreach (var s in here.Where(s => s.Temp == null))
            {
                bool renamed = SameFile(s.From, s.To) ? NameOnDisk(s.To) == Path.GetFileName(s.To) : !Exists(s.From) && Exists(s.To);
                if (!Directory.Exists(s.Folder)) continue;
                if (renamed && Ours(s))
                    try { _disk.Move(s.To, s.From); moved = true; }
                    catch { left.Add((s.From, s.To)); }
                todo.Remove(s);
            }
        }

        // What is left is in folders that are not there. A drive can come back any day; a folder that is gone from a drive that is there will not.
        foreach (var s in todo)
        {
            left.Add((s.From, s.Done ? s.To : s.Temp ?? s.From));
            if (!TooOld || !Directory.Exists(Path.GetPathRoot(s.From))) keep.Add(s);
        }
        _saved.Steps = keep;
        try { if (keep.Count > 0) Write(); else _disk.Delete(_file); } catch { }
        return left;
    }

    private bool TooOld => DateTime.UtcNow - _saved.Started > TimeSpan.FromDays(30);

    private void SetNamed(List<Step> steps, bool named)
    {
        foreach (var s in steps) s.Named = named;
        try { Write(); } catch { foreach (var s in steps) s.Named = !named; throw; }
    }

    private void Write() => _disk.Write(_file, JsonSerializer.Serialize(_saved, Options));

    private static bool SameFile(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string NameOnDisk(string path)
    {
        try { return new DirectoryInfo(Path.GetDirectoryName(path)).EnumerateFileSystemInfos(Path.GetFileName(path)).FirstOrDefault()?.Name; }
        catch { return null; }
    }

    private static string Free(string path)
    {
        string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path)), ext = Path.GetExtension(path), free = path;
        for (int n = 2; Exists(free); n++) free = $"{stem} {n}{ext}";
        return free;
    }

    /// <summary>
    /// What stays the same when only the name changes. Null when the file can't be looked at. Not when it was made: a file that gets a name that was
    /// free only just now is given the date of the one that had it. Nothing of the file itself is read.
    /// </summary>
    internal static string StampOf(string path)
    {
        try
        {
            if (new DriveInfo(Path.GetPathRoot(path)).DriveFormat == "NTFS")
            {
                const uint anyoneMayUseIt = 7, foldersToo = 0x02000000, notWhatItPointsTo = 0x00200000;
                using var h = CreateFileW(path, 0, anyoneMayUseIt, IntPtr.Zero, 3, foldersToo | notWhatItPointsTo, IntPtr.Zero);
                return !h.IsInvalid && GetFileInformationByHandle(h, out var info) ? $"{info.Volume:x} {info.IndexHigh:x8}{info.IndexLow:x8}" : null;
            }
        }
        catch { }   // a network folder has no drive to ask
        try
        {
            if (Directory.Exists(path)) return "folder " + Directory.GetLastWriteTimeUtc(path).Ticks;
            var f = new FileInfo(path);
            return f.Exists ? $"{f.LastWriteTimeUtc.Ticks} {f.Length}" : null;
        }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes, Created1, Created2, Accessed1, Accessed2, Written1, Written2, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
}

/// <summary>The renames that can be taken back. One is only forgotten once it has been. For one thread.</summary>
internal sealed class RenameHistory
{
    private readonly List<List<(string From, string To)>> _done = new();
    private bool _busy;

    public int Count => _done.Count;
    public void Add(List<(string From, string To)> names) => _done.Add(names);
    public void Clear() => _done.Clear();

    /// <summary>Takes the last one back with <paramref name="run"/>. Null when there is nothing to do or it is being done already.</summary>
    public async Task<List<(string From, string To)>> UndoAsync(Func<List<(string From, string To)>, Task> run)
    {
        if (_busy || _done.Count == 0) return null;
        _busy = true;
        try
        {
            var last = _done[^1];
            var back = last.Select(n => (From: n.To, To: n.From)).ToList();
            await run(back);
            _done.Remove(last);   // not simply the last: another may have come meanwhile
            return back;
        }
        finally { _busy = false; }
    }
}
