using PearUI.Screenshots;
using Xunit;

namespace PearUI.Tests;

public class ShotAreaTests
{
    private static readonly Area Part = new(100, 200, 300, 150);
    private static readonly Area Screen = new(0, 0, 1920, 1080);

    [Fact]
    public void Each_monitor_has_its_own_area()
    {
        var areas = new ShotAreas();
        areas.Remember("A", Part, 1920, 1080);
        areas.Remember("B", new Area(0, 0, 50, 50), 2560, 1440);
        Assert.Equal(Part, areas.On("A", 1920, 1080));
        Assert.Equal(("A", Part), areas.Pick(new[] { ("A", 1920.0, 1080.0), ("B", 2560.0, 1440.0) }));
        Assert.Equal("B", areas.Pick(new[] { ("C", 800.0, 600.0), ("A", 1920.0, 1080.0), ("B", 2560.0, 1440.0) }).Value.Monitor);   // the one used last
    }

    [Fact]
    public void An_area_does_not_outlive_the_size_of_its_monitor()
    {
        var areas = new ShotAreas();
        Assert.Null(areas.Pick(new[] { ("A", 1920.0, 1080.0) }));
        areas.Remember("A", Part, 1920, 1080);
        Assert.Null(areas.On("A", 1080, 1920));
        Assert.Null(areas.Pick(new[] { ("A", 1280.0, 720.0) }));
        Assert.Null(areas.Pick(new[] { ("B", 1920.0, 1080.0) }));   // its monitor is gone
    }

    [Fact]
    public void The_whole_screen_does_not_replace_the_last_area()
    {
        var areas = new ShotAreas();
        areas.Remember("A", Part, 1920, 1080);
        areas.Remember("A", Screen, 1920, 1080);
        Assert.Equal(Part, areas.On("A", 1920, 1080));
    }

    [Fact]
    public void A_pin_starts_in_its_own_size_when_there_is_room()
    {
        Assert.Equal(new Area(860, 490, 200, 100), ShotPinMath.Start(200, 100, Screen, 0));
        var big = ShotPinMath.Start(3840, 2160, Screen, 0);
        Assert.Equal((1152, 648), (big.W, big.H));
        var next = ShotPinMath.Start(200, 100, Screen, 1);
        Assert.Equal((888, 518), (next.X, next.Y));
    }

    [Fact]
    public void Resizing_keeps_the_shape_and_what_is_under_the_pointer()
    {
        var now = new Area(100, 100, 400, 200);
        var larger = ShotPinMath.Resize(now, new Dot(300, 150), 1.5, 400, 200, 4000);
        Assert.Equal(new Area(0, 75, 600, 300), larger);
        Assert.Equal(new Area(100, 100, 600, 300), ShotPinMath.Resize(now, new Dot(100, 100), 1.5, 400, 200, 4000));
    }

    [Fact]
    public void Resizing_stops_at_its_own_size_and_at_the_ends()
    {
        var small = new Area(0, 0, 380, 190);
        Assert.Equal(400, ShotPinMath.Resize(small, new Dot(0, 0), 1.1, 400, 200, 4000).W);
        var least = ShotPinMath.Resize(small, new Dot(0, 0), 0.01, 400, 200, 4000);
        Assert.Equal((120, 60), (least.W, least.H));
        Assert.Equal(1000, ShotPinMath.Resize(small with { W = 800, H = 400 }, new Dot(0, 0), 9, 400, 200, 1000).W);
        // One that is tiny itself never gets smaller than it is.
        Assert.Equal(20, ShotPinMath.Resize(new Area(0, 0, 20, 10), new Dot(0, 0), 0.5, 20, 10, 1000).W);
    }

    [Fact]
    public void A_pin_on_a_monitor_that_is_gone_comes_back()
    {
        var pin = new Area(2500, 300, 400, 200);
        Assert.Equal(new Area(1520, 300, 400, 200), ShotPinMath.Reachable(pin, new[] { Screen }));
        Assert.Equal(pin, ShotPinMath.Reachable(pin, new[] { Screen, new Area(1920, 0, 1920, 1080) }));
        var edge = new Area(1800, 300, 400, 200);
        Assert.Equal(edge, ShotPinMath.Reachable(edge, new[] { Screen }));   // enough of it is left to take hold of
    }

    [Fact]
    public void Pins_are_limited_in_number_and_memory()
    {
        Assert.True(ShotPinMath.Fits(0, 0, 200_000_000));
        Assert.True(ShotPinMath.Fits(7, 8_000_000, 8_000_000));
        Assert.False(ShotPinMath.Fits(8, 0, 1));
        Assert.False(ShotPinMath.Fits(1, 60_000_000, 8_000_000));
    }
}
