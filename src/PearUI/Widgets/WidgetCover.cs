namespace PearUI.Widgets;

/// <summary>Whether windows hide a widget altogether. Plain geometry, in device pixels (linked into the tests).</summary>
internal static class WidgetCover
{
    internal readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Empty => Right <= Left || Bottom <= Top;
    }

    /// <summary>True when nothing of <paramref name="widget"/> is left once every window above it is taken away. Several windows can do that together.</summary>
    public static bool Hidden(Box widget, IEnumerable<Box> above)
    {
        if (widget.Empty) return false;
        var open = new List<Box> { widget };
        foreach (var w in above)
        {
            var left = new List<Box>();
            foreach (var part in open) Cut(part, w, left);
            if (left.Count == 0) return true;
            open = left;
        }
        return false;
    }

    /// <summary>What is left of a part around a window: at most a strip on each side.</summary>
    private static void Cut(Box part, Box window, List<Box> left)
    {
        var both = new Box(Math.Max(part.Left, window.Left), Math.Max(part.Top, window.Top), Math.Min(part.Right, window.Right), Math.Min(part.Bottom, window.Bottom));
        if (both.Empty) { left.Add(part); return; }
        foreach (var strip in new[]
        {
            part with { Bottom = both.Top }, part with { Top = both.Bottom },
            new Box(part.Left, both.Top, both.Left, both.Bottom), new Box(both.Right, both.Top, part.Right, both.Bottom),
        })
            if (!strip.Empty) left.Add(strip);
    }
}
