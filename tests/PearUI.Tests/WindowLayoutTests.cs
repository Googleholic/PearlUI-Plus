using System.Text.Json;
using PearUI.Layouts;
using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class WindowLayoutTests
{
    private static readonly TileRect Main = new(0, 0, 1920, 1040), Wide = new(1920, 0, 3440, 1400);

    private static LaidWindow Window(string screen, TileRect area, TileRect place) => new() { App = "a", Screen = screen, Area = LaidRect.Of(area), Place = LaidRect.Of(place) };

    [Fact]
    public void The_same_title_comes_first_then_the_order()
    {
        var saved = new[] { ("editor", "One"), ("editor", "Two"), ("mail", "Inbox"), ("music", "Song") };
        var open = new[] { ("EDITOR", "Three"), ("editor", "One"), ("mail", "Inbox (3)") };
        Assert.Equal(new[] { 1, 0, 2, -1 }, LayoutLogic.Match(saved, open));
    }

    [Fact]
    public void No_window_is_used_twice()
    {
        var saved = new[] { ("editor", "One"), ("editor", "One") };
        Assert.Equal(new[] { 0, -1 }, LayoutLogic.Match(saved, new[] { ("editor", "One") }));
        Assert.Equal(new[] { 0, 1 }, LayoutLogic.Match(saved, new[] { ("editor", "One"), ("editor", "One") }));
    }

    [Fact]
    public void On_its_own_screen_it_goes_where_it_was()
    {
        var place = new TileRect(2000, 100, 800, 600);
        Assert.Equal(place, LayoutLogic.Place(Window("wide", Wide, place), new[] { ("main", Main), ("wide", Wide) }));
    }

    [Fact]
    public void A_screen_that_moved_or_changed_takes_its_windows_along()
    {
        var place = new TileRect(1920, 0, 1720, 1400);   // its left half
        var left = Wide with { X = -3440 };
        Assert.Equal(new TileRect(-3440, 0, 1720, 1400), LayoutLogic.Place(Window("wide", Wide, place), new[] { ("main", Main), ("wide", left) }));
    }

    [Fact]
    public void Without_its_screen_it_goes_to_the_same_part_of_the_main_one()
    {
        var place = new TileRect(1920 + 1720, 0, 1720, 1400);   // the right half
        Assert.Equal(new TileRect(960, 0, 960, 1040), LayoutLogic.Place(Window("wide", Wide, place), new[] { ("main", Main) }));
    }

    [Fact]
    public void Names_do_not_repeat()
    {
        Assert.Equal("Work", LayoutLogic.FreeName("Work", Array.Empty<string>()));
        Assert.Equal("Work 3", LayoutLogic.FreeName("Work", new[] { "work", "Work 2" }));
    }

    [Fact]
    public void The_settings_file_keeps_it_all()
    {
        var place = new TileRect(-5, 6, 700, 800);
        var layout = new WindowLayout { Name = "Work", StartMissing = true, Windows = { Window("wide", Wide, place) } };
        var back = JsonSerializer.Deserialize<WindowLayout>(JsonSerializer.Serialize(layout));
        Assert.True(back.StartMissing);
        Assert.Equal(place, back.Windows[0].Place.Tile);
        Assert.Equal(Wide, back.Windows[0].Area.Tile);
    }
}
