using System.IO;
using System.Text.RegularExpressions;

namespace PearUI.Core;

/// <summary>
/// Which entries of the installed-apps list are the same program. Entries that start the same file are one app, and so are the 32- and
/// 64-bit copies of a program. Two programs that merely share a file name are not: Adobe Lightroom and Adobe Lightroom Classic are both
/// "lightroom.exe", each in its own folder. Plain C# so the tests can link it.
/// </summary>
public static class AppMerge
{
    /// <summary>Words that only tell two copies of one program apart.</summary>
    private static readonly Regex Edition = new(@"\((x86|x64|arm64|wow|32-bit|64-bit)\)|\b(32|64)-bit\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string Plain(string name) =>
        Regex.Replace(Edition.Replace(name ?? "", " "), @"\s+", " ").Trim().ToLowerInvariant();

    /// <param name="path">The program an entry starts, or null when it must never be merged.</param>
    /// <param name="score">Lower is "more main": the entry that is kept.</param>
    public static List<T> Merge<T>(IEnumerable<T> entries, Func<T, string> path, Func<T, string> name, Func<T, int> score)
    {
        T Main(IEnumerable<T> same) => same.OrderBy(score).ThenBy(e => name(e).Length).First();
        var all = entries.ToList();
        var result = all.Where(e => path(e) == null).ToList();
        result.AddRange(all.Where(e => path(e) != null)
            .GroupBy(path, StringComparer.OrdinalIgnoreCase).Select(Main)
            .GroupBy(e => Path.GetFileName(path(e)).ToLowerInvariant() + "|" + Plain(name(e))).Select(Main));
        return result;
    }
}
