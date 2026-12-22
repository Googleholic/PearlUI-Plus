using System.IO;
using System.Text.Json;

namespace PearUI.Launcher;

/// <param name="Where">The folder it is in, or null.</param>
internal sealed record Bookmark(string Name, string Address, string Where, string Browser);

/// <summary>
/// The bookmarks of Chrome and the browsers made from it, which all keep them in a plain file called Bookmarks. Only that file is ever opened, and only to read it.
/// Firefox keeps them in one database with the history, so it is left alone. Plain C# so the tests can link it.
/// </summary>
internal static class BookmarkFile
{
    private const int Most = 20_000;
    private const long Largest = 64L * 1024 * 1024;

    private static readonly (string Name, bool Roaming, string Folder)[] Browsers =
    {
        ("Chrome", false, @"Google\Chrome\User Data"), ("Edge", false, @"Microsoft\Edge\User Data"), ("Brave", false, @"BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", false, @"Vivaldi\User Data"), ("Chromium", false, @"Chromium\User Data"), ("Opera", true, @"Opera Software\Opera Stable"), ("Opera GX", true, @"Opera Software\Opera GX Stable"),
    };

    /// <summary>The bookmark files there are: one for each profile.</summary>
    public static List<(string Browser, string Path)> Files(string local, string roaming)
    {
        var found = new List<(string, string)>();
        foreach (var (name, inRoaming, folder) in Browsers)
        {
            string root = Path.Combine(inRoaming ? roaming : local, folder);
            if (!Directory.Exists(root)) continue;
            var profiles = new List<string> { root, Path.Combine(root, "Default") };
            try { profiles.AddRange(Directory.EnumerateDirectories(root, "Profile *")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            found.AddRange(profiles.Select(p => Path.Combine(p, "Bookmarks")).Where(File.Exists).Select(p => (name, p)));
        }
        return found;
    }

    /// <summary>What is in one file; nothing when it can't be read. The browser may go on writing it meanwhile.</summary>
    public static List<Bookmark> Read(string path, string browser)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length > Largest) return new();
            using var all = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 256 });
            return Parse(all.RootElement, browser);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal static List<Bookmark> Parse(JsonElement file, string browser)
    {
        var found = new List<Bookmark>();
        if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object) return found;
        foreach (var root in roots.EnumerateObject()) Take(root.Value, null, true, found, browser);
        return found;
    }

    private static void Take(JsonElement at, string where, bool top, List<Bookmark> to, string browser)
    {
        if (at.ValueKind != JsonValueKind.Object || to.Count >= Most) return;
        string name = Text(at, "name")?.Trim();
        if (Text(at, "type") == "url")
        {
            // Little programs kept as bookmarks (javascript:) and pages of the browser itself can't be opened from here.
            if (Text(at, "url") is { } address && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
                to.Add(new(string.IsNullOrEmpty(name) ? uri.Host : name, address, where, browser));
        }
        else if (at.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) Take(child, top || string.IsNullOrEmpty(name) ? where : name, false, to, browser);
    }

    private static string Text(JsonElement at, string name) => at.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The best for what was typed: every word is in the name, the address or the name of its folder, and at least one in the name or the address.</summary>
    public static List<(Bookmark Bookmark, double Score)> Find(IReadOnlyList<Bookmark> all, string query, int most)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || query.Trim().Length < 2) return new();
        var found = new List<(Bookmark, double)>();
        foreach (var b in all)
        {
            double sum = 0;
            bool own = false, fits = true;
            foreach (string w in words)
            {
                double s = InName(b.Name, w);
                if (s == 0 && InAddress(b.Address, w)) s = 45;
                own |= s > 0;
                if (s == 0 && b.Where?.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true) s = 30;
                if (s == 0) { fits = false; break; }
                sum += s;
            }
            if (fits && own) found.Add((b, sum / words.Length - Math.Min(b.Name.Length, 60) * 0.1));
        }
        return found.OrderByDescending(f => f.Item2).DistinctBy(f => f.Item1.Address.TrimEnd('/'), StringComparer.OrdinalIgnoreCase).Take(most).ToList();
    }

    private static double InName(string name, string word)
    {
        int at = name.IndexOf(word, StringComparison.CurrentCultureIgnoreCase);
        if (at < 0) return 0;
        if (at == 0) return 88;
        for (int from = at; from >= 0; from = from + 1 < name.Length ? name.IndexOf(word, from + 1, StringComparison.CurrentCultureIgnoreCase) : -1)
            if (!char.IsLetterOrDigit(name[from - 1])) return 72;
        return word.Length > 2 ? 50 : 0;
    }

    /// <summary>In the site or the path. What comes after a ? is mostly noise.</summary>
    private static bool InAddress(string address, string word)
    {
        if (word.Length < 3) return false;
        int from = address.IndexOf("://", StringComparison.Ordinal) + 3, to = address.IndexOf('?');
        var part = address.AsSpan(from, (to < from ? address.Length : to) - from);
        return (part.StartsWith("www.") ? part[4..] : part).Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}
