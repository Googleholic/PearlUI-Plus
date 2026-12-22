namespace PearUI.Launcher;

/// <summary>A file or folder that fits what was typed. The higher the score the better.</summary>
internal readonly record struct FileHit(string Path, bool Folder, double Score)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\')) is { Length: > 0 } n ? n : Path;
}

/// <summary>How well a name fits the words typed: the same for files from the Windows Search index and from our own. Plain C# so the tests can link it.</summary>
internal static class FileRank
{
    /// <summary>The words typed, without what has a meaning in a Windows Search question.</summary>
    public static string[] Words(string query) =>
        new string((query ?? "").Select(c => c is '"' or '\'' or '*' or '?' or '\\' or '/' || char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();

    /// <summary>
    /// 0 when it does not fit. Every word must be in the name; of several, some may be in the name of a folder it is in instead.
    /// </summary>
    /// <param name="inFolders">Whether a word is somewhere in the folders above; only asked when needed.</param>
    /// <param name="days">Since it was last changed.</param>
    /// <param name="depth">How many folders it is in.</param>
    public static double Score(ReadOnlySpan<char> name, IReadOnlyList<string> words, bool folder, int days, int depth, Func<string, bool> inFolders)
    {
        if (words.Count == 0) return 0;
        int dot = folder ? -1 : name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        double sum = 0;
        int inName = 0;
        List<string> missing = null;
        foreach (string word in words)
        {
            double fit = Fit(name, stem, word);
            if (fit > 0) { sum += fit; inName++; }
            else (missing ??= new()).Add(word);
        }
        if (inName == 0) return 0;
        if (missing != null)
            foreach (string word in missing)
            {
                if (inFolders == null || !inFolders(word)) return 0;
                sum += 25;
            }
        double score = sum / words.Count;
        if (folder) score += 6;
        score += days switch { < 0 => 0, <= 7 => 12, <= 30 => 8, <= 365 => 4, _ => 0 };
        if (dot > 0 && Dull(name[dot..])) score -= 20;
        if (name.Length > 0 && name[0] is '.' or '~') score -= 10;
        return Math.Max(1, score - Math.Min(name.Length, 80) * 0.15 - Math.Min(depth, 15) * 0.8);
    }

    private static double Fit(ReadOnlySpan<char> name, ReadOnlySpan<char> stem, string word)
    {
        int at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return 0;
        if (at == 0) return word.Length == stem.Length || word.Length == name.Length ? 100 : name.Length > word.Length && !char.IsLetterOrDigit(name[word.Length]) ? 85 : 78;
        for (int from = at; from >= 0;)
        {
            // The start of a word: after a space or a sign, a digit before a letter, or a capital after a small letter.
            char before = name[from - 1], first = name[from];
            if (!char.IsLetterOrDigit(before) || char.IsDigit(before) != char.IsDigit(first) || (char.IsLower(before) && char.IsUpper(first))) return 62;
            int next = name[(from + 1)..].IndexOf(word, StringComparison.OrdinalIgnoreCase);
            from = next < 0 ? -1 : from + 1 + next;
        }
        return 35;
    }

    /// <summary>Files programs keep for themselves.</summary>
    private static bool Dull(ReadOnlySpan<char> ending)
    {
        foreach (string e in DullEndings) if (ending.Equals(e, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static readonly string[] DullEndings = { ".dll", ".pdb", ".pyc", ".o", ".tmp", ".log", ".lock", ".map", ".bak", ".cache", ".mui", ".meta", ".lnk", ".xmp", ".d", ".class" };

    /// <summary>Several lists as one: best first, each file once.</summary>
    public static List<FileHit> Merge(IEnumerable<FileHit> hits, int most) =>
        hits.OrderByDescending(h => h.Score).ThenBy(h => h.Path.Length).ThenBy(h => h.Path, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(h => h.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Take(most).ToList();
}
