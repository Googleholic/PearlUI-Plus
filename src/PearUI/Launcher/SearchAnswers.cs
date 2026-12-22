using System.Globalization;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Launcher;

/// <summary>Percentages, GST, dates and times in other cities as search results.</summary>
internal static class SearchAnswers
{
    public static void AddTo(List<SearchResult> to, string query)
    {
        string country = null;
        try { country = RegionInfo.CurrentRegion.TwoLetterISORegionName; } catch (ArgumentException) { }
        double score = 199;
        foreach (var a in new Answers(DateTime.Now, TimeZoneInfo.Local, country, CultureInfo.CurrentCulture).For(query))
        {
            string copy = a.Copy;
            to.Add(new SearchResult
            {
                Title = Loc.F(a.Title, a.TitleWith), Subtitle = Loc.F(a.About, a.AboutWith) + "   " + Loc.T("(Enter to copy)"), Category = Loc.T("Answer"), Glyph = "\uE8EF", Score = score--,
                Execute = () => SearchActions.Copy(copy),
            });
        }
    }
}
