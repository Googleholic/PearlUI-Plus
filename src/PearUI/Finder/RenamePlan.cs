using System.IO;

namespace PearUI.Finder;

/// <summary>New names for several files at once, what is wrong with them, and the renaming itself. Plain C# so the tests can link it.</summary>
internal static class RenamePlan
{
    internal enum Problem { None, Empty, Invalid, SameAsAnother, Exists }

    /// <param name="From">The full path.</param>
    /// <param name="To">The full path it will have.</param>
    internal sealed record Step(string From, string To, Problem Problem)
    {
        public string OldName => Path.GetFileName(From);
        public string NewName => Path.GetFileName(To);
        public bool Changes => From != To;
    }

    // ---------------------------------------------------------------- the names
    /// <summary>Swaps <paramref name="find"/> for <paramref name="with"/>, whatever its capitals, everywhere but in the extension.</summary>
    public static Func<string, int, string> Replace(string find, string with) =>
        (name, _) => string.IsNullOrEmpty(find) ? name : name.Replace(find, with ?? "", StringComparison.OrdinalIgnoreCase);

    public static Func<string, int, string> Add(string text, bool before) => (name, _) => before ? text + name : name + text;

    /// <summary>One name for all, with a number. The start decides the digits too: "001" gives 001, 002, 003.</summary>
    public static Func<string, int, string> Number(string text, string start, bool before)
    {
        start = (start ?? "").Trim();
        bool ok = long.TryParse(start, out long first) && first >= 0 && start.Length <= 12;
        if (!ok) { first = 1; start = "1"; }
        string digits = new('0', start.Length);
        return (_, i) => before ? (first + i).ToString(digits) + text : text + (first + i).ToString(digits);
    }

    /// <param name="files">Full paths in the order they are numbered. IsDir: the whole name counts, there is no extension.</param>
    /// <param name="taken">Every path that exists in the folders of these files.</param>
    public static List<Step> Make(IReadOnlyList<(string Path, bool IsDir)> files, Func<string, int, string> name, IReadOnlySet<string> taken)
    {
        var own = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var made = new List<(string From, string Folder, string Stem, string Ext)>(files.Count);
        var uses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++)
        {
            string old = Path.GetFileName(files[i].Path), folder = files[i].Path[..^old.Length];
            string ext = files[i].IsDir ? "" : Path.GetExtension(old);
            string stem = name(old[..^ext.Length], i);
            made.Add((files[i].Path, folder, stem, ext));
            uses[folder + stem + ext] = uses.GetValueOrDefault(folder + stem + ext) + 1;
        }
        return made.Select(m =>
        {
            string to = m.Folder + m.Stem + m.Ext;
            var problem = uses[to] > 1 ? Problem.SameAsAnother
                : m.From == to ? Problem.None   // it keeps its name, whatever that is
                : string.IsNullOrWhiteSpace(m.Stem) ? Problem.Empty
                : !IsAllowed(m.Stem + m.Ext) ? Problem.Invalid
                : taken.Contains(to) && !own.Contains(to) ? Problem.Exists
                : Problem.None;
            return new Step(m.From, to, problem);
        }).ToList();
    }

    private static readonly char[] Forbidden = Path.GetInvalidFileNameChars();
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    /// <summary>What Windows can store: no slashes and such, not a device's name, no space or full stop at the end.</summary>
    private static bool IsAllowed(string name) =>
        name.Length <= 255 && name.IndexOfAny(Forbidden) < 0 && !name.EndsWith(' ') && !name.EndsWith('.') && !Reserved.Contains(name.Split('.')[0].Trim());

    // ---------------------------------------------------------------- doing it
    /// <summary>
    /// Renames all of them or none: when one fails, those already done are put back and the reason is thrown. Files may take each other's names
    /// (a to b while b becomes c): then all step aside first.
    /// </summary>
    public static void Run(IReadOnlyList<(string From, string To)> steps)
    {
        var todo = steps.Where(s => s.From != s.To).ToList();
        var done = new Stack<(string From, string To)>();
        void Go(string from, string to)
        {
            // Neither of these replaces a file that is already there.
            if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to);
            done.Push((from, to));
        }
        try
        {
            var old = new HashSet<string>(todo.Select(s => s.From), StringComparer.OrdinalIgnoreCase);
            if (todo.Any(s => old.Contains(s.To) && !string.Equals(s.From, s.To, StringComparison.OrdinalIgnoreCase)))
            {
                string aside = ".renaming-" + Guid.NewGuid().ToString("N")[..8] + "-";
                for (int i = 0; i < todo.Count; i++)
                {
                    string temp = Path.Combine(Path.GetDirectoryName(todo[i].From), aside + i);
                    Go(todo[i].From, temp);
                    todo[i] = (temp, todo[i].To);
                }
            }
            foreach (var (from, to) in todo) Go(from, to);
        }
        catch
        {
            foreach (var (from, to) in done)
                try { if (Directory.Exists(to)) Directory.Move(to, from); else File.Move(to, from); } catch { }
            throw;
        }
    }
}
