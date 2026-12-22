using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

/// <summary>Rules that must never quietly change: which monitors are spoken to, and what a Wi-Fi network may make PearUI open.</summary>
public class SafetyRulesTests
{
    [Fact]
    public void The_Odyssey_G91SD_is_never_spoken_to()
    {
        Assert.False(MonitorRule.MayUseCable(new[] { "SAM7797" }));
        Assert.False(MonitorRule.MayUseCable(new[] { "sam7797" }));
        Assert.False(MonitorRule.MayUseCable(new[] { "DEL1234", "SAM7797" }));   // mirrored: a command goes to both
    }

    [Fact]
    public void A_monitor_that_cannot_be_named_is_left_alone()
    {
        Assert.False(MonitorRule.MayUseCable(null));
        Assert.False(MonitorRule.MayUseCable(Array.Empty<string>()));
        Assert.False(MonitorRule.MayUseCable(new string[] { null }));
        Assert.False(MonitorRule.MayUseCable(new[] { "DEL1234", "" }));
    }

    [Fact]
    public void Other_monitors_are_spoken_to() => Assert.True(MonitorRule.MayUseCable(new[] { "DEL1234" }));

    [Theory]
    [InlineData(@"MONITOR\SAM7797\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001", "SAM7797")]
    [InlineData("MONITOR", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_model_is_read_from_the_device_id(string id, string model) => Assert.Equal(model, MonitorRule.IdOf(id));

    private const string Asked = "http://www.msftconnecttest.com/redirect";

    [Theory]
    [InlineData("https://login.example.com/hotel?x=1", "https://login.example.com/hotel?x=1")]
    [InlineData("http://10.0.0.1/", "http://10.0.0.1/")]
    [InlineData("/signin", "http://www.msftconnecttest.com/signin")]
    [InlineData("file:///C:/Windows/System32/calc.exe", Asked)]
    [InlineData(@"\\server\share\run.exe", Asked)]
    [InlineData("ms-settings:privacy", Asked)]
    [InlineData("javascript:alert(1)", Asked)]
    public void Only_a_web_page_is_opened(string answer, string opened) =>
        Assert.Equal(opened, PortalPage.From(new Uri(answer, UriKind.RelativeOrAbsolute), Asked));

    [Fact]
    public void No_answer_opens_the_address_that_was_asked() => Assert.Equal(Asked, PortalPage.From(null, Asked));
}
