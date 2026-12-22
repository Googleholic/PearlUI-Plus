using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>Fills in a saved text: {date}, {time}, {clipboard}, {query} (what was typed after its code) and {cursor} (where to go on typing). Plain C# so the tests can link it.</summary>
internal static class SnippetText
{
    private static readonly Regex Slot = new(@"\{(date|time|clipboard|query|cursor)\}", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool Uses(string template, string slot) => (template ?? "").Contains("{" + slot + "}", StringComparison.OrdinalIgnoreCase);

    /// <param name="Back">How often to press the left arrow after pasting, to be at {cursor}.</param>
    public readonly record struct Filled(string Text, int Back);

    /// <summary>What is filled in is only text: a {date} on the clipboard stays as it is.</summary>
    public static Filled Fill(string template, string query, string clipboard, DateTime now, CultureInfo culture)
    {
        int cursor = -1, moved = 0;
        string text = Slot.Replace(template ?? "", m =>
        {
            string with = m.Groups[1].Value.ToLowerInvariant() switch
            {
                "date" => now.ToString("d", culture), "time" => now.ToString("t", culture), "clipboard" => clipboard ?? "", "query" => query ?? "", _ => "",
            };
            if (cursor < 0 && m.Groups[1].Value.Equals("cursor", StringComparison.OrdinalIgnoreCase)) cursor = m.Index + moved;
            moved += with.Length - m.Length;
            return with;
        });
        if (cursor < 0) return new(text, 0);
        // The end of a line is one step, and so is a letter with its accents or an emoji.
        int back = StringInfo.ParseCombiningCharacters(text[cursor..].Replace("\r\n", "\n")).Length;
        return new(text, back <= 1000 ? back : 0);
    }

    /// <summary>One line of it, for a list.</summary>
    public static string Line(string template)
    {
        string line = Regex.Replace((template ?? "").Trim(), @"\s+", " ");
        return line.Length <= 100 ? line : line[..(char.IsHighSurrogate(line[98]) ? 98 : 99)] + "…";
    }
}
