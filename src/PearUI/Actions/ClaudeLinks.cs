namespace PearUI.Actions;

/// <summary>
/// The links the Claude app documents: a new Claude Code session in a folder, and a new chat, both with text already typed in. Claude asks
/// about the folder first, and nothing is sent until Enter is pressed there. Plain C# so the tests can link it.
/// </summary>
internal static class ClaudeLinks
{
    private const int MostText = 4000;   // Windows cuts off or refuses much longer links

    public static string Code(string folder, string text = null) =>
        "claude://code/new?folder=" + Uri.EscapeDataString(folder) + (string.IsNullOrWhiteSpace(text) ? "" : "&q=" + Escape(text));

    public static string Chat(string text) => "claude://claude.ai/new" + (string.IsNullOrWhiteSpace(text) ? "" : "?q=" + Escape(text));

    /// <summary>For files: where the session starts, and words that say which files are meant. A link can't carry a file itself.</summary>
    public static (string Folder, string Text) ForFiles(IReadOnlyList<string> paths)
    {
        string folder = System.IO.Path.GetDirectoryName(paths[0].TrimEnd('\\')) ?? paths[0];
        var names = paths.Take(20).Select(p => "\"" + System.IO.Path.GetFileName(p.TrimEnd('\\')) + "\"");
        return (folder, string.Join(", ", names) + (paths.Count > 20 ? ", …" : "") + ": ");
    }

    private static string Escape(string text)
    {
        text = text.Trim(' ', '\r', '\n') is { Length: > MostText } far ? far[..(char.IsHighSurrogate(far[MostText - 1]) ? MostText - 1 : MostText)] : text;
        return Uri.EscapeDataString(text);
    }
}
