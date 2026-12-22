namespace PearUI.MenuBar;

public enum NotificationMode { Show, Quiet, Summary }

/// <summary>What the user wants from one app's notifications.</summary>
public sealed class NotificationRule
{
    public string App { get; set; } = "";    // its app id
    public string Name { get; set; } = "";
    public NotificationMode Mode { get; set; }
}

/// <summary>Decides what becomes of a notification. All of them stay in the list whatever is decided. Plain C# so the tests can link it.</summary>
internal static class NotificationRules
{
    /// <param name="Banner">It pops up now.</param>
    /// <param name="Hold">It is told later, in the summary.</param>
    public readonly record struct Outcome(bool Banner, bool Hold);

    /// <param name="focus">Do Not Disturb is on.</param>
    /// <param name="away">Nobody is at the PC.</param>
    /// <param name="summary">The summary of what came during those is on.</param>
    /// <param name="urgent">It has one of the words that get through Focus.</param>
    public static Outcome Decide(NotificationMode mode, bool focus, bool away, bool summary, bool urgent) => mode switch
    {
        NotificationMode.Quiet => new(false, false),
        NotificationMode.Summary => new(false, true),
        _ => new(!focus || urgent, summary && (away || focus && !urgent)),
    };

    public static NotificationMode ModeOf(IEnumerable<NotificationRule> rules, string app) =>
        string.IsNullOrEmpty(app) ? NotificationMode.Show : rules?.FirstOrDefault(r => string.Equals(r?.App, app, StringComparison.OrdinalIgnoreCase))?.Mode ?? NotificationMode.Show;

    /// <summary>The rules with this one in them. An app that is to show as usual needs none.</summary>
    public static List<NotificationRule> With(IEnumerable<NotificationRule> rules, string app, string name, NotificationMode mode)
    {
        var all = (rules ?? Array.Empty<NotificationRule>()).Where(r => r != null && !string.Equals(r.App, app, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mode != NotificationMode.Show) all.Add(new() { App = app, Name = name ?? "", Mode = mode });
        return all.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Does one of the words, separated by commas, stand in one of the texts as a word of its own?</summary>
    public static bool HasWord(string words, params string[] texts)
    {
        foreach (string word in (words ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (string text in texts)
                for (int at = -1; text != null && (at = text.IndexOf(word, at + 1, StringComparison.CurrentCultureIgnoreCase)) >= 0;)
                {
                    int end = at + word.Length;
                    if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (end >= text.Length || !char.IsLetterOrDigit(text[end]))) return true;
                }
        return false;
    }

    /// <summary>"Mail 5, Chat 2": the apps with the most first.</summary>
    public static string Counts(IEnumerable<string> apps, int most = 4)
    {
        var groups = apps.GroupBy(a => a).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        return string.Join(", ", groups.Take(most).Select(g => g.Key + " " + g.Count())) + (groups.Count > most ? "…" : "");
    }
}
