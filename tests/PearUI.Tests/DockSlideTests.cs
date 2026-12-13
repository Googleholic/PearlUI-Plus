using System.Drawing;
using PearUI.Dock;
using Xunit;

namespace PearUI.Tests;

public class DockSlideTests
{
    [Theory]
    [InlineData(0, 90, DockSlide.OutMs)]
    [InlineData(90, 0, DockSlide.InMs)]
    [InlineData(40, 0, DockSlide.InMs)]   // turned round half-way
    public void StartsWhereItIsAndEndsWhereItGoesWithoutTurningBack(double from, double to, double ms)
    {
        Assert.Equal(from, DockSlide.At(from, to, 0, out bool done), 6);
        Assert.False(done);
        double last = from;
        for (double t = 1; t < ms; t++)
        {
            double at = DockSlide.At(from, to, t, out done);
            Assert.False(done);
            Assert.True(to > from ? at >= last : at <= last);
            last = at;
        }
        Assert.Equal(to, DockSlide.At(from, to, ms, out done));
        Assert.True(done);
        Assert.Equal(to, DockSlide.At(from, to, ms + 5000, out _));   // a very late step
    }

    private static readonly Rectangle Wide = new(0, 0, 5120, 1440), Tall = new(-2160, -2412, 2160, 3840);

    [Fact]
    public void ADisplayBesideOrAboveIsNotBelow()
    {
        Assert.False(DockSlide.ScreenBelow(Wide, [Wide, Tall]));
        Assert.False(DockSlide.ScreenBelow(Tall, [Wide, Tall]));   // reaches lower, but stands beside it
        Assert.False(DockSlide.ScreenBelow(Wide, [Wide, new(0, -1080, 1920, 1080)]));
    }

    [Fact]
    public void ADisplayUnderAnyPartIsBelow()
    {
        var laptop = new Rectangle(4000, 1440, 1920, 1080);
        Assert.True(DockSlide.ScreenBelow(Wide, [Wide, laptop]));
        Assert.False(DockSlide.ScreenBelow(laptop, [Wide, laptop]));
    }
}
