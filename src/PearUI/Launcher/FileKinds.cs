using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using PearUI.Finder;

namespace PearUI.Launcher;

/// <summary>
/// The picture and the name of a kind of file ("PDF File"), by its ending. No file is looked at, so a drive that sleeps is not woken by results
/// going by, and there is one picture for each kind instead of one for every file ever found.
/// </summary>
internal static class FileKinds
{
    private static readonly ConcurrentDictionary<string, (ImageSource Icon, string Name)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Asks Windows the first time: not for the UI thread.</summary>
    public static (ImageSource Icon, string Name) Of(string path, bool folder)
    {
        string ending = folder ? "\\" : Path.GetExtension(path);
        if (Known.TryGetValue(ending, out var known)) return known;
        try { known = FinderThumbs.Kind(folder ? "" : ending, folder); } catch { return default; }
        if (known.Icon != null && Known.Count < 500) Known[ending] = known;
        return known;
    }
}
