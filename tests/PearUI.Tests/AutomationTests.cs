using PearUI.Automation;
using PearUI.Automation.Away;
using PearUI.Shell;
using Xunit;

namespace PearUI.Tests;

public class AutomationTests
{
    private static TimeSpan Sec(double s) => TimeSpan.FromSeconds(s);
    private static AutomationRule Rule(RuleTrigger when, string value = "", params string[] steps) =>
        new() { Id = "a", When = when, Value = value, Steps = steps.Select(s => new ShortcutStep { Action = s }).ToList() };

    [Theory]
    [InlineData(RuleTrigger.AppOpens, "Editor.exe", RuleTrigger.AppOpens, "editor.exe", true)]
    [InlineData(RuleTrigger.AppOpens, @"C:\Apps\editor.exe", RuleTrigger.AppOpens, "editor.exe", true)]
    [InlineData(RuleTrigger.AppOpens, "editor.exe", RuleTrigger.AppQuits, "editor.exe", false)]
    [InlineData(RuleTrigger.AppOpens, "", RuleTrigger.AppOpens, "editor.exe", false)]
    [InlineData(RuleTrigger.WifiJoined, "", RuleTrigger.WifiJoined, "Cafe", true)]
    [InlineData(RuleTrigger.WifiJoined, " cafe ", RuleTrigger.WifiJoined, "Cafe", true)]
    [InlineData(RuleTrigger.WifiJoined, "Home", RuleTrigger.WifiJoined, "Cafe", false)]
    [InlineData(RuleTrigger.Locked, "", RuleTrigger.Locked, null, true)]
    [InlineData(RuleTrigger.None, "", RuleTrigger.None, null, false)]
    public void Which_rules_an_event_starts(RuleTrigger when, string value, RuleTrigger what, string news, bool starts)
    {
        var rule = Rule(when, value);
        Assert.Equal(starts, RuleLogic.Matches(rule, what, news));
        rule.Enabled = false;
        Assert.False(RuleLogic.Matches(rule, what, news));
    }

    [Theory]
    [InlineData("8:30", RuleDays.Every, "2026-12-22 08:00", "2026-12-22 08:30")]
    [InlineData("08:30", RuleDays.Every, "2026-12-22 08:30", "2026-12-23 08:30")]       // it is that time: the next one is tomorrow
    [InlineData("08.30", RuleDays.Weekdays, "2026-12-25 09:00", "2026-12-28 08:30")]    // Friday to Monday
    [InlineData("08:30", RuleDays.Weekend, "2026-12-27 09:00", "2027-01-02 08:30")]     // Sunday to Saturday
    [InlineData("25:00", RuleDays.Every, "2026-12-22 08:00", null)]
    [InlineData("", RuleDays.Every, "2026-12-22 08:00", null)]
    public void The_next_time(string value, RuleDays days, string now, string next)
    {
        var rule = Rule(RuleTrigger.Time, value);
        rule.Days = days;
        Assert.Equal(next == null ? null : DateTime.Parse(next), RuleLogic.Next(rule, DateTime.Parse(now)));
    }

    [Fact]
    public void A_time_slept_through_is_skipped()
    {
        var due = new DateTime(2026, 12, 22, 8, 30, 0);
        Assert.True(RuleLogic.StillInTime(due, due.AddSeconds(30)));
        Assert.False(RuleLogic.StillInTime(due, due.AddHours(1)));
        Assert.False(RuleLogic.StillInTime(due, due.AddSeconds(-1)));
    }

    [Fact]
    public void No_rule_locks_the_user_out()
    {
        Assert.True(RuleLogic.ShutsTheUserOut(Rule(RuleTrigger.Unlocked, "", "mute", "lock")));
        Assert.True(RuleLogic.ShutsTheUserOut(Rule(RuleTrigger.Wakes, "", "sleep")));
        Assert.False(RuleLogic.ShutsTheUserOut(Rule(RuleTrigger.Wakes, "", "mute")));
        Assert.False(RuleLogic.ShutsTheUserOut(Rule(RuleTrigger.Time, "23:00", "sleep")));
    }

    [Fact]
    public void A_rule_does_not_hear_itself()
    {
        var g = new RuleGuard();
        Assert.Equal(RuleVerdict.Run, g.Ask("a", Sec(0)));
        g.Started("a", Sec(0));
        Assert.Equal(RuleVerdict.ItsOwnDoing, g.Ask("a", Sec(10)));
        Assert.Equal(RuleVerdict.Run, g.Ask("b", Sec(10)));   // the others go on
        g.Ended("a", Sec(10));
        Assert.Equal(RuleVerdict.ItsOwnDoing, g.Ask("a", Sec(12)));
        Assert.Equal(RuleVerdict.Run, g.Ask("a", Sec(13.5)));
    }

    [Fact]
    public void A_rule_runs_once_in_a_few_seconds()
    {
        var g = new RuleGuard();
        g.Started("a", Sec(0));
        g.Ended("a", Sec(0.1));
        Assert.Equal(RuleVerdict.TooSoon, g.Ask("a", Sec(4)));
        Assert.Equal(RuleVerdict.Run, g.Ask("a", Sec(5)));
    }

    /// <summary>Two rules that undo each other: one opens an app, the other quits it.</summary>
    [Fact]
    public void Rules_that_set_each_other_off_are_paused()
    {
        var g = new RuleGuard();
        int runs = 0;
        double t = 0;
        for (int i = 0; i < 1000; i++, t += 6)
            foreach (string id in new[] { "a", "b" })
                if (g.Ask(id, Sec(t)) == RuleVerdict.Run) { runs++; g.Started(id, Sec(t)); g.Ended(id, Sec(t + 0.1)); }
        Assert.Equal(2 * RuleGuard.MostInAMinute, runs);
        Assert.True(g.IsPaused("a"));
        g.Forget("a");
        Assert.False(g.IsPaused("a"));
        Assert.Equal(RuleVerdict.Run, g.Ask("a", Sec(t)));
    }

