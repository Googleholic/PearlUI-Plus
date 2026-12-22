using System.IO;
using System.Text.Json;

namespace PearUI.MenuBar;

internal sealed record ExternalData(string Id, string Text, string Tooltip, string Status, string Command);

/// <summary>
/// The status files other programs write, read once for every menu bar and again only when a file changed. A file caught half written keeps
/// the item it had. Plain C# so the tests can link it.
/// </summary>
internal sealed class ExternalItemFiles(string folder)
{
    public const int MaxItems = 20, MaxFileBytes = 16 * 1024, MaxTextLength = 40;

    private sealed record Known(DateTime Stamp, long Length, ExternalData Data);
    private readonly Dictionary<string, Known> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The items to show, by id. A folder that cannot be read for a moment gives what was there before.</summary>
    public Dictionary<string, ExternalData> Read()
    {
        try
        {
            var files = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("*.json") : Array.Empty<FileInfo>();
            foreach (string gone in _known.Keys.Except(files.Select(f => f.FullName), StringComparer.OrdinalIgnoreCase).ToList()) _known.Remove(gone);
            foreach (var file in files) Look(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        var found = new Dictionary<string, ExternalData>();
        foreach (var (_, known) in _known.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (known.Data is not { } data) continue;
            if (found.Count >= MaxItems && !found.ContainsKey(data.Id)) break;
            found[data.Id] = data;
        }
        return found;
    }

    private void Look(FileInfo file)
    {
        _known.TryGetValue(file.FullName, out var before);
        if (before != null && before.Stamp == file.LastWriteTimeUtc && before.Length == file.Length) return;
        if (file.Length > MaxFileBytes) { _known[file.FullName] = new(file.LastWriteTimeUtc, file.Length, null); return; }
        try { _known[file.FullName] = new(file.LastWriteTimeUtc, file.Length, Parse(File.ReadAllText(file.FullName), file.Name)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }   // being written: looked at again next time
    }

    /// <summary>Null: nothing to show. A text that is not finished JSON throws.</summary>
    public static ExternalData Parse(string json, string fileName)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        string Str(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

        string text = Str("text").Trim();
        if (text.Length == 0) return null;
        if (text.Length > MaxTextLength) text = text[..MaxTextLength] + "…";
        string id = CleanId(Str("id"));
        if (id.Length == 0) id = CleanId(Path.GetFileNameWithoutExtension(fileName));
        return id.Length == 0 ? null : new ExternalData(id, text, Str("tooltip"), Str("status").ToLowerInvariant(), Str("onClickCommand").Trim());
    }

    private static string CleanId(string id) =>
        new(id.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').Take(64).ToArray());
}

/// <summary>
/// Which links a status item may open. The files sit in a folder any program can write to, so only web pages and the links of well-known
/// apps are let through; Windows' own link types can run programs or change settings.
/// </summary>
internal static class ExternalLinks
{
    private static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https",
        "claude", "metor",
        "discord", "figma", "linear", "msteams", "notion", "obsidian", "slack", "spotify", "tg", "todoist", "vscode", "whatsapp", "zoommtg",
    };

    /// <summary>The address to open, or null when it is not one a status item may open.</summary>
    /// <param name="more">Link types added by hand in settings.json (ExternalItemLinkTypes).</param>
    public static string Allowed(string command, IEnumerable<string> more = null)
    {
        if (string.IsNullOrWhiteSpace(command) || !command.Contains("://", StringComparison.Ordinal)) return null;
        if (!Uri.TryCreate(command, UriKind.Absolute, out var uri)) return null;
        bool ok = Apps.Contains(uri.Scheme) || more != null && more.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase) && !Never.Contains(uri.Scheme);
        return ok ? uri.AbsoluteUri : null;
    }

    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "javascript", "vbscript", "data", "shell", "ms-msdt", "search-ms", "search", "ms-officecmd", "ms-appinstaller", "mshta", "ms-cxh", "ms-cxh-full",
    };
}
