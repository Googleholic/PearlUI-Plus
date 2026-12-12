using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class BadgeTextTests
{
    [Theory]
    [InlineData("(3) WhatsApp", 3)]
    [InlineData("(120) Inbox", 120)]
    [InlineData("[7] Slack", 7)]
    [InlineData("(9+) Discord", 9)]
    [InlineData("WhatsApp", 0)]
    [InlineData("Report (3)", 0)]
    [InlineData("(draft) Letter", 0)]
    [InlineData("(3)", 0)]
    [InlineData(null, 0)]
    public void Reads_the_number_in_front_of_a_title(string title, int expected) => Assert.Equal(expected, BadgeText.FromTitle(title, @"C:\Apps\Chat.exe"));

    [Fact]
    public void A_browser_tab_is_not_the_browser() => Assert.Equal(0, BadgeText.FromTitle("(3) YouTube", @"C:\Program Files\Brave\brave.exe"));

    [Theory]
    [InlineData("<badge value='3'/>", "3")]
    [InlineData("<badge value=\"150\"/>", "99+")]
    [InlineData("<badge value='0'/>", null)]
    [InlineData("<badge value='none'/>", null)]
    [InlineData("<badge value='busy'/>", null)]
    [InlineData("<badge value='newMessage'/>", "")]
    [InlineData("not xml", null)]
    public void Reads_what_an_app_gave_Windows(string xml, string expected) => Assert.Equal(expected, BadgeText.FromXml(xml));
}
