namespace PearUI.Shell.Look;

internal enum LookKind { Text, Heading, Bullet, Code, Quote, Line, Table }

/// <summary>A piece of text that looks the same from start to end.</summary>
internal readonly record struct LookRun(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Link = false);

/// <summary>A paragraph, a heading (1 is the largest), a list item (1 is the outermost level) or a table.</summary>
internal sealed record LookBlock(LookKind Kind, IReadOnlyList<LookRun> Runs, int Level = 0, string Mark = null)
{
    public List<string[]> Rows { get; init; }   // of a table
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>What Quick Look shows of a document, whatever it was written in.</summary>
internal sealed class LookDoc
{
    public const int MostBlocks = 400, MostRows = 100, MostColumns = 20;

    public List<LookBlock> Blocks { get; } = new();
    /// <summary>There is more in the file.</summary>
    public bool Cut { get; set; }
    /// <summary>The names of the sheets, for a spreadsheet: the first one is shown.</summary>
    public List<string> Sheets { get; init; }

    public bool Full => Blocks.Count >= MostBlocks;
    public void Add(LookKind kind, string text, int level = 0, string mark = null) => Blocks.Add(new(kind, new[] { new LookRun(text) }, level, mark));
}
