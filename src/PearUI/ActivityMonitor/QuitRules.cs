namespace PearUI.ActivityMonitor;

/// <summary>A process as the rules see it. <paramref name="Started"/> in 100 ns units, as Windows gives it.</summary>
internal readonly record struct ProcLink(int Pid, int Parent, long Started, string Name);

/// <summary>What Activity Monitor may end. Force Quit takes the processes a program started along, but never a part of Windows, nor PearUI.</summary>
internal static class QuitRules
{
    /// <summary>Windows stops, or signs you out, without these.</summary>
    private static readonly HashSet<string> Core = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Secure System", "Registry", "Memory Compression", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
    };

    /// <summary>These start again by themselves, but half of what runs was started by them: they only ever go alone.</summary>
    private static readonly HashSet<string> Alone = new(StringComparer.OrdinalIgnoreCase) { "explorer", "dwm", "svchost" };

    private static string Bare(string name) => name != null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name ?? "";

    /// <summary>Not to be ended at all.</summary>
    public static bool PartOfWindows(int pid, string name) => pid <= 4 || Core.Contains(Bare(name));

    public static bool IsExplorer(string name) => Bare(name).Equals("explorer", StringComparison.OrdinalIgnoreCase);

    /// <summary>What Force Quit ends: the process itself first, then what it started, and what those started.</summary>
    /// <param name="started">When the chosen process started; when that differs, it has ended and its number is another's.</param>
    /// <param name="self">PearUI's own process.</param>
    public static List<ProcLink> ToEnd(int pid, long started, int self, IReadOnlyCollection<ProcLink> all)
    {
        var end = new List<ProcLink>();
        var chosen = all.FirstOrDefault(p => p.Pid == pid && p.Started == started);
        if (chosen.Pid != pid || PartOfWindows(pid, chosen.Name)) return end;
        end.Add(chosen);
        if (pid == self || Alone.Contains(Bare(chosen.Name))) return end;

        var children = all.ToLookup(p => p.Parent);
        for (int i = 0; i < end.Count; i++)
            foreach (var child in children[end[i].Pid])
            {
                if (child.Started < end[i].Started) continue;   // older than its parent: that number belonged to another process then
                if (child.Pid == self || PartOfWindows(child.Pid, child.Name) || Alone.Contains(Bare(child.Name))) continue;   // and what it started stays too
                if (!end.Contains(child)) end.Add(child);
            }
        return end;
    }
}
