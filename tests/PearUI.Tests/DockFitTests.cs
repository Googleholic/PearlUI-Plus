using Xunit;
using PearUI.Dock;

namespace PearUI.Tests;

public class DockFitTests
{
    private const double Pad = 6;

    [Fact]
    public void EnoughRoom_KeepsTheWantedSize() => Assert.Equal(48, DockFit.IconSize(48, 80, 15, 2, Pad, 5120));

    [Fact]
    public void NarrowMonitor_ShrinksUntilTheMagnifiedRowFits()
    {
        double size = DockFit.IconSize(48, 80, 30, 2, Pad, 1080);
        Assert.InRange(size, DockFit.Smallest, 47);
        double row = 2 * Pad + 30 * size + 2 + 31 * DockFit.Gap(size) + 3.2 * (80 * size / 48 - size);
        Assert.True(row <= 1080 - 16, $"{row} wide at {size}");
    }

    [Fact]
    public void FarTooMany_StopsAtTheSmallestSize() => Assert.Equal(DockFit.Smallest, DockFit.IconSize(48, 80, 500, 2, Pad, 1080));

    [Fact]
    public void NoMagnification_NeedsLessRoom() =>
        Assert.True(DockFit.IconSize(48, 48, 22, 2, Pad, 1080) >= DockFit.IconSize(48, 80, 22, 2, Pad, 1080));

    [Fact]
    public void NoIcons_IsFine() => Assert.Equal(64, DockFit.IconSize(64, 100, 0, 0, Pad, 800));
}
