using System.IO;

namespace PearUI.Actions;

/// <summary>
/// Remembers the unfinished files of the jobs at work, in a small text file. When PearUI is ended in the middle of one, the next start
/// finds them there and takes away exactly those: folders are never searched, so nobody else's file can be caught.
/// </summary>
internal sealed class PartLog(string file)
{
    private readonly object _gate = new();
    private readonly HashSet<string> _mine = new(StringComparer.OrdinalIgnoreCase);   // of jobs at work now

    /// <summary>Call before the file is made.</summary>
    public void Add(string part)
    {
        lock (_gate)
        {
            _mine.Add(part);
            try { Directory.CreateDirectory(Path.GetDirectoryName(file)); File.AppendAllLines(file, new[] { part }); } catch { }   // the job is more important than its record
        }
    }

    /// <summary>It got its real name, or is gone.</summary>
    public void Remove(string part)
    {
        lock (_gate) { _mine.Remove(part); Forget(new() { part }); }
    }

    /// <summary>Deletes what an earlier run left. One that can't be deleted now (a drive that isn't connected, still in use) is tried again next time.</summary>
    public void Sweep()
    {
        List<string> old;
        lock (_gate) old = Read().Where(p => !_mine.Contains(p)).ToList();
        if (old.Count == 0) return;
        var done = new List<string>();
        foreach (string p in old)
            try
            {
                if (IsOurs(p))
                {
                    if (File.Exists(p)) File.Delete(p);
                    else if (!Directory.Exists(Path.GetPathRoot(p))) continue;
                }
                done.Add(p);
            }
            catch { }
        lock (_gate) Forget(done);
    }

    /// <summary>The file could have been edited or damaged: only a whole path with the name PearUI gives its unfinished files counts.</summary>
    internal static bool IsOurs(string path) =>
        Path.IsPathFullyQualified(path) && string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) && FreeName.IsPart(path);

    private string[] Read() { try { return File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>(); } catch { return Array.Empty<string>(); } }

    private void Forget(List<string> parts)
    {
        try
        {
            var left = Read().Where(p => !parts.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (left.Length == 0) { File.Delete(file); return; }
            File.WriteAllLines(file + ".new", left);
            File.Move(file + ".new", file, overwrite: true);   // in one go: being ended halfway must not lose the others
        }
        catch { }
    }
}