    [Fact]
    public void A_slow_storm_is_paused_too()
    {
        var g = new RuleGuard();
        int runs = 0;
        for (double t = 0; t < 7200; t += 30)
            if (g.Ask("a", Sec(t)) == RuleVerdict.Run) { runs++; g.Started("a", Sec(t)); g.Ended("a", Sec(t)); }
        Assert.Equal(RuleGuard.MostInAnHour, runs);
    }

    [Fact]
    public void A_call_ends_once_the_microphone_stays_off()
    {
        var c = new CallEdge(false);
        Assert.Equal(RuleTrigger.None, c.Step(false, Sec(0)).News);
        Assert.Equal(RuleTrigger.CallStarts, c.Step(true, Sec(1)).News);
        Assert.Equal(RuleTrigger.None, c.Step(true, Sec(2)).News);
        Assert.Equal((RuleTrigger.None, (TimeSpan?)Sec(10)), c.Step(false, Sec(20)));
        Assert.Equal(RuleTrigger.None, c.Step(true, Sec(25)).News);    // muted for a moment
        c.Step(false, Sec(30));
        Assert.Equal(RuleTrigger.CallEnds, c.Step(false, Sec(40)).News);
        Assert.Equal(RuleTrigger.None, c.Step(false, Sec(60)).News);
    }

    // ---------- alerts while away ----------
    [Theory]
    [InlineData(100, 50, null, 200, AwayMove.Wait)]      // away for 150 s of 600
    [InlineData(100, 50, null, 650, AwayMove.Send)]
    [InlineData(100, 120, null, 900, AwayMove.Drop)]     // touched after it came: seen here
    [InlineData(100, 550, 50d, 660, AwayMove.Send)]       // locked at 50; someone pressed a key at 550
    [InlineData(100, 90, 95d, 640, AwayMove.Wait)]
    [InlineData(700, 50, null, 700, AwayMove.Send)]
    public void When_an_alert_is_sent(double arrived, double input, double? locked, double now, object move) =>
        Assert.Equal((AwayMove)move, AwayLogic.Decide(Sec(arrived), Sec(input), locked is { } l ? Sec(l) : null, Sec(now), Sec(600)));

    [Fact]
    public void The_text_stays_here_unless_it_is_asked_for()
    {
        var a = new AwayAlert("Mail", "Your code", "123456", default);
        Assert.Equal("Mail!", AwayLogic.Message(a, false, n => n + "!"));
        Assert.Equal("Mail\nYour code\n123456", AwayLogic.Message(a, true, n => n + "!"));
        Assert.Equal("Mail\nx", AwayLogic.Message(a with { Title = " ", Body = "x" }, true, n => n));
        string cut = AwayLogic.Message(a with { Body = string.Concat(Enumerable.Repeat("🍐", 900)) }, true, n => n);
        Assert.True(cut.Length <= AwayLogic.MostText);
        Assert.False(char.IsHighSurrogate(cut[^2]));
    }

    [Fact]
    public void What_a_token_and_a_chat_look_like()
    {
        string token = "123456789:" + new string('a', 35);
        Assert.True(AwayLogic.LooksLikeToken(token));
        foreach (string bad in new[] { null, "", "abc", token + "/x", token + "\n", "https://example.com/" + token, "../" + token }) Assert.False(AwayLogic.LooksLikeToken(bad));
        foreach (string good in new[] { "12345", "-100123456", "@my_channel" }) Assert.True(AwayLogic.LooksLikeChat(good));
        foreach (string bad in new[] { null, "", "12 3", "@a", "12\n", "name" }) Assert.False(AwayLogic.LooksLikeChat(bad));
    }

    [Fact]
    public void At_most_so_many_in_an_hour()
    {
        var cap = new HourCap(2);
        Assert.Equal(2, cap.Left(Sec(0)));
        cap.Sent(Sec(0));
        cap.Sent(Sec(1800));
        Assert.Equal(0, cap.Left(Sec(3599)));
        Assert.Equal(1, cap.Left(Sec(3600)));
    }

    [Fact]
    public void What_telegram_answers()
    {
        Assert.Equal(TelegramEnd.Sent, TelegramReply.From(200, "{\"ok\":true}").End);
        Assert.Equal(TelegramEnd.WrongToken, TelegramReply.From(401, "").End);
        Assert.Equal(TelegramEnd.WrongChat, TelegramReply.From(400, "").End);
        Assert.Equal(TelegramEnd.NoAnswer, TelegramReply.From(302, "").End);   // never followed
        Assert.Equal(TelegramEnd.NoAnswer, TelegramReply.From(502, "<html>").End);
        Assert.Equal(new(TelegramEnd.SlowDown, Sec(35)), TelegramReply.From(429, "{\"parameters\":{\"retry_after\":35}}"));
        Assert.Equal(Sec(60), TelegramReply.From(429, "nonsense").Wait);
        Assert.Equal(Sec(60), TelegramReply.From(429, "[1]").Wait);
        Assert.Equal(Sec(3600), TelegramReply.From(429, "{\"parameters\":{\"retry_after\":999999}}").Wait);
    }

    [Fact]
    public void Gives_up_after_three_tries()
    {
        Assert.NotNull(AwayLogic.Retry(3));
        Assert.Null(AwayLogic.Retry(4));
    }
}
