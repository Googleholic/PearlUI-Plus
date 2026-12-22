using PearUI.Widgets;
using Xunit;

namespace PearUI.Tests;

public class ServerCommandTests
{
    [Theory]
    [InlineData("Uptime", "uptime", true)]
    [InlineData("", "uptime", false)]
    [InlineData("Uptime", " ", false)]
    [InlineData("Two lines", "a\nb", false)]
    public void NeedsANameAndOneLine(string name, string line, bool usable) => Assert.Equal(usable, ServerCommand.Usable(new() { Name = name, Line = line }));

    [Fact] public void NothingIsNotUsable() => Assert.False(ServerCommand.Usable(null));

    [Theory]
    [InlineData("\u001b[1;32mok\u001b[0m\r\nnext\n\n", "ok\nnext")]
    [InlineData("a\n10%\r50%\r100%\nb", "a\n100%\nb")]
    [InlineData("\u001b]0;title\u0007text\u0000\u0008", "text")]
    [InlineData(null, "")]
    public void ShowsPlainText(string said, string shown) => Assert.Equal(shown, ServerCommand.Clean(said));

    [Fact]
    public void KeepsTheEndOfSomethingLong()
    {
        string text = ServerCommand.Clean(new string('a', 200_000) + "end");
        Assert.EndsWith("end", text);
        Assert.True(text.Length < 70_000);
    }
}
