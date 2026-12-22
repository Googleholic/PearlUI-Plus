using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Shell.Look;

/// <summary>Reads the parts of Markdown that people use. Pictures are not fetched and HTML stays text. Plain C# so the tests can link it.</summary>
internal static class Markdown
{
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);
    private static readonly Regex Item = new(@"^(\s*)([-*+]|\d{1,9}[.)])\s+(.*)$", RegexOptions.None, Limit);
    private static readonly Regex Heading = new(@"^ {0,3}(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.None, Limit);
    private static readonly Regex Rule = new(@"^ {0,3}([-*_])(\s*\1){2,}\s*$", RegexOptions.None, Limit);
    private static readonly Regex Dashes = new(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.None, Limit);

    public static LookDoc Read(string text)
    {
        var doc = new LookDoc();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new StringBuilder();
        void End()
        {
            if (paragraph.Length > 0) doc.Blocks.Add(new(LookKind.Text, Inline(paragraph.ToString())));
            paragraph.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            if (doc.Full) { doc.Cut = true; return doc; }
            string line = lines[i], trimmed = line.Trim();
            if (i == 0 && trimmed == "---" && Array.FindIndex(lines, 1, l => l.Trim() == "---") is > 0 and < 60 and var close)   // the notes some programs put on top
            {
                doc.Add(LookKind.Code, string.Join("\n", lines[1..close]));
                i = close;
            }
            else if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                End();
                string fence = trimmed[..3];
                int end = i + 1;
                while (end < lines.Length && !lines[end].TrimStart().StartsWith(fence, StringComparison.Ordinal)) end++;
                doc.Add(LookKind.Code, string.Join("\n", lines[(i + 1)..end]));
                i = end;
            }
            else if (trimmed.Length == 0) End();
            else if (Heading.Match(line) is { Success: true } h) { End(); doc.Blocks.Add(new(LookKind.Heading, Inline(h.Groups[2].Value), h.Groups[1].Length)); }
            else if (paragraph.Length > 0 && trimmed.Trim('=').Length == 0) { doc.Blocks.Add(new(LookKind.Heading, Inline(paragraph.ToString()), 1)); paragraph.Clear(); }
            else if (paragraph.Length > 0 && trimmed.Length > 1 && trimmed.Trim('-').Length == 0) { doc.Blocks.Add(new(LookKind.Heading, Inline(paragraph.ToString()), 2)); paragraph.Clear(); }
            else if (Rule.IsMatch(line)) { End(); doc.Add(LookKind.Line, ""); }
            else if (trimmed.Contains('|') && i + 1 < lines.Length && lines[i + 1].Contains('|') && Dashes.IsMatch(lines[i + 1]))
            {
                End();
                var rows = new List<string[]> { Cells(trimmed) };
                int at = i + 2;
                for (; at < lines.Length && lines[at].Contains('|') && rows.Count < LookDoc.MostRows; at++) rows.Add(Cells(lines[at].Trim()));
                doc.Blocks.Add(new(LookKind.Table, Array.Empty<LookRun>()) { Rows = rows });
                i = at - 1;
            }
            else if (Item.Match(line) is { Success: true } item)
            {
                End();
                string mark = item.Groups[2].Value, rest = item.Groups[3].Value;
                if (char.IsDigit(mark[0])) { }
                else if (rest.StartsWith("[ ] ", StringComparison.Ordinal)) (mark, rest) = ("☐", rest[4..]);
                else if (rest.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase)) (mark, rest) = ("☑", rest[4..]);
                else mark = "•";
                // A line that goes on, set in, belongs to the item.
                while (i + 1 < lines.Length && lines[i + 1].Length > 1 && char.IsWhiteSpace(lines[i + 1][0]) && lines[i + 1].Trim().Length > 0 && !Item.IsMatch(lines[i + 1]) && !lines[i + 1].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    rest += " " + lines[++i].Trim();
                doc.Blocks.Add(new(LookKind.Bullet, Inline(rest), 1 + Math.Min(5, item.Groups[1].Value.Replace("\t", "    ").Length / 2), mark));
            }
            else if (trimmed[0] == '>') { End(); doc.Blocks.Add(new(LookKind.Quote, Inline(trimmed.TrimStart('>', ' ')))); }
            else
            {
                if (paragraph.Length > 0) paragraph.Append(' ');
                paragraph.Append(trimmed.TrimEnd('\\'));
                if (line.EndsWith("  ", StringComparison.Ordinal) || trimmed.EndsWith('\\')) End();
            }
        }
        End();
        return doc;
    }

    private static string[] Cells(string row)
    {
        if (row.StartsWith('|')) row = row[1..];
        if (row.EndsWith('|') && !row.EndsWith("\\|", StringComparison.Ordinal)) row = row[..^1];
        return Regex.Split(row, @"(?<!\\)\|", RegexOptions.None, Limit).Take(LookDoc.MostColumns).Select(c => string.Concat(Inline(c.Trim()).Select(r => r.Text))).ToArray();
    }

    /// <summary>Bold, italic, code and links within a line.</summary>
    public static List<LookRun> Inline(string s)
    {
        var runs = new List<LookRun>();
        var text = new StringBuilder();
        bool bold = false, italic = false;
        void Flush() { if (text.Length > 0) runs.Add(new(text.ToString(), bold, italic)); text.Clear(); }

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length && char.IsPunctuation(s[i + 1]) | char.IsSymbol(s[i + 1])) text.Append(s[++i]);
            else if (c == '`')
            {
                int ticks = 1;
                while (i + ticks < s.Length && s[i + ticks] == '`') ticks++;
                int end = s.IndexOf(new string('`', ticks), i + ticks, StringComparison.Ordinal);
                if (end < 0) { text.Append('`', ticks); i += ticks - 1; continue; }
                Flush();
                runs.Add(new(s[(i + ticks)..end].Trim(), bold, italic, Code: true));
                i = end + ticks - 1;
            }
            else if (c is '*' or '_')
            {
                bool two = i + 1 < s.Length && s[i + 1] == c;
                int after = i + (two ? 2 : 1);
                bool opens = after < s.Length && !char.IsWhiteSpace(s[after]), closes = i > 0 && !char.IsWhiteSpace(s[i - 1]);
                bool inWord = c == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1]) && after < s.Length && char.IsLetterOrDigit(s[after]);   // a_file_name
                bool on = two ? bold : italic;
                if (inWord || !(on ? closes : opens && s.IndexOf(new string(c, two ? 2 : 1), after, StringComparison.Ordinal) > 0)) { text.Append(s, i, after - i); i = after - 1; continue; }
                Flush();
                if (two) bold = !bold; else italic = !italic;
                i = after - 1;
            }
            else if ((c == '[' || c == '!' && i + 1 < s.Length && s[i + 1] == '[') && Link(s, c == '!' ? i + 1 : i) is { } link)
            {
                Flush();
                runs.Add(new(c == '!' ? "[" + link.Text + "]" : link.Text, bold, italic, Link: true));
                i = link.End;
            }
            else text.Append(c);
        }
        Flush();
        return runs;
    }

    /// <summary>[text](address), starting at the bracket.</summary>
    private static (string Text, int End)? Link(string s, int at)
    {
        int depth = 0, close = -1;
        for (int i = at; i < s.Length && close < 0; i++)
        {
            if (s[i] == '[') depth++;
            else if (s[i] == ']' && --depth == 0) close = i;
        }
        if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return null;
        depth = 0;
        for (int i = close + 1; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && --depth == 0) return (string.Concat(Inline(s[(at + 1)..close]).Select(r => r.Text)), i);
        }
        return null;
    }
}
