using PearUI.Tiling;

namespace PearUI.Shell;

/// <summary>A stretch of the long side of a screen, in twelfths: halves, thirds and quarters are all whole numbers of them.</summary>
internal readonly record struct Part(int From, int To);

/// <summary>
/// Thirds, quarters and the middle of a screen: columns on a wide screen, rows on one that stands upright. Each action has a few sizes, and
/// doing it again on the same window goes to the next one. Plain C# so the tests can link it.
/// </summary>
internal static class SnapCycle
{
    /// <summary>How far off a window may be and still count as being there: a terminal only takes whole lines and columns.</summary>
    private const int Tolerance = 20;

    /// <summary>Action id → its sizes. The first is what its name says; the others keep the same edge, or the same middle.</summary>
    public static readonly IReadOnlyDictionary<string, Part[]> All = new Dictionary<string, Part[]>
    {
        ["win-third-1"] = new Part[] { new(0, 4), new(0, 6), new(0, 8) },
        ["win-third-2"] = new Part[] { new(4, 8), new(3, 9), new(2, 10) },
        ["win-third-3"] = new Part[] { new(8, 12), new(6, 12), new(4, 12) },
        ["win-twothirds-1"] = new Part[] { new(0, 8), new(0, 6), new(0, 4) },
        ["win-twothirds-2"] = new Part[] { new(4, 12), new(6, 12), new(8, 12) },
        ["win-middle"] = new Part[] { new(3, 9), new(2, 10), new(4, 8) },
        ["win-quarter-1"] = new Part[] { new(0, 3), new(0, 6), new(0, 9) },
        ["win-quarter-2"] = new Part[] { new(3, 6), new(3, 9), new(3, 12) },
        ["win-quarter-3"] = new Part[] { new(6, 9), new(3, 9), new(0, 9) },
        ["win-quarter-4"] = new Part[] { new(9, 12), new(6, 12), new(3, 12) },
    };

    /// <summary>The part of this work area, in pixels. Neighbouring parts always meet, without a gap or an overlap.</summary>
    public static TileRect Rect(Part p, TileRect area)
    {
        bool rows = area.H > area.W;
        int length = rows ? area.H : area.W;
        int from = length * p.From / 12, to = length * p.To / 12;
        return rows ? new(area.X, area.Y + from, area.W, to - from) : new(area.X + from, area.Y, to - from, area.H);
    }

    /// <summary>
    /// Where a window ends up that can't be as small as asked: it keeps to the edge it was meant for (or to the middle) and stays on the screen.
    /// A window that fits is left where it was asked to go.
    /// </summary>
    public static TileRect Fit(TileRect want, TileSize min, TileRect area)
    {
        if (min.W <= want.W && min.H <= want.H) return want;
        var (x, w) = Fit(want.X, want.W, min.W, area.X, area.W);
        var (y, h) = Fit(want.Y, want.H, min.H, area.Y, area.H);
        return new(x, y, w, h);
    }

    private static (int Start, int Length) Fit(int start, int length, int min, int from, int room)
    {
        if (min <= length) return (start, length);
        int end = from + room;
        int at = start <= from ? from : start + length >= end ? end - min : start + (length - min) / 2;
        return (Math.Max(from, Math.Min(at, end - min)), min);   // wider than the screen: its left (or top) end shows
    }

    /// <summary>
    /// The size that comes next. The first one, unless the window is where this action put it (or already at the first size). Sizes that would
    /// change nothing, because the window can't be that small, are passed over.
    /// </summary>
    /// <param name="last">The size this same action gave this same window last, or -1.</param>
    public static int Next(IReadOnlyList<Part> sizes, TileRect area, TileSize min, TileRect now, int last)
    {
        bool At(int i) => Fit(Rect(sizes[i], area), min, area).Near(now, Tolerance);
        int next = last >= 0 && last < sizes.Count && At(last) ? (last + 1) % sizes.Count : 0;
        for (int tried = 0; tried < sizes.Count && At(next); tried++) next = (next + 1) % sizes.Count;
        return next;
    }
}
