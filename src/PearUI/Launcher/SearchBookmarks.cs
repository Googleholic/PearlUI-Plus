using System.IO;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Launcher;

/// <summary>Bookmarks as search results. The files are looked at when search opens, and read again only when one was written since. For the UI thread.</summary>
internal static class SearchBookmarks
{
    private const int Most = 4;
    private static IReadOnlyList<Bookmark> _all = Array.Empty<Bookmark>();
    private static string _seen = "";
    private static bool _reading;

    /// <summary>Search has opened.</summary>
    public static async void Wake()
    {
        if (!SettingsStore.Current.SearchBookmarks) { (_all, _seen) = (Array.Empty<Bookmark>(), ""); return; }
        if (_reading) return;
        _reading = true;
        try
        {
            string seen = _seen;
            var (now, all) = await Task.Run(() =>
            {
                var files = BookmarkFile.Files(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
                string state = string.Join('|', files.Select(f => f.Path + File.GetLastWriteTimeUtc(f.Path).Ticks));
                return (state, state == seen ? null : files.SelectMany(f => BookmarkFile.Read(f.Path, f.Browser)).ToList());
            });
            if (all != null) (_all, _seen) = (all, now);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { _reading = false; }
    }

    public static void AddTo(List<SearchResult> to, string query)
    {
        if (!SettingsStore.Current.SearchBookmarks) return;
        foreach (var (b, score) in BookmarkFile.Find(_all, query, Most))
            to.Add(new SearchResult
            {
                Title = b.Name, Subtitle = (b.Where == null ? "" : b.Where + "   ") + b.Address, Category = Loc.F("{0} Bookmark", b.Browser), Glyph = "\uE734", Score = score,
                Execute = () => Launch.Open(b.Address),
            });
    }
}
