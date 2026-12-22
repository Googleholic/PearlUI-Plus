namespace PearUI.MenuBar;

/// <summary>Where the column of banners goes so that it covers no popup of the bar that is open: right edge, then left of the popups, then below them. Plain C#, in device pixels.</summary>
internal static class BannerPlacement
{
    public readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Meets(Box o) => Left < o.Right && o.Left < Right && Top < o.Bottom && o.Top < Bottom;
    }

    /// <param name="area">The display without the bar.</param>
    /// <param name="width">Of the widest banner.</param>
    /// <param name="height">Of all of them, one under the other.</param>
    /// <param name="edge">Kept free at the right.</param>
    /// <param name="gap">Between banners and to what they make room for.</param>
    /// <param name="popups">What is open, on any display.</param>
    /// <returns>The right edge and the top of the column.</returns>
    public static (int Right, int Top) Place(Box area, int width, int height, int edge, int gap, IEnumerable<Box> popups)
    {
        int right = area.Right - edge, top = area.Top + gap;
        var there = popups.Where(p => p.Meets(area)).ToList();
        bool Free(int r, int t) => r - width >= area.Left && t + height <= area.Bottom && !there.Any(p => p.Meets(new Box(r - width, t, r, t + height)));
        if (there.Count == 0 || Free(right, top)) return (right, top);
        foreach (int r in there.Select(p => p.Left - gap).Where(r => r < right).OrderByDescending(r => r)) if (Free(r, top)) return (r, top);
        foreach (int t in there.Select(p => p.Bottom + gap).Where(t => t > top).OrderBy(t => t)) if (Free(right, t)) return (right, t);
        return (right, top);   // no room anywhere
    }
}
