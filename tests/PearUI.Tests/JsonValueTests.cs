using System.Globalization;
using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

public class JsonValueTests
{
    private const string Body = """{"data":{"items":[{"price":12.345678,"name":"  Blue\nbox "},{"price":7}],"a.b":true},"none":null}""";

    [Theory]
    [InlineData("data.items[1].price", "7")]
    [InlineData("$.data.items[0].name", "Blue box")]
    [InlineData("data['a.b']", "true")]
    [InlineData("data[\"items\"][1]['price']", "7")]
    [InlineData("data.items[2].price", null)]
    [InlineData("data.items", null)]
    [InlineData("data.nothing", null)]
    [InlineData("none", null)]
    [InlineData("data..items", null)]
    [InlineData("data.items[x]", null)]
    [InlineData("data.items[", null)]
    [InlineData("", null)]
    public void FindsTheValue(string path, string expected) => Assert.Equal(expected, JsonValue.Read(Body, path));

    [Fact]
    public void ShortensNumbersAndText()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { Assert.Equal("12.3457", JsonValue.Read(Body, "data.items[0].price")); }
        finally { CultureInfo.CurrentCulture = before; }
        Assert.Equal(new string('x', JsonValue.Longest) + "…", JsonValue.Read("\"" + new string('x', 500) + "\"", ""));
    }

    [Fact]
    public void TakesAnAnswerThatIsOnlyTheValue()
    {
        Assert.Equal("42", JsonValue.Read("42\n", ""));
        Assert.Equal("all good", JsonValue.Read("all good\n", ""));
        Assert.Null(JsonValue.Read("all good", "a"));
        Assert.Null(JsonValue.Read("", ""));
        Assert.Null(JsonValue.Read(null, ""));
    }

    [Theory]
    [InlineData("https://example.com/a?b=c", true)]
    [InlineData(" http://localhost:8080/x ", true)]
    [InlineData("file:///c:/x.json", false)]
    [InlineData("ftp://example.com", false)]
    [InlineData("https://user:word@example.com", false)]
    [InlineData("example.com", false)]
    [InlineData(null, false)]
    public void OnlyWebAddresses(string text, bool good) => Assert.Equal(good, JsonValue.Address(text) != null);
}
