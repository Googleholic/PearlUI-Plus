namespace PearUI.Tiling;

/// <summary>A rectangle in screen pixels.</summary>
internal readonly record struct TileRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
    public bool Overlaps(TileRect o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
    public TileRect Deflate(int by) => new(X + by, Y + by, Math.Max(1, W - 2 * by), Math.Max(1, H - 2 * by));

    public bool Near(TileRect o, int tolerance) =>
        Math.Abs(X - o.X) <= tolerance && Math.Abs(Y - o.Y) <= tolerance && Math.Abs(W - o.W) <= tolerance && Math.Abs(H - o.H) <= tolerance;

    /// <summary>The same place and size in relation to another screen, never larger than it.</summary>
    public TileRect Carry(TileRect from, TileRect to)
    {
        if (from.W <= 0 || from.H <= 0) return to;
        int w = Math.Min(to.W, (int)((long)W * to.W / from.W)), h = Math.Min(to.H, (int)((long)H * to.H / from.H));
        int x = to.X + (int)((long)(X - from.X) * to.W / from.W), y = to.Y + (int)((long)(Y - from.Y) * to.H / from.H);
        return new(Math.Clamp(x, to.X, to.Right - w), Math.Clamp(y, to.Y, to.Bottom - h), w, h);
    }
}

internal readonly record struct TileSize(int W, int H);

internal enum TileSide { Left, Right, Up, Down }

/// <summary>What the user did with the mouse: moved the window, or pulled one or two of its edges (how far outwards, in pixels).</summary>
internal readonly record struct TileDrag(bool Resized, int Left, int Right, int Up, int Down)
{
    private const int Slack = 2, Reach = 60;

    /// <summary>
    /// A resize leaves the opposite edge where it was and ends with the pointer on the edge that moved. Anything else that changes the
    /// size (Windows snapping the window to half a screen when it is dropped at the edge) was a move.
    /// </summary>
    public static TileDrag Read(TileRect start, TileRect end, int pointerX, int pointerY)
    {
        int l = start.X - end.X, r = end.Right - start.Right, u = start.Y - end.Y, d = end.Bottom - start.Bottom;
        bool ml = Math.Abs(l) > Slack, mr = Math.Abs(r) > Slack, mu = Math.Abs(u) > Slack, md = Math.Abs(d) > Slack;
        bool none = !(ml || mr || mu || md);
        if (none || (ml && mr) || (mu && md)) return default;
        bool at = (!ml || Math.Abs(pointerX - end.X) <= Reach) && (!mr || Math.Abs(pointerX - end.Right) <= Reach)
               && (!mu || Math.Abs(pointerY - end.Y) <= Reach) && (!md || Math.Abs(pointerY - end.Bottom) <= Reach);
        return at ? new(true, ml ? l : 0, mr ? r : 0, mu ? u : 0, md ? d : 0) : default;
    }
}

internal static class TileGeometry
{
    /// <summary>
    /// The tile next to <paramref name="from"/> on that side: the nearest one that shares some of its edge, otherwise (on another screen,
    /// say) the nearest one that lies on that side at all. 0 when there is none.
    /// </summary>
    public static long Neighbour(IReadOnlyDictionary<long, TileRect> tiles, long id, TileSide side)
    {
        if (!tiles.TryGetValue(id, out var from)) return 0;
        long best = 0;
        (int Aside, int Away, int Off) score = default;
        foreach (var (other, r) in tiles)
        {
            if (other == id) continue;
            int away = side switch
            {
                TileSide.Left => from.X - r.Right,
                TileSide.Right => r.X - from.Right,
                TileSide.Up => from.Y - r.Bottom,
                _ => r.Y - from.Bottom,
            };
            if (away < -1) continue;
            bool flat = side is TileSide.Left or TileSide.Right;
            int shared = flat ? Math.Min(from.Bottom, r.Bottom) - Math.Max(from.Y, r.Y) : Math.Min(from.Right, r.Right) - Math.Max(from.X, r.X);
            int off = flat ? Math.Abs(from.Y + from.H / 2 - (r.Y + r.H / 2)) : Math.Abs(from.X + from.W / 2 - (r.X + r.W / 2));
            var s = (shared > 0 ? 0 : 1, away, off);
            if (best == 0 || s.CompareTo(score) < 0) { best = other; score = s; }
        }
        return best;
    }
}
