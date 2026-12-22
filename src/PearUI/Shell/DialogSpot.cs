using PearUI.Tiling;

namespace PearUI.Shell;

/// <summary>Where a small dialog goes. In pixels, plain C# so the tests can link it.</summary>
internal static class DialogSpot
{
    /// <summary>In the middle of <paramref name="over"/> (a window, or the display itself), moved as little as needed to stay inside <paramref name="room"/>.</summary>
    public static TileRect Centre(TileRect over, TileSize size, TileRect room) =>
        Inside(new(over.X + (over.W - size.W) / 2, over.Y + (over.H - size.H) / 2, size.W, size.H), room);

    /// <summary>The top left corner wins when it is larger than the room.</summary>
    public static TileRect Inside(TileRect r, TileRect room) => r with
    {
        X = Math.Max(room.X, Math.Min(r.X, room.Right - r.W)),
        Y = Math.Max(room.Y, Math.Min(r.Y, room.Bottom - r.H)),
    };
}
