using PearUI.Widgets;
using Xunit;

namespace PearUI.Tests;

public class DuetLinksTests
{
    [Theory]
    [InlineData("https://claude.ai/duet", true)]
    [InlineData("https://claude.ai/login?returnTo=%2Fduet", true)]
    [InlineData("https://accounts.google.com/o/oauth2/v2/auth", true)]
    [InlineData("https://support.claude.com/en", true)]
    [InlineData("http://claude.ai/duet", false)]
    [InlineData("https://claude.ai.example.com/", false)]
    [InlineData("https://notclaude.ai/", false)]
    [InlineData("https://claude.ai@example.com/", false)]
    [InlineData("https://someone@claude.ai/", false)]
    [InlineData("https://example.com/claude.ai", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("", false)]
    public void Only_Claude_and_its_sign_in_stay_inside(string url, bool inside) => Assert.Equal(inside, DuetLinks.StaysInside(url));

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("mailto:a@example.com", true)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("ms-settings:display", false)]
    [InlineData("nonsense", false)]
    public void Only_web_addresses_go_to_the_browser(string url, bool opens) => Assert.Equal(opens, DuetLinks.MayOpenOutside(url));
}
