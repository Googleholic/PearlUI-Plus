namespace PearUI.Terminal;

/// <summary>
/// Keeps what was made to draw a row's text, so a row that has not changed is not formatted again at every blink of the cursor. Nothing has to
/// tell it about changes: it keeps a copy of the cells and compares them at every paint, which costs next to nothing beside formatting text.
/// Only the rows of the last paint are kept. Plain C# so the tests can link it.
/// </summary>
/// <typeparam name="TLook">Everything besides the cells that decides how a row looks (font size, cell size, scale, theme).</typeparam>
internal sealed class RowCache<TLook, TDrawn> where TDrawn : class
{
    private sealed record Kept(Cell[] Cells, TDrawn Drawn);

    // By line and not by row on the screen: a line that scrolled up is the same line in another place.
    private Dictionary<Line, Kept> _last = new(), _now = new();
    private TLook _look;

    /// <summary>Starts a paint. Another look than last time: nothing of before is used.</summary>
    public void Begin(TLook look)
    {
        if (!EqualityComparer<TLook>.Default.Equals(look, _look)) _last.Clear();
        _look = look;
    }

    /// <summary>What <paramref name="make"/> gave for the first <paramref name="cells"/> cells of this line, from the last paint when they are the same.</summary>
    public TDrawn Get(Line line, int cells, Func<Line, int, TDrawn> make)
    {
        if (!_last.TryGetValue(line, out var kept) || !Same(kept.Cells, line.Cells, cells))
            kept = new Kept(line.Cells.AsSpan(0, cells).ToArray(), make(line, cells));
        _now[line] = kept;
        return kept.Drawn;
    }

    /// <summary>Ends a paint: rows that were not in it are let go.</summary>
    public void End()
    {
        (_last, _now) = (_now, _last);
        _now.Clear();
    }

    private static bool Same(Cell[] a, Cell[] b, int n)
    {
        if (a.Length != n) return false;
        for (int i = 0; i < n; i++)
            if (a[i].Cp != b[i].Cp || a[i].Fg != b[i].Fg || a[i].Bg != b[i].Bg || a[i].Attr != b[i].Attr || a[i].Width != b[i].Width) return false;
        return true;
    }
}
