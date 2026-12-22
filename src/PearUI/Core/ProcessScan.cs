using System.Runtime.InteropServices;
using PearUI.Native;

namespace PearUI.Core;

/// <summary>
/// Every running program, kept up to date cheaply: asking Windows which processes exist takes a fraction of a millisecond, and only the ones that
/// are new are looked at. Used by one thread (BackgroundAppService).
/// </summary>
public static class ProcessScan
{
    /// <param name="Mine">Runs for this user, and is not one of the command-line tools that never count: those come and go all day.</param>
    public sealed record Entry(string Path, string Family, bool Mine);

    private static readonly uint Session = ProcessIdToSessionId((uint)Environment.ProcessId, out uint s) ? s : uint.MaxValue;

    [DllImport("kernel32.dll", EntryPoint = "K32EnumProcesses")] private static extern bool EnumProcesses([Out] uint[] ids, int bytes, out int needed);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);

    private static readonly Dictionary<uint, Entry> Known = new();   // null: Windows doesn't say what it is
    private static uint[] _ids = new uint[2048];

    public static IEnumerable<KeyValuePair<uint, Entry>> Programs => Known.Where(k => k.Value != null);

    /// <summary>Looks again; true when a program that counts started or its last process ended.</summary>
    /// <param name="full">Ask about every process again (a process id can be given to another program).</param>
    public static bool Update(bool full)
    {
        int needed;
        while (true)
        {
            if (!EnumProcesses(_ids, _ids.Length * sizeof(uint), out needed)) return false;
            if (needed < _ids.Length * sizeof(uint)) break;
            _ids = new uint[_ids.Length * 2];
        }
        var now = new HashSet<uint>(_ids.Take(needed / sizeof(uint)));
        var gone = Known.Keys.Where(id => full || !now.Contains(id)).ToList();
        var added = now.Where(id => full || !Known.ContainsKey(id)).ToList();
        if (gone.Count == 0 && added.Count == 0) return false;

        var before = Paths();
        foreach (uint id in gone)
        {
            Known.Remove(id);
            if (!now.Contains(id)) GameDetector.Forget(id);
        }
        foreach (uint id in added)
        {
            string path = id == 0 ? null : Win32.GetProcessPath(id);
            Known[id] = path == null ? null : new Entry(path, WindowTracker.PackageFamilyFromPath(path), 
                ProcessIdToSessionId(id, out uint s) && s == Session && !BackgroundAppManager.NeverList.Contains(System.IO.Path.GetFileName(path)));
        }
        return !Paths().SetEquals(before);
    }

    private static HashSet<string> Paths() => new(Programs.Where(k => k.Value.Mine).Select(k => k.Value.Path), StringComparer.OrdinalIgnoreCase);
}
