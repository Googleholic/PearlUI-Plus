using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class ForkVersionTests
{
    [Theory]
    [InlineData("v1.6.9", "1.6.9.0")]
    [InlineData("fork-v1.6.9.2", "1.6.9.2")]
    [InlineData("v2.1", "2.1.0.0")]
    public void A_tag_always_has_four_parts(string tag, string version) => Assert.Equal(version, ForkVersion.Parse(tag).ToString());

    [Fact]
    public void A_tag_without_a_number_is_nothing() => Assert.Null(ForkVersion.Parse("latest"));

    [Theory]
    [InlineData("fork-v1.6.9.1", "fork-v1.6.9.2")]
    [InlineData("fork-v1.6.9.2", "fork-v1.6.9.10")]
    [InlineData("fork-v1.6.9.10", "fork-v1.7.0.1")]
    [InlineData("v1.6.9", "v1.6.10")]
    public void The_later_release_is_newer(string older, string newer) => Assert.True(ForkVersion.Parse(older) < ForkVersion.Parse(newer));

    [Fact]
    public void The_same_release_is_not_newer() => Assert.False(ForkVersion.Parse("v1.6.9") > ForkVersion.Full(new Version(1, 6, 9)));

    [Theory]
    [InlineData("v1.6.9", "1.6.9")]
    [InlineData("fork-v1.6.9.2", "1.6.9.2")]
    public void It_shows_only_the_parts_that_say_something(string tag, string text) => Assert.Equal(text, ForkVersion.Text(ForkVersion.Parse(tag)));
}
