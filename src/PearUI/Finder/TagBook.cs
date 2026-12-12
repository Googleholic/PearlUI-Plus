using System.IO;
using System.Text.Json;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// Which files carry which of the seven coloured tags, and what the tags are called. Kept in a file of PearUI's own, by path: nothing is ever
/// written into or next to the files themselves. Plain C# so the tests can link it.
/// </summary>
internal sealed class TagBook
{
    public static readonly string[] Colours = { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Grey" };

    private sealed class Saved
    {
        public string[] Names { get; set; }
        public Dictionary<string, int[]> Files { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly string _file;
    private readonly Dictionary<string, int> _files = new(StringComparer.OrdinalIgnoreCase);   // a bit for each tag
    private readonly string[] _names = (string[])Colours.Clone();
    private readonly SavedFileState _state;

    public TagBook(string file)
    {
        _file = file;
        _state = SavedFile.Load(file, File.Exists, Read);
    }

    private bool Read(string file)
    {
        var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file));
        if (saved == null) return false;
        for (int i = 0; i < Math.Min(saved.Names?.Length ?? 0, _names.Length); i++) Rename(i, saved.Names[i]);
        foreach (var (path, tags) in saved.Files ?? new())
            Set(path, tags.Where(t => t >= 0 && t < Colours.Length).Aggregate(0, (mask, t) => mask | 1 << t));
        return true;
    }

    /// <summary>Written beside the old file first, so a crash half-way never loses the tags.</summary>
    public void Save()
    {
        if (!SavedFile.MayOverwrite(_state)) return;
        var saved = new Saved { Names = _names, Files = _files.ToDictionary(f => f.Key, f => Enumerable.Range(0, Colours.Length).Where(t => (f.Value & 1 << t) != 0).ToArray()) };
        Directory.CreateDirectory(Path.GetDirectoryName(_file));
        string temp = _file + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(saved, Options));
        File.Move(temp, _file, true);
    }

    private static string Clean(string path) => path.Length > 3 ? path.TrimEnd('\\') : path;

    /// <summary>The tags of a file, a bit for each.</summary>
    public int Of(string path) => _files.Count == 0 || string.IsNullOrEmpty(path) ? 0 : _files.GetValueOrDefault(Clean(path));

    /// <summary>The file itself, or anything in the folder.</summary>
    public bool HasAny(string path) => _files.Count > 0 && Under(Clean(path)).Count > 0;

    public void Set(string path, int mask)
    {
        if (mask == 0) _files.Remove(Clean(path)); else _files[Clean(path)] = mask;
    }

    public string NameOf(int tag) => _names[tag];
    /// <summary>An empty name gives the colour's own name back.</summary>
    public void Rename(int tag, string name) => _names[tag] = string.IsNullOrWhiteSpace(name) ? Colours[tag] : name.Trim();

    public bool IsUsed(int tag) => _files.Any(f => Has(f, tag));
    public List<string> With(int tag) => _files.Where(f => Has(f, tag)).Select(f => f.Key).ToList();
    private static bool Has(KeyValuePair<string, int> f, int tag) => (f.Value & 1 << tag) != 0 && !f.Key.StartsWith(Bin);

    /// <summary>A file or folder was renamed or moved: its tags, and those of everything in it, go along. True when there were any.</summary>
    public bool Move(string from, string to)
    {
        from = Clean(from); to = Clean(to);
        var moved = Under(from);
        foreach (var f in moved) _files.Remove(f.Key);
        foreach (var f in moved) _files[to + f.Key[from.Length..]] = f.Value;
        return moved.Count > 0;
    }

    // ---- the Recycle Bin: the tags wait there under the old path, so a new file of the same name does not inherit them
    private const string Bin = "::trash\\";
    public bool Trash(string path) => Move(path, Bin + Clean(path));
    public bool PutBack(string from, string to) => Move(Bin + Clean(from), to);
    public bool EmptyBin()
    {
        var gone = _files.Keys.Where(k => k.StartsWith(Bin)).ToList();
        foreach (string k in gone) _files.Remove(k);
        return gone.Count > 0;
    }

    private List<KeyValuePair<string, int>> Under(string path) =>
        _files.Where(f => f.Key.StartsWith(path, StringComparison.OrdinalIgnoreCase) && (f.Key.Length == path.Length || path.EndsWith('\\') || f.Key[path.Length] == '\\')).ToList();
}
