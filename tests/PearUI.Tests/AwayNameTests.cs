using PearUI.Automation.Away;
using PearUI.Shell;
using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class AwayNameTests
{
    private static string Installed(string key) => key switch { "Vendor.Office.MAIL.EXE.15" => "Mail (classic)", "com.example.tool" => "Example Tool", _ => null };
    private static string Registered(string key) => key switch { "Windows.SystemToast.Safety" => "Safety and Upkeep", "com.example.tool" => "Another Name", "blank" => " ", _ => null };
    private static string Name(string key, string given) => AwayLogic.NameOf(key, given, Installed, Registered);

    [Theory]
    [InlineData("Vendor.Office.MAIL.EXE.15", "15", "Mail (classic)")]   // listed before the installed apps were read
    [InlineData("com.example.tool", "tool", "Example Tool")]            // the installed app comes first
    [InlineData("Windows.SystemToast.Safety", "Safety", "Safety and Upkeep")]
    [InlineData("com.example.gone", "Gone App", "Gone App")]            // no longer installed: as it was saved
    [InlineData("com.example.gone", null, "gone")]
    [InlineData("Family_abc!App.Main", "", "Main")]
    [InlineData("blank", null, "blank")]
    [InlineData("ends.", null, "ends.")]
    public void The_name_of_an_app(string key, string given, string name) => Assert.Equal(name, Name(key, given));

    [Fact]
    public void The_list_has_each_app_once_sorted_by_its_name()
    {
        var saved = new AwayApp { Key = "com.example.tool", Name = "tool" };
        var list = AwayLogic.Listed(new[] { new() { Key = "Windows.SystemToast.Safety", Name = "a" }, saved, null, new() { Key = "" }, new() { Key = "Vendor.Office.MAIL.EXE.15", Name = "15" }, new() { Key = saved.Key, Name = "tool" } }, Name);
        Assert.Equal(new[] { "Example Tool", "Mail (classic)", "Safety and Upkeep" }, list.Select(a => a.Name));
        Assert.Equal("tool", saved.Name);   // the saved one is only read
    }

    [Fact]
    public void A_dialog_opens_in_the_middle_of_its_window_and_on_the_display()
    {
        var room = new TileRect(0, 30, 2560, 1370);
        Assert.Equal(new TileRect(830, 450, 340, 180), DialogSpot.Centre(new(500, 240, 1000, 600), new(340, 180), room));
        Assert.Equal(new TileRect(0, 1220, 340, 180), DialogSpot.Centre(new(-800, 1200, 1000, 600), new(340, 180), room));
        Assert.Equal(30, DialogSpot.Centre(new(500, 240, 1000, 600), new(340, 2000), room).Y);   // too tall: its title stays in sight
    }
}
