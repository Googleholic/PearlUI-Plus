using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

public class NotificationRulesTests
{
    [Theory]
    //          rule                      focus  away   summary urgent  banner hold
    [InlineData(NotificationMode.Show, false, false, true, false, true, false)]
    [InlineData(NotificationMode.Show, true, false, false, false, false, false)]
    [InlineData(NotificationMode.Show, true, false, true, false, false, true)]
    [InlineData(NotificationMode.Show, true, false, true, true, true, false)]
    [InlineData(NotificationMode.Show, false, true, true, false, true, true)]
    [InlineData(NotificationMode.Show, false, true, false, false, true, false)]
    [InlineData(NotificationMode.Quiet, true, true, true, true, false, false)]
    [InlineData(NotificationMode.Summary, false, false, false, true, false, true)]
    public void Decides(NotificationMode mode, bool focus, bool away, bool summary, bool urgent, bool banner, bool hold) =>
        Assert.Equal(new NotificationRules.Outcome(banner, hold), NotificationRules.Decide(mode, focus, away, summary, urgent));

    [Fact]
    public void KeepsOneRuleForAnApp()
    {
        var rules = NotificationRules.With(null, "Example.Mail", "Mail", NotificationMode.Quiet);
        rules = NotificationRules.With(rules, "example.mail", "Mail", NotificationMode.Summary);
        Assert.Single(rules);
        Assert.Equal(NotificationMode.Summary, NotificationRules.ModeOf(rules, "EXAMPLE.MAIL"));
        Assert.Equal(NotificationMode.Show, NotificationRules.ModeOf(rules, "Example.Chat"));
        Assert.Equal(NotificationMode.Show, NotificationRules.ModeOf(null, null));
        Assert.Empty(NotificationRules.With(rules, "Example.Mail", "Mail", NotificationMode.Show));
    }

    [Theory]
    [InlineData("urgent, on call", "This is URGENT!", true)]
    [InlineData("urgent, on call", "You are on call now", true)]
    [InlineData("art", "Start the party, art", true)]
    [InlineData("art", "Start the party", false)]
    [InlineData(" , ", "anything", false)]
    [InlineData(null, "anything", false)]
    [InlineData("word", null, false)]
    public void FindsWholeWords(string words, string text, bool found) => Assert.Equal(found, NotificationRules.HasWord(words, null, text));

    [Fact]
    public void CountsByApp()
    {
        Assert.Equal("Chat 2, Mail 1", NotificationRules.Counts(new[] { "Mail", "Chat", "Chat" }));
        Assert.Equal("a 1, b 1…", NotificationRules.Counts(new[] { "c", "b", "a" }, 2));
    }
}
