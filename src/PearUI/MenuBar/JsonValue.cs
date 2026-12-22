using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PearUI.MenuBar;

/// <summary>Finds one value in what a web address answered. Plain C# so the tests can link it.</summary>
internal static class JsonValue
{
    public const int Longest = 24;   // of the text in the bar

    /// <summary>Only web pages, by http or https, and without a name and password in the address.</summary>
    public static Uri Address(string text) =>
        Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0 && u.UserInfo.Length == 0 ? u : null;

    /// <param name="path">Such as "data.items[0].price" or "['a.b'].c", also with "$" in front; empty when the answer itself is the value.</param>
    /// <returns>The value as one short line, or null when there is none at that place.</returns>
    public static string Read(string body, string path)
    {
        path = (path ?? "").Trim();
        if (path.StartsWith('$')) path = path[1..];
        if (Steps(path) is not { } steps) return null;
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            var at = doc.RootElement;
            foreach (object step in steps)
            {
                if (step is int i) { if (at.ValueKind != JsonValueKind.Array || i >= at.GetArrayLength()) return null; at = at[i]; }
                else if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty((string)step, out at)) return null;
            }
            return at.ValueKind switch
            {
                JsonValueKind.String => Short(at.GetString()),
                JsonValueKind.Number => Number(at),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };
        }
        catch (JsonException) { return steps.Count == 0 ? Short(body) : null; }   // no JSON: a page that is only the number
        catch (InvalidOperationException) { return null; }                        // text that isn't valid Unicode
    }

    /// <summary>A whole number as it is, any other with at most four digits after the point.</summary>
    private static string Number(JsonElement e) =>
        e.TryGetInt64(out long whole) ? whole.ToString(CultureInfo.CurrentCulture)
        : e.TryGetDouble(out double d) && Math.Abs(d) < 1e15 ? Short(d.ToString("0.####", CultureInfo.CurrentCulture)) : Short(e.GetRawText());

    private static string Short(string text)
    {
        var line = new StringBuilder();
        foreach (char c in (text ?? "").Trim())
        {
            if (line.Length > Longest) break;
            line.Append(char.IsControl(c) ? ' ' : c);
        }
        if (line.Length == 0) return null;
        return line.Length > Longest ? line.ToString(0, Longest).TrimEnd() + "…" : line.ToString();
    }

    /// <summary>Names and numbers on the way to the value; null when the path makes no sense.</summary>
    private static List<object> Steps(string path)
    {
        var steps = new List<object>();
        int i = 0;
        while (i < path.Length)
        {
            if (path[i] == '[')
            {
                int end = path.IndexOf(']', i);
                if (end > i + 1 && path[i + 1] is '\'' or '"') end = path.IndexOf(path[i + 1] + "]", i + 2, StringComparison.Ordinal) is > 0 and var q ? q + 1 : -1;
                if (end < 0) return null;
                string inside = path[(i + 1)..end];
                if (inside.Length >= 2 && inside[0] is '\'' or '"') steps.Add(inside[1..^1]);
                else if (int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) steps.Add(n);
                else return null;
                i = end + 1;
                continue;
            }
            if (path[i] == '.') i++;
            int from = i;
            while (i < path.Length && path[i] is not ('.' or '[')) i++;
            if (i == from) return null;
            steps.Add(path[from..i]);
        }
        return steps;
    }
}
