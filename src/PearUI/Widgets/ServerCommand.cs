using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Widgets;

/// <summary>A command the user wrote themselves, to be run on their server. Plain C# so the tests can link it.</summary>
public sealed class ServerCommand
{
    private const int LongestOutput = 60_000;

    public string Name { get; set; } = "";
    public string Line { get; set; } = "";

    /// <summary>It has a name and one line to run.</summary>
    public static bool Usable(ServerCommand c) =>
        !string.IsNullOrWhiteSpace(c?.Name) && !string.IsNullOrWhiteSpace(c.Line) && !c.Line.Any(char.IsControl);

    private static readonly Regex Codes = new(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)?|[@-Z\\-_])", RegexOptions.Compiled);

    /// <summary>What it said, as plain text: no colours or other terminal codes, and only the end of something very long.</summary>
    public static string Clean(string output)
    {
        output ??= "";
        if (output.Length > LongestOutput) output = "…" + output[^LongestOutput..];
        output = Codes.Replace(output, "").Replace("\r\n", "\n");
        var text = new StringBuilder(output.Length);
        int line = 0;
        foreach (char c in output)
        {
            if (c == '\r') { text.Length = line; continue; }   // a progress line that writes over itself
            if (c != '\n' && c != '\t' && char.IsControl(c)) continue;
            text.Append(c);
            if (c == '\n') line = text.Length;
        }
        return text.ToString().TrimEnd();
    }
}
