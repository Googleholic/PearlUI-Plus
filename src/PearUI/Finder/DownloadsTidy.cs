using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using PearUI.Actions;
using PearUI.MenuBar;

namespace PearUI.Finder;

internal enum TidyReason { Unpacked, Installer, Old }

/// <summary>
/// What in the Downloads folder is probably done with. It only makes the list; nothing is moved but by <see cref="TidyMoves"/>, when told to.
/// Plain C# so the tests can link it.
/// </summary>
internal static class DownloadsTidy
{
    public const int InstallerDays = 14, OldDays = 60;
    private const int MostInside = 5000;   // a folder with more in it is not looked through, and not suggested

    /// <param name="Date">When it came, or was last changed if that was later; for a folder the latest of all that is in it. UTC.</param>
    /// <param name="Created">UTC.</param>
    /// <param name="Written">The file's own date, to see later whether it is still the same file. UTC.</param>
    /// <param name="Known">False for a folder that was not, or not completely, looked through.</param>
    public sealed record Entry(string Path, bool IsDir, long Size, DateTime Date, DateTime Created, DateTime Written, bool Known = true)
    {
        public string Name => System.IO.Path.GetFileName(Path);
    }

    public sealed record Item(Entry Entry, TidyReason Reason);

    private static readonly HashSet<string> Installers = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle" };
    private static readonly HashSet<string> Archives = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz" };

    /// <summary>What could go, the largest first.</summary>
    /// <param name="destination">Where it would go: that folder itself stays, wherever it is.</param>
    public static List<Item> Plan(IReadOnlyList<Entry> entries, DateTime now, string destination = null)
    {
        var folders = entries.Where(e => e.IsDir).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        var items = new List<Item>();
        foreach (var e in entries)
        {
            if (e.IsDir && !string.IsNullOrEmpty(destination) && Holds(e.Path, destination)) continue;
            if (Why(e) is { } why) items.Add(new(e, why));
        }
        return items.OrderByDescending(i => i.Entry.Size).ThenBy(i => i.Entry.Name, StringComparer.OrdinalIgnoreCase).ToList();

        TidyReason? Why(Entry e)
        {
            double days = (now - e.Date).TotalDays;
            string ext = System.IO.Path.GetExtension(e.Path);
            // The folder was made after the archive came, so it came out of it.
            if (!e.IsDir && Archives.Contains(ext) && folders.TryGetValue(Stem(e.Name), out var folder) && folder.Size > 0 && folder.Created >= e.Created) return TidyReason.Unpacked;
            if (!e.IsDir && Installers.Contains(ext) && days > InstallerDays) return TidyReason.Installer;
            return e.Known && days > OldDays ? TidyReason.Old : null;
        }
    }

