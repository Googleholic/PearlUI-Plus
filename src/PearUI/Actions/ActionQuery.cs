using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>Reads what was typed in search as something to do: "resize photo 1600", "timer 1h 30m tea".</summary>
internal static class ActionQuery
{
    private static readonly HashSet<string> Filler = new() { "to", "the", "a", "an", "this", "these", "into", "as", "my", "in", "of", "from", "for", "with", "selected" };

    /// <summary>The words an action is found by. At least one of the verbs has to be typed, so that "photo" alone does not bring up everything that can be done with one.</summary>
    public sealed class Words
    {
        public readonly string Name;
        public readonly string[] Verbs, Others;

        public Words(string name, string verbs, string others = "")
        {
            Name = name.ToLowerInvariant().TrimEnd('…');
            Verbs = Split(verbs);
            Others = Split(others).Concat(Split(name)).ToArray();
        }
    }

    private static string[] Split(string s) => s.ToLowerInvariant().Split(new[] { ' ', '…', '(', ')', ',' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// 0 = no match. At most 95, against 100 to 130 for an app whose name starts with the same words (SearchProviders.Score), so an app
    /// always comes before an action that fits equally well.
    /// </summary>
    /// <param name="value">The number typed with it ("1600", "1600px"), when <paramref name="takesValue"/>.</param>
    public static double Match(Words words, string query, bool takesValue, out int? value)
    {
        value = null;
        var tokens = Split(query);
        if (tokens.Length == 0) return 0;
        if (string.Join(' ', tokens) == words.Name) return 95;
        int exact = 0, prefix = 0;
        bool verb = false, verbExact = false;
        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (i > 0 && Filler.Contains(t)) continue;
            if (words.Verbs.Contains(t)) { verb = verbExact = true; exact++; continue; }
            if (t.Length >= 3 && words.Verbs.Any(v => v.StartsWith(t, StringComparison.Ordinal))) { verb = true; prefix++; continue; }
            if (words.Others.Contains(t)) { exact++; continue; }
            if (takesValue && value == null && i > 0 && Pixels(t) is int px) { value = px; exact++; continue; }
            // Letters of a word still being typed: "resize ph".
            if (i > 0 && words.Others.Any(o => o.StartsWith(t, StringComparison.Ordinal))) { prefix++; continue; }
            return 0;
        }
        if (!verb) return 0;
        return (verbExact ? 70 : 50) + Math.Min(20, 10 * (exact + prefix - 1)) - Math.Min(5, prefix);
    }

    /// <summary>Puts the new ones among the old by score. An old one stays before a new one that scores the same, and the old keep their order.</summary>
    public static void Merge<T>(List<T> old, IEnumerable<T> added, Func<T, double> score)
    {
        foreach (var a in added)
        {
            int at = old.FindIndex(o => score(o) < score(a));
            old.Insert(at < 0 ? old.Count : at, a);
        }
    }

    private static int? Pixels(string t)
    {
        if (t.EndsWith("px")) t = t[..^2];
        return int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 16 and <= 20000 ? n : null;
    }

    /// <summary>What follows a word at the start of the query: "quit chrome" with "quit" gives "chrome", "quit" gives "". Null when it starts with something else.</summary>
    public static string After(string query, string word)
    {
        if (string.IsNullOrEmpty(word)) return null;
        query = query.TrimStart();
        if (!query.StartsWith(word, StringComparison.CurrentCultureIgnoreCase)) return null;
        if (query.Length == word.Length) return "";
        return char.IsWhiteSpace(query[word.Length]) ? query[(word.Length + 1)..].Trim() : null;
    }

    private static readonly Regex TimePart = new(@"^\s*(\d+(?:[.,]\d+)?)\s*(hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)?(?=\s|\d|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>"10", "10 min", "1h 30m", "90 s tea": how long, and what is left over as its name. A plain number is minutes.</summary>
    public static bool Duration(string text, out TimeSpan time, out string label)
    {
        time = TimeSpan.Zero;
        double seconds = 0;
        bool any = false;
        string last = null;
        for (Match m; (m = TimePart.Match(text)).Success; text = text[m.Length..])
        {
            string unit = m.Groups[2].Value.ToLowerInvariant();
            if (unit.Length == 0)
            {
                // A number with no unit: minutes on its own ("timer 10 tea"), or the smaller unit after a larger one ("1h 30").
                if (any && last != "h") break;
                unit = "m";
            }
            if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)) break;
            last = unit[..1];
            seconds += n * (last == "h" ? 3600 : last == "m" ? 60 : 1);
            any = true;
        }
        label = text.Trim();
        foreach (string word in new[] { "for ", "called " }) if (label.StartsWith(word, StringComparison.OrdinalIgnoreCase)) label = label[word.Length..].Trim();
        if (!any || seconds < 1 || seconds > 99 * 3600) return false;
        time = TimeSpan.FromSeconds(Math.Round(seconds));
        return true;
    }

    /// <summary>"10 min", "1 h 30 min", "45 s".</summary>
    public static string Describe(TimeSpan t)
    {
        var parts = new List<string>();
        if ((int)t.TotalHours > 0) parts.Add((int)t.TotalHours + " h");
        if (t.Minutes > 0) parts.Add(t.Minutes + " min");
        if (t.Seconds > 0) parts.Add(t.Seconds + " s");
        return string.Join(' ', parts);
    }
}
