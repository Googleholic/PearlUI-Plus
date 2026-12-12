using System.IO;
using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public sealed class TileOriginsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pearui-tiles").FullName;
    private string Json => Path.Combine(_folder, "tiling.json");
    public void Dispose() => Directory.Delete(_folder, true);

    private static readonly WindowMark Brave = new(40, 1234, "Chrome_WidgetWin_1");
    private static TileOrigin Origin(long id, WindowMark mark) => new(id, mark, new(10, -20, 900, 700), true, new("wide", new(0, 0, 5120, 1440), new(0, 32, 5120, 1330), 1.5));

    [Fact]
    public void Reading_gives_back_what_was_written_and_keeps_the_file()
    {
        var list = new[] { Origin(1, Brave), Origin(2, Brave with { Process = 41 }) };
        new TileOrigins(Json).Write(list, 1);
        for (int i = 0; i < 2; i++) Assert.Equal(list, new TileOrigins(Json).Read(id => Brave with { Process = (uint)(39 + id) }));
        Assert.Equal(new[] { Json }, Directory.GetFiles(_folder));      // nothing half-written left
    }

    [Fact]
    public void Another_window_with_the_same_handle_is_not_trusted()
    {
        var o = new TileOrigins(Json);
        o.Write(new[] { Origin(1, Brave) }, 1);
        Assert.Single(o.Read(_ => Brave));
        Assert.Empty(o.Read(_ => default));                               // closed
        Assert.Empty(o.Read(_ => Brave with { Process = 41 }));
        Assert.Empty(o.Read(_ => Brave with { Started = 1235 }));         // the process number was used again
        Assert.Empty(o.Read(_ => Brave with { Class = "Notepad" }));
    }

    [Fact]
    public void An_overtaken_write_changes_nothing_and_an_empty_list_empties_the_file()
    {
        var o = new TileOrigins(Json);
        o.Write(Array.Empty<TileOrigin>(), 1);
        Assert.False(File.Exists(Json));
        o.Write(new[] { Origin(1, Brave), Origin(2, Brave) }, 3);
        o.Write(new[] { Origin(1, Brave) }, 2);
        Assert.Equal(2, o.Read(_ => Brave).Count);
        o.Write(Array.Empty<TileOrigin>(), 4);
        Assert.Empty(o.Read(_ => Brave));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[{\"Window\":1,")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"Window\":1,\"Process\":40,\"Frame\":{\"X\":1,\"Y\":2,\"W\":300,\"H\":400},\"Maximized\":false,\"Screen\":{\"Id\":\"a\"}}]")]      // as the first version wrote it
    public void A_file_that_says_nothing_useful(string text)
    {
        File.WriteAllText(Json, text);
        Assert.Empty(new TileOrigins(Json).Read(_ => Brave));
    }
}

public class TileSpotsTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), New = Guid.NewGuid();
    private readonly Dictionary<string, string> _on = new() { [TileSpots.Key(A, "x|y")] = "Main", [TileSpots.Key(B, "x|y")] = "Dwindle" }, _waiting = new();
    private List<TileSpot> _closed;
    private List<(TileSpot, TileStyle)> _opened;

    private bool Tidy(Guid[] desktops, params (string, Guid)[] workspaces) =>
        TileSpots.Tidy(_on, _waiting, desktops, desktops.FirstOrDefault(), workspaces, out _closed, out _opened);

    [Fact]
    public void Nothing_changes_while_Windows_does_not_say_or_all_are_there()
    {
        Assert.False(Tidy(Array.Empty<Guid>()));
        Assert.False(Tidy(new[] { B, A, New }));
        Assert.Equal(2, _on.Count);
    }

    [Fact]
    public void A_closed_desktop_goes()
    {
        Assert.True(Tidy(new[] { A }));
        Assert.Equal(TileSpots.Key(A, "x|y"), Assert.Single(_on).Key);
        Assert.Equal(new TileSpot(B, "x|y"), Assert.Single(_closed));
        Assert.Empty(_waiting);
    }

    [Fact]
    public void A_workspace_gets_it_back_on_its_new_desktop()
    {
        Assert.True(Tidy(new[] { A }, ("work", B)));
        Assert.Single(_on);
        Assert.Single(_waiting);
        Assert.False(Tidy(new[] { A }, ("work", B)));
        Assert.True(Tidy(new[] { A, New }, ("work", New)));
        Assert.Equal((new TileSpot(New, "x|y"), TileStyle.Dwindle), Assert.Single(_opened));
        Assert.Equal("Dwindle", _on[TileSpots.Key(New, "x|y")]);
        Assert.Empty(_waiting);
    }

    [Fact]
    public void A_deleted_workspace_waits_for_nothing()
    {
        Tidy(new[] { A }, ("work", B));
        Assert.True(Tidy(new[] { A }));
        Assert.Empty(_waiting);
        Assert.Empty(_opened);
    }

    [Fact]
    public void Entries_that_can_never_be_switched_off_go()
    {
        _on["nonsense"] = "Main";
        _on[TileSpots.Key(Guid.Empty, "x")] = "Main";
        Assert.False(TileSpots.Tidy(new() { [TileSpots.Key(Guid.Empty, "x")] = "Main" }, _waiting, new[] { A, B }, Guid.Empty, Array.Empty<(string, Guid)>(), out _, out _));
        Assert.True(Tidy(new[] { A, B }));
        Assert.Equal(2, _on.Count);
    }
}
