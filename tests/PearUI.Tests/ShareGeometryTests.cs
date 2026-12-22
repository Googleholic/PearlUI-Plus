using PearUI.ShareRegion;
using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class ShareGeometryTests
{
    private static readonly TileRect Wide = new(1920, 0, 5120, 1440), Upright = new(0, -200, 1080, 1920);

    [Fact]
    public void The_ready_parts()
    {
        Assert.Equal(new TileRect(1920, 0, 2560, 1440), ShareGeometry.Part(Wide, 0));
        Assert.Equal(new TileRect(3200, 0, 2560, 1440), ShareGeometry.Part(Wide, 1));
        Assert.Equal(new TileRect(4480, 0, 2560, 1440), ShareGeometry.Part(Wide, 2));
        Assert.Equal(new TileRect(0, 1114, 1080, 606), ShareGeometry.Part(Upright, 2) with { Y = 1114 });
        Assert.True(ShareGeometry.Part(Upright, 2).Bottom <= Upright.Bottom);
    }

    [Theory]
    [InlineData(2000, 100, 3600, 200)]
    [InlineData(3600, 1000, 2000, 900)]
    [InlineData(7000, 1400, 9999, 9999)]
    [InlineData(1950, 1430, 7000, 1440)]
    public void A_box_keeps_its_shape_and_stays_on_the_screen(int x1, int y1, int x2, int y2)
    {
        var r = ShareGeometry.Drag(Wide, x1, y1, x2, y2, free: false);
        Assert.True(r.X >= Wide.X && r.Y >= Wide.Y && r.Right <= Wide.Right && r.Bottom <= Wide.Bottom, r.ToString());
        Assert.InRange(r.W - r.H * 16.0 / 9, -4, 4);
        Assert.Equal(0, r.W % 2 + r.H % 2);
    }

    [Fact]
    public void Any_shape_with_shift() => Assert.Equal(new TileRect(2000, 100, 500, 700), ShareGeometry.Drag(Wide, 2500, 800, 2000, 100, free: true));

    [Fact]
    public void A_click_is_no_box() => Assert.False(ShareGeometry.LargeEnough(ShareGeometry.Drag(Wide, 2500, 800, 2503, 801, free: false)));

    [Fact]
    public void The_window_is_never_larger_than_its_room()
    {
        Assert.Equal(new TileSize(1280, 720), ShareGeometry.Fit(new(1280, 720), new(1900, 1000)));
        Assert.Equal(new TileSize(1777, 1000), ShareGeometry.Fit(new(2560, 1440), new(1900, 1000)));
    }

    [Fact]
    public void The_frame_lies_outside_and_on_the_screen()
    {
        var r = new TileRect(3000, 0, 1600, 900);
        foreach (var line in ShareGeometry.Frame(r, Wide, 3))
        {
            Assert.True(line.X >= Wide.X && line.Y >= Wide.Y && line.Right <= Wide.Right && line.Bottom <= Wide.Bottom);
            Assert.True(line.Y == 0 || !line.Overlaps(r) || line.X < r.X || line.Right > r.Right);
        }
    }
}
