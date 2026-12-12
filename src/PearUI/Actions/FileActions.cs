namespace PearUI.Actions;

/// <summary>Something that can be done with files: "Convert to MP4", "Resize to 2048 px", "Make a PDF".</summary>
/// <param name="Group">The submenu it goes in ("Images", "Video", "PDF"), or null for the top level.</param>
public sealed record FileAction(string Id, string Name, string Glyph, string Group, Func<IReadOnlyList<string>, Task> Run);

/// <summary>The file actions shared by search and Finder.</summary>
public static class FileActions
{
    /// <summary>The ones that fit all of these files; quick enough to call while a menu opens.</summary>
    public static IReadOnlyList<FileAction> For(IReadOnlyList<string> paths) => Array.Empty<FileAction>();
}
