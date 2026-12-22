using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

public class PasteOrderTests
{
    [Fact]
    public void GoesThroughThemInTheOrderTheyWereChosen()
    {
        var order = new PasteOrder<string>();
        order.Toggle("b"); order.Toggle("x"); order.Toggle("a"); order.Toggle("x");
        Assert.Equal(2, order.Count);
        Assert.Equal((1, 2, 0), (order.PlaceOf("b"), order.PlaceOf("a"), order.PlaceOf("x")));
        Assert.Equal(("b", 1), (order.Current, order.Number));
        Assert.True(order.Next());
        Assert.Equal(("a", 2), (order.Current, order.Number));
        Assert.False(order.Next());
        Assert.Null(order.Current);
    }

    [Fact] public void JoinsOnLinesOfTheirOwn() => Assert.Equal("one" + Environment.NewLine + "two\n three", PasteOrder<string>.Join(new[] { "one\r\n", "", "two\n three" }));
}
