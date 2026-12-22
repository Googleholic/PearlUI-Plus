using PearUI.Shell;
using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class SnapCycleTests
{
    private static readonly TileRect Wide = new(0, 30, 5120, 1410), Tall = new(5120, -200, 1080, 1881);
    private static readonly TileSize Any = default;

    private static TileRect First(string id, TileRect area) => SnapCycle.Rect(SnapCycle.All[id][0], area);

    [Fact]
    public void Columns_on_a_wide_screen_and_rows_on_an_upright_one()
    {
        Assert.Equal(new TileRect(1280, 30, 2560, 1410), First("win-middle", Wide));
        Assert.Equal(new TileRect(3840, 30, 1280, 1410), First("win-quarter-4", Wide));
        Assert.Equal(new TileRect(5120, -200, 1080, 627), First("win-third-1", Tall));
        Assert.Equal(1681, First("win-third-3", Tall).Bottom);
    }

    [Theory]
    [InlineData("win-third-1", "win-third-2", "win-third-3")]
    [InlineData("win-third-1", "win-twothirds-2")]
    [InlineData("win-twothirds-1", "win-third-3")]
    [InlineData("win-quarter-1", "win-quarter-2", "win-quarter-3", "win-quarter-4")]
    public void Parts_meet_and_fill_any_width(params string[] ids)
    {
        for (int w = 1500; w < 1512; w++)
        {
            var area = new TileRect(-7, 3, w, 1000);
            int at = area.X;
            foreach (string id in ids)
            {
                var r = First(id, area);
                Assert.Equal(at, r.X);
                at = r.Right;
            }
            Assert.Equal(area.Right, at);
        }
    }

    [Fact]
    public void Every_size_of_every_action_is_on_the_screen_and_different()
    {
        foreach (var (id, sizes) in SnapCycle.All)
        {
            Assert.StartsWith("win-", id);
            Assert.Equal(sizes.Length, sizes.Distinct().Count());
            Assert.All(sizes, p => Assert.True(p.From >= 0 && p.To <= 12 && p.From < p.To));
        }
    }

    [Fact]
    public void Again_goes_through_the_sizes_and_round()
    {
        foreach (var sizes in SnapCycle.All.Values)
        {
            var now = new TileRect(100, 100, 700, 500);
            int last = -1;
            foreach (int expected in new[] { 0, 1, 2, 0 })
            {
                last = SnapCycle.Next(sizes, Wide, Any, now, last);
                Assert.Equal(expected, last);
                now = SnapCycle.Rect(sizes[last], Wide);
            }
        }
    }

    [Fact]
    public void Starts_again_when_the_window_was_moved()
    {
        var sizes = SnapCycle.All["win-third-1"];
        Assert.Equal(0, SnapCycle.Next(sizes, Wide, Any, new(400, 200, 900, 700), 1));
    }

    [Fact]
    public void Another_action_starts_with_the_size_in_its_name()
    {
        // Half the screen was put there by "left half", so the left third is a third, and not the size after a half.
        var sizes = SnapCycle.All["win-third-1"];
        Assert.Equal(0, SnapCycle.Next(sizes, Wide, Any, SnapCycle.Rect(sizes[1], Wide), -1));
    }

    [Fact]
    public void Already_at_the_first_size_goes_on_to_the_second() =>
        Assert.Equal(1, SnapCycle.Next(SnapCycle.All["win-middle"], Wide, Any, First("win-middle", Wide), -1));

    [Fact]
    public void A_window_that_only_takes_whole_lines_still_counts_as_there()
    {
        var sizes = SnapCycle.All["win-third-2"];
        var r = SnapCycle.Rect(sizes[0], Wide);
        Assert.Equal(1, SnapCycle.Next(sizes, Wide, Any, r with { W = r.W - 9, H = r.H - 15 }, 0));
    }

    [Fact]
    public void Too_big_for_its_part_keeps_to_its_edge()
    {
        var area = new TileRect(100, 0, 1200, 800);
        var min = new TileSize(500, 300);
        Assert.Equal(new TileRect(100, 0, 500, 800), SnapCycle.Fit(First("win-third-1", area), min, area));
        Assert.Equal(new TileRect(450, 0, 500, 800), SnapCycle.Fit(First("win-third-2", area), min, area));
        Assert.Equal(new TileRect(800, 0, 500, 800), SnapCycle.Fit(First("win-third-3", area), min, area));
        Assert.Equal(new TileRect(100, 0, 1500, 800), SnapCycle.Fit(First("win-third-3", area), new(1500, 300), area));
    }

    [Fact]
    public void A_window_that_fits_goes_where_it_was_asked_to_even_partly_off_the_screen()
    {
        var want = new TileRect(-300, 20, 600, 400);
        Assert.Equal(want, SnapCycle.Fit(want, new(200, 100), new(0, 0, 1200, 800)));
    }

    [Fact]
    public void Sizes_that_change_nothing_are_passed_over()
    {
        var area = new TileRect(0, 0, 1200, 800);
        var sizes = SnapCycle.All["win-third-1"];   // 400, 600, 800 wide
        var min = new TileSize(620, 100);
        var now = SnapCycle.Fit(SnapCycle.Rect(sizes[0], area), min, area);
        Assert.Equal(2, SnapCycle.Next(sizes, area, min, now, 0));
        Assert.InRange(SnapCycle.Next(sizes, area, new(1200, 100), new(0, 0, 1200, 800), 0), 0, 2);   // none of them: it still ends
    }
}
