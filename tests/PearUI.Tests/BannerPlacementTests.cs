using PearUI.MenuBar;
using Xunit;
using Box = PearUI.MenuBar.BannerPlacement.Box;

namespace PearUI.Tests;

public class BannerPlacementTests
{
    private static readonly Box Area = new(0, 40, 1920, 1080);
    private static (int Right, int Top) Place(params Box[] popups) => BannerPlacement.Place(Area, 330, 100, 12, 8, popups);

    [Fact] public void RightEdgeWhenNothingIsOpen() => Assert.Equal((1908, 48), Place());
    [Fact] public void StaysForAPopupElsewhere() => Assert.Equal((1908, 48), Place(new Box(10, 40, 300, 600), new Box(2000, 40, 2400, 600)));
    [Fact] public void GoesBesideAPopupInTheCorner() => Assert.Equal((1560 - 8, 48), Place(new Box(1560, 44, 1910, 700)));
    [Fact] public void GoesPastASecondPopup() => Assert.Equal((1192, 48), Place(new Box(1560, 44, 1910, 700), new Box(1200, 44, 1550, 300)));
    [Fact] public void GoesBelowWhenThereIsNoRoomBeside() => Assert.Equal((1908, 308), Place(new Box(200, 44, 1910, 300)));
    [Fact] public void GivesUpWhenThereIsNoRoomAtAll() => Assert.Equal((1908, 48), Place(new Box(100, 44, 1910, 1070)));
}
