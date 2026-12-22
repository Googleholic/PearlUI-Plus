using PearUI.Widgets;
using Xunit;
using Box = PearUI.Widgets.WidgetCover.Box;

namespace PearUI.Tests;

public class WidgetCoverTests
{
    private static readonly Box Widget = new(100, 100, 300, 300);

    [Fact]
    public void Nothing_above_it() => Assert.False(WidgetCover.Hidden(Widget, []));

    [Fact]
    public void One_window_over_all_of_it() => Assert.True(WidgetCover.Hidden(Widget, [new(0, 0, 1920, 1080)]));

    [Fact]
    public void Exactly_its_size() => Assert.True(WidgetCover.Hidden(Widget, [Widget]));

    [Fact]
    public void A_corner_still_shows() => Assert.False(WidgetCover.Hidden(Widget, [new(101, 0, 1920, 1080)]));

    [Fact]
    public void Two_windows_side_by_side_hide_it() => Assert.True(WidgetCover.Hidden(Widget, [new(0, 0, 200, 1080), new(200, 0, 1920, 1080)]));

    [Fact]
    public void A_gap_between_two_windows_shows_it() => Assert.False(WidgetCover.Hidden(Widget, [new(0, 0, 199, 1080), new(200, 0, 1920, 1080)]));

    [Fact]
    public void A_window_in_its_middle_leaves_a_frame() => Assert.False(WidgetCover.Hidden(Widget, [new(150, 150, 250, 250)]));

    [Fact]
    public void Four_overlapping_windows() =>
        Assert.True(WidgetCover.Hidden(Widget, [new(90, 90, 210, 210), new(190, 90, 310, 210), new(90, 190, 210, 310), new(190, 190, 310, 310)]));

    [Fact]
    public void A_window_on_another_display() => Assert.False(WidgetCover.Hidden(Widget, [new(1920, 0, 3840, 1080)]));
}
