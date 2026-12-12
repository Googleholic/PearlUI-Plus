using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class TileRulesTests
{
    private static readonly string[] Floating = { "Spotify.exe", "obs64" };
    private static bool Tiles(TileFacts f) => TileRules.CanTile(f, Floating);

    [Fact]
    public void An_ordinary_window_tiles() => Assert.True(Tiles(new() { Class = "Chrome_WidgetWin_1", Exe = @"C:\Apps\brave.exe" }));

    [Fact]
    public void Everything_else_floats()
    {
        var plain = new TileFacts();
        Assert.True(Tiles(plain));
        Assert.All(new[]
        {
            plain with { Own = true }, plain with { Owned = true }, plain with { Titled = false }, plain with { Resizable = false },
            plain with { ToolWindow = true }, plain with { NoActivate = true }, plain with { Topmost = true }, plain with { DialogFrame = true },
            plain with { Game = true }, plain with { Elevated = true }, plain with { Class = "#32770" }, plain with { Class = "OperationStatusWindow" },
            plain with { Exe = @"C:\Users\x\AppData\Roaming\Spotify\spotify.exe" }, plain with { Exe = "OBS64.EXE" },
        }, f => Assert.False(Tiles(f)));
    }

    [Theory]
    [InlineData("obs64", "obs64.exe", true)]
    [InlineData("\"C:\\a b\\App.exe\"", "app.exe", true)]
    [InlineData("obs", "obs64.exe", false)]
    [InlineData("", "", false)]
    [InlineData(null, "x.exe", false)]
    public void Names_of_programs(string entry, string exe, bool same) => Assert.Equal(same, TileRules.SameApp(entry, exe));

    [Fact]
    public void Small_depends_on_the_scale()
    {
        Assert.False(TileRules.IsSmall(new(0, 0, 400, 300), 1));
        Assert.True(TileRules.IsSmall(new(0, 0, 400, 300), 1.5));
    }
}
