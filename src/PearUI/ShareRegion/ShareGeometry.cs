using PearUI.Tiling;

namespace PearUI.ShareRegion;

/// <summary>The shapes and places for sharing a part of the screen. Plain C# so the tests can link it.</summary>
internal static class ShareGeometry
{
    public const int Smallest = 160;

    /// <summary>The largest 16:9 part of a screen, at its left (0), in its middle (1) or at its right (2). On an upright screen: top, middle, bottom.</summary>
    public static TileRect Part(TileRect screen, int which)
    {
        int w = Math.Min(screen.W, screen.H * 16 / 9), h = Math.Min(screen.H, screen.W * 9 / 16);
        return Even(new(screen.X + (screen.W - w) * which / 2, screen.Y + (screen.H - h) * which / 2, w, h));
    }

    /// <summary>What a drag from one point to another marks, kept on the screen: 16:9, or any shape with <paramref name="free"/>.</summary>
    public static TileRect Drag(TileRect screen, int fromX, int fromY, int toX, int toY, bool free)
    {
        (fromX, toX) = (Math.Clamp(fromX, screen.X, screen.Right), Math.Clamp(toX, screen.X, screen.Right));
        (fromY, toY) = (Math.Clamp(fromY, screen.Y, screen.Bottom), Math.Clamp(toY, screen.Y, screen.Bottom));
        int w = Math.Abs(toX - fromX), h = Math.Abs(toY - fromY);
        bool left = toX < fromX, up = toY < fromY;
        if (!free)
        {
            // As large as the longer side asks for, and as there is room on that side.
            w = Math.Max(w, h * 16 / 9);
            w = Math.Min(w, left ? fromX - screen.X : screen.Right - fromX);
            w = Math.Min(w, (up ? fromY - screen.Y : screen.Bottom - fromY) * 16 / 9);
            h = w * 9 / 16;
        }
        return Even(new(left ? fromX - w : fromX, up ? fromY - h : fromY, w, h));
    }

    public static bool LargeEnough(TileRect r) => r.W >= Smallest && r.H >= Smallest / 2;

    /// <summary>Video needs an even number of pixels.</summary>
    private static TileRect Even(TileRect r) => r with { W = r.W & ~1, H = r.H & ~1 };

    /// <summary>The size of the picture in its window: every pixel when there is room for it, otherwise as large as fits.</summary>
    public static TileSize Fit(TileSize picture, TileSize room)
    {
        if (picture.W <= room.W && picture.H <= room.H) return picture;
        double by = Math.Min((double)room.W / picture.W, (double)room.H / picture.H);
        return new(Math.Max(1, (int)(picture.W * by)), Math.Max(1, (int)(picture.H * by)));
    }

    /// <summary>Four thin lines around the shared part: outside it, or just inside where the screen ends.</summary>
    public static TileRect[] Frame(TileRect r, TileRect screen, int thick)
    {
        int l = Math.Max(screen.X, r.X - thick), t = Math.Max(screen.Y, r.Y - thick), right = Math.Min(screen.Right, r.Right + thick), b = Math.Min(screen.Bottom, r.Bottom + thick);
        return new TileRect[] { new(l, t, right - l, thick), new(l, b - thick, right - l, thick), new(l, t, thick, b - t), new(right - thick, t, thick, b - t) };
    }
}