    private static string Stem(string name)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
    }

    internal static bool Holds(string folder, string path)
    {
        (folder, path) = (folder.TrimEnd('\\'), path.TrimEnd('\\'));
        return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\');
    }

    // ---------------------------------------------------------------- reading the folder
    /// <summary>What is in the folder, without what must stay: hidden files, links, downloads that are not finished and files that are only in the cloud. Nothing is opened.</summary>
    public static List<Entry> Read(string folder, CancellationToken stop = default)
    {
        var all = new List<Entry>();
        foreach (var f in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }))
        {
            stop.ThrowIfCancellationRequested();
            if (Stays(f)) continue;
            DateTime date = Later(f.CreationTimeUtc, f.LastWriteTimeUtc);
            if (f is FileInfo file) all.Add(new(f.FullName, false, file.Length, date, f.CreationTimeUtc, f.LastWriteTimeUtc));
            else
            {
                var (size, newest, known) = Inside(f.FullName, stop);
                all.Add(new(f.FullName, true, size, Later(date, newest), f.CreationTimeUtc, f.LastWriteTimeUtc, known));
            }
        }
        return all;
    }

    private static bool Stays(FileSystemInfo f) =>
        (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 || f.Name.StartsWith('.') || CloudFiles.IsPlaceholder(f.Attributes)
        || PartialDownload.IsPartial(f.Name) || FreeName.IsPart(f.Name);

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    private static (long Size, DateTime Newest, bool Known) Inside(string folder, CancellationToken stop)
    {
        long size = 0;
        int count = 0;
        var newest = DateTime.MinValue;
        var todo = new Stack<string>();
        todo.Push(folder);
        try
        {
            while (todo.Count > 0)
                foreach (var f in new DirectoryInfo(todo.Pop()).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    stop.ThrowIfCancellationRequested();
                    // A repository is something that is being worked on, however old its files are.
                    if (++count > MostInside || CloudFiles.IsPlaceholder(f.Attributes) || PartialDownload.IsPartial(f.Name) || f.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return (size, newest, false);
                    newest = Later(newest, Later(f.CreationTimeUtc, f.LastWriteTimeUtc));
                    if (f is FileInfo file) size += file.Length;
                    else if ((f.Attributes & FileAttributes.ReparsePoint) == 0) todo.Push(f.FullName);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (size, newest, false); }
        return (size, newest, true);
    }
}

internal enum TidyTrouble { None, NoFolder, SameFolder, OtherDrive }

/// <summary>
/// Moves the chosen files to another folder of the same drive, and back. A move only ever gives a file another name on its drive: nothing is copied,
/// replaced or deleted. What is going to be moved is on disk before the first file moves, so it can be taken back also after a crash or a restart.
/// </summary>
internal sealed class TidyMoves
{
    private const int MostKept = 10;

    public sealed class Step
    {
        public string From { get; set; }
        public string To { get; set; }
        /// <summary>To know the file by.</summary>
        public string Stamp { get; set; }
    }

    /// <param name="Moved">Where each was and where it is now.</param>
    /// <param name="Failed">What stayed where it was, and why.</param>
    public sealed record Result(List<(string From, string To)> Moved, List<(string Path, string Why)> Failed);

    private readonly string _folder;
    private readonly RenameDisk _disk;
    private readonly object _one = new();

    /// <param name="folder">Where the journals are.</param>
    public TidyMoves(string folder, RenameDisk disk = null) => (_folder, _disk) = (folder, disk ?? new SameDriveDisk());

    /// <summary>Whether files from one folder can go to the other.</summary>
    public static TidyTrouble Check(string downloads, string destination)
    {
        if (string.IsNullOrEmpty(destination) || !Path.IsPathFullyQualified(destination) || !Directory.Exists(destination)) return TidyTrouble.NoFolder;
        string from = CloudFiles.LocalDrive(downloads), to = CloudFiles.LocalDrive(destination);
        if (from == null || !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return TidyTrouble.OtherDrive;
        return RenameJournal.StampOf(downloads) is { } a && a == RenameJournal.StampOf(destination) ? TidyTrouble.SameFolder : TidyTrouble.None;
    }

    // ---------------------------------------------------------------- there
    public Result Move(IReadOnlyList<DownloadsTidy.Entry> files, string destination)
    {
        lock (_one)
        {
            var result = new Result(new(), new());
            var steps = new List<Step>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in files)
            {
                string stamp = Changed(e) ? null : RenameJournal.StampOf(e.Path);
                if (stamp == null) { result.Failed.Add((e.Path, "It has changed since the list was made.")); continue; }
                if (e.IsDir && DownloadsTidy.Holds(e.Path, destination)) { result.Failed.Add((e.Path, "A folder can't be moved into itself.")); continue; }
                string to = FreeIn(destination, e, names);
                names.Add(to);
                steps.Add(new Step { From = e.Path, To = to, Stamp = stamp });
            }
            if (steps.Count == 0) return result;

            string journal = Path.Combine(_folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}.json");
            Write(journal, steps);   // can't be written: nothing is moved
            var done = new List<Step>();
            foreach (var (s, e) in steps.Zip(steps.Select(s => files.First(f => f.Path == s.From))))
            {
                try
                {
                    if (!e.IsDir) using (new FileStream(CloudFiles.Long(s.From), FileMode.Open, FileAccess.Read, FileShare.None)) { }   // fails when another program has it open
                    for (int again = 0; ; again++)
                    {
                        try { _disk.Move(s.From, s.To); break; }
                        catch (IOException) when (again < 5 && Exists(s.To) && Exists(s.From))
                        {
                            // Somebody else took the name just now.
                            s.To = FreeIn(destination, e, names);
                            names.Add(s.To);
                            Write(journal, steps);
                        }
                    }
                    done.Add(s);
                    result.Moved.Add((s.From, s.To));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { result.Failed.Add((s.From, ex.Message)); }
            }
            // With more in it than was moved it is right too: taking back goes by what is there.
            try { if (done.Count == 0) _disk.Delete(journal); else if (done.Count < steps.Count) Write(journal, done); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            foreach (string old in Journals().Skip(MostKept)) try { _disk.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return result;
        }
    }

    private static bool Changed(DownloadsTidy.Entry e)
    {
        try
        {
            if (e.IsDir) return !Directory.Exists(e.Path);
            var f = new FileInfo(e.Path);
            return !f.Exists || f.Length != e.Size || f.LastWriteTimeUtc != e.Written || CloudFiles.IsPlaceholder(f.Attributes);
        }
        catch { return true; }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string FreeIn(string folder, DownloadsTidy.Entry e, HashSet<string> taken) =>
        FreeName.In(folder, e.IsDir ? e.Name : Path.GetFileNameWithoutExtension(e.Name), e.IsDir ? "" : Path.GetExtension(e.Name), p => taken.Contains(p) || Exists(p));

    // ---------------------------------------------------------------- and back
    /// <summary>The newest first. The names start with the date.</summary>
    private List<string> Journals() => Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.json").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).ToList() : new();

    private static List<Step> ReadJournal(string file)
    {
        try { return JsonSerializer.Deserialize<List<Step>>(File.ReadAllText(file))?.Where(s => s?.From != null && s.To != null && s.Stamp != null).ToList() ?? new(); }
        catch { return new(); }   // damaged, or not one of ours: left where it is
    }

    private void Write(string journal, List<Step> steps) => _disk.Write(journal, JsonSerializer.Serialize(steps, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>How many files the last move could bring back.</summary>
    public int CanUndo() { lock (_one) return Journals().Select(j => ReadJournal(j).Count(IsThere)).FirstOrDefault(n => n > 0); }

    private static bool IsThere(Step s) => Exists(s.To) && RenameJournal.StampOf(s.To) == s.Stamp;

    /// <summary>
    /// Brings the files of the last move back. A name that is taken by now becomes "name 2"; a file that is not the one that was moved is left
    /// alone. What can't come back now stays in the journal, for another try.
    /// </summary>
    public Result Undo()
    {
        lock (_one)
        {
            var result = new Result(new(), new());
            foreach (string journal in Journals())
            {
                var steps = ReadJournal(journal);
                var left = new List<Step>();
                foreach (var s in steps)
                {
                    if (!IsThere(s))
                    {
                        // The drive is not there, or the file can't be told: perhaps later.
                        if (!Directory.Exists(Path.GetPathRoot(s.To)) || Exists(s.To) && RenameJournal.StampOf(s.To) == null) left.Add(s);
                        continue;
                    }
                    try
                    {
                        string folder = Path.GetDirectoryName(s.From), to = s.From;
                        bool dir = Directory.Exists(s.To);
                        for (int again = 0; ; again++)
                        {
                            if (Exists(to)) to = FreeName.In(folder, dir ? Path.GetFileName(s.From) : Path.GetFileNameWithoutExtension(s.From), dir ? "" : Path.GetExtension(s.From));
                            try { _disk.Move(s.To, to); break; }
                            catch (IOException) when (again < 5 && Exists(to) && Exists(s.To)) { }
                        }
                        result.Moved.Add((s.To, to));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left.Add(s); result.Failed.Add((s.To, ex.Message)); }
                }
                if (steps.Count > 0)
                    try { if (left.Count == 0) _disk.Delete(journal); else if (left.Count < steps.Count) Write(journal, left); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (result.Moved.Count + result.Failed.Count > 0) break;   // one move at a time
            }
            return result;
        }
    }
}

/// <summary>Moves by giving another name on the same drive, or not at all: never over a file that is there, never by copying.</summary>
internal sealed class SameDriveDisk : RenameDisk
{
    public override void Move(string from, string to)
    {
        if (MoveFileExW(CloudFiles.Long(from), CloudFiles.Long(to), 0)) return;
        int error = Marshal.GetLastWin32Error();
        string why = new Win32Exception(error).Message;
        throw error == 5 ? new UnauthorizedAccessException(why) : new IOException(why, unchecked((int)0x80070000 | error));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileExW(string from, string to, uint flags);
}
