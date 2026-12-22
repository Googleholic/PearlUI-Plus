using System.IO;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Launcher;

/// <summary>Search results that hand over to Claude: the folder in front, or the question that was typed.</summary>
internal static class SearchClaude
{
    private const string Glyph = "\uE8BD";
    private static readonly string[] Starts = { "ask claude", "claude" };

    /// <summary>"claude …" and "ask claude …", at the top.</summary>
    public static void AddTo(List<SearchResult> to, string query, FrontSelection front)
    {
        if (query.Length < 3 || !AskClaude.Offered) return;
        string typed = Starts.Select(s => ActionQuery.After(query, s)).FirstOrDefault(t => t != null);
        double score = typed != null ? 135 : SearchProviders.Score("Start Claude Here", query) - 10;
        if (score < 50) return;
        if (!string.IsNullOrEmpty(typed)) to.Add(Question(typed, score + 1));
        // The desktop is where the front folder is when nothing else is: a session there is rarely what is meant, but it is what it says.
        string folder = front.Folder;
        if (folder == null || !Path.IsPathRooted(folder)) return;
        to.Add(new SearchResult
        {
            Title = Loc.T("Start Claude Here"), Subtitle = Loc.F("In {0}", Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder),
            Category = "Claude", Glyph = Glyph, Score = score, Execute = () => AskClaude.Here(folder, typed),
        });
    }

    /// <summary>For anything that reads like a question or a sentence, at the end beside the web.</summary>
    public static SearchResult Last(string query) =>
        AskClaude.Offered && query.Count(c => c == ' ') >= 2 && !Starts.Any(s => ActionQuery.After(query, s) != null) ? Question(query, 2) : null;

    private static SearchResult Question(string text, double score) => new()
    {
        Title = Loc.F("Ask Claude “{0}”", text), Subtitle = Loc.T("In a new chat"), Category = "Claude", Glyph = Glyph, Score = score, Execute = () => AskClaude.Chat(text),
    };
}
