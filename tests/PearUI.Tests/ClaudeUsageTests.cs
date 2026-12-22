using System.Text.Json;
using PearUI.MenuBar.ClaudeUsage;
using Xunit;

namespace PearUI.Tests;

/// <summary>Claude usage: reading the answer and the account, the month made from weekly readings, and the count from the transcripts.</summary>
public class ClaudeUsageTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static DateTimeOffset At(int month, int day, double hour = 0) => new DateTimeOffset(2026, month, day, 0, 0, 0, TimeSpan.Zero).AddHours(hour);
    private static UsageReading Week(DateTimeOffset at, double percent, DateTimeOffset? resets) => new(at, null, new(percent, resets), Array.Empty<ModelUsage>());

    // ---------- the answer
    [Fact]
    public void Reads_the_session_the_week_and_the_models()
    {
        var r = UsageJson.Parse("""
            {"five_hour":{"utilization":38.0,"resets_at":"2026-12-22T09:00:00.123+00:00"},
             "seven_day":{"utilization":46,"resets_at":"2026-12-25T02:00:00Z"},"seven_day_opus":null,
             "limits":[{"kind":"session","percent":38},{"kind":"weekly_all","percent":46},
                       {"kind":"weekly_scoped","percent":7,"scope":{"model":{"display_name":"Fable"}}},{"kind":"something_new","percent":3}]}
            """, At(12, 22));
        Assert.Equal(38, r.Session.Percent);
        Assert.Equal(46, r.Weekly.Percent);
        Assert.Equal(At(12, 25, 2), r.Weekly.ResetsAt);
        Assert.Equal(new[] { new ModelUsage("Fable", 7) }, r.Models);
    }

    [Fact]
    public void The_limits_list_is_enough_by_itself()
    {
        var r = UsageJson.Parse("""{"five_hour":null,"limits":[{"kind":"weekly_all","percent":26,"resets_at":"2026-12-29T02:00:00Z"}]}""", At(12, 22));
        Assert.Null(r.Session);
        Assert.Equal(new UsageWindow(26, At(12, 29, 2)), r.Weekly);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"error":{"type":"rate_limit_error"}}""")]
    [InlineData("""{"five_hour":"soon","seven_day":{"utilization":null},"limits":[3,{"kind":"weekly_all"}]}""")]
    public void An_answer_without_limits_is_no_reading(string json) => Assert.Null(UsageJson.Parse(json, At(12, 22)));

    [Fact]
    public void Reads_who_is_signed_in()
    {
        var a = ClaudeAccount.Parse("""{"oauthAccount":{"accountUuid":"u","fullName":"Alex Example","emailAddress":"alex@example.com","organizationType":"claude_max","organizationRateLimitTier":"default_claude_max_20x"}}""");
        Assert.Equal(("Alex Example", "alex@example.com", "Claude Max 20x"), (a.Name, a.Email, a.Plan));
        Assert.DoesNotContain("alex", a.Key, StringComparison.OrdinalIgnoreCase);
        Assert.Null(ClaudeAccount.Parse("{}"));
        Assert.Null(ClaudeAccount.Parse("not json"));
        Assert.Equal("Claude Pro", ClaudeAccount.PlanName(null, "claude_pro", null));
        Assert.Equal("Claude Ultra", ClaudeAccount.PlanName("Ultra", "claude_max", "default_claude_max_20x"));
        Assert.Null(ClaudeAccount.PlanName(null, "something_else", null));
    }

    // ---------- the month
    [Fact]
    public void The_month_is_the_weeks_against_a_month_of_weekly_limits()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 22, 12), 46, At(12, 25)), "a", zone: Utc);   // that week began on the 18th
        var view = ledger.View(At(12, 22, 12), zone: Utc);
        Assert.Equal(46, view.Weekly);
        Assert.False(view.WeeklyEstimated);
        Assert.Equal(46 / (31 / 7.0), view.Monthly.Value, 6);
        Assert.Equal(new DateOnly(2026, 12, 18), view.MonthlySince);
        Assert.Equal(21.5 / 31, view.MonthlyPace, 6);
        Assert.Equal(4.5 / 7, view.WeeklyPace.Value, 6);
    }

    [Fact]
    public void More_use_adds_the_difference_and_a_new_week_adds_all_of_it()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 10), 20, At(12, 12)), "a", zone: Utc);
        ledger.Add(Week(At(12, 11), 30, At(12, 12).AddSeconds(1)), "a", zone: Utc);
        ledger.Add(Week(At(12, 14), 5, At(12, 19)), "a", zone: Utc);
        Assert.Equal(35, ledger.Days.Values.Sum(), 6);
        Assert.Equal(10, ledger.Days["2026-12-10"], 6);
        Assert.Equal(5.0 / 2, ledger.Days["2026-12-12"], 6);   // from the new week's start, not from the last look
    }

    [Fact]
    public void A_week_across_two_months_counts_in_both()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 3), 40, At(12, 6)), "a", zone: Utc);   // 29 Nov to 3 Dec: half in each
        var view = ledger.View(At(12, 3), zone: Utc);
        Assert.Equal(20 / (31 / 7.0), view.Monthly.Value, 6);
        Assert.Equal(new DateOnly(2026, 12, 1), view.MonthlySince);
    }

    [Fact]
    public void Another_account_starts_over()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 10), 80, At(12, 12)), "a", zone: Utc);
        ledger.Add(Week(At(12, 11), 10, At(12, 12)), "b", zone: Utc);
        Assert.Equal(10, ledger.Days.Values.Sum(), 6);
    }

    [Fact]
    public void Survives_being_saved()
    {
        var ledger = new UsageLedger();
        ledger.Add(new(At(12, 22), new(38, At(12, 22, 3)), new(46, At(12, 25)), new[] { new ModelUsage("Fable", 7) }), "a", zone: Utc);
        var back = JsonSerializer.Deserialize<UsageLedger>(JsonSerializer.Serialize(ledger));
        var (x, y) = (ledger.View(At(12, 22, 1), zone: Utc), back.View(At(12, 22, 1), zone: Utc));
        Assert.Equal(x with { Models = null }, y with { Models = null });
        Assert.Equal(x.Models, y.Models);
    }

    // ---------- between readings
    [Fact]
    public void Two_readings_teach_the_rate_and_the_week_is_carried_on()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 20), 10, At(12, 25)), "a", _ => 0, Utc);
        ledger.Add(Week(At(12, 21), 20, At(12, 25)), "a", _ => 50, Utc);
        Assert.Equal(0.2, ledger.Rate.Value, 6);
        var view = ledger.View(At(12, 22), _ => 25, Utc);
        Assert.Equal(25, view.Weekly.Value, 6);
        Assert.True(view.WeeklyEstimated);
        Assert.Equal(25 / (31 / 7.0), view.Monthly.Value, 6);
        Assert.Equal(At(12, 21), view.SyncedAt);
    }

    [Fact]
    public void A_step_of_one_percent_teaches_nothing()
    {
        var ledger = new UsageLedger();
        ledger.Add(Week(At(12, 20), 10, At(12, 25)), "a", _ => 0, Utc);
        ledger.Add(Week(At(12, 21), 11, At(12, 25)), "a", _ => 50, Utc);
        Assert.Null(ledger.Rate);
    }

    [Fact]
    public void After_a_reset_the_week_starts_at_nothing_and_an_old_session_is_gone()
    {
        var ledger = new UsageLedger();
        ledger.Add(new(At(12, 22), new(38, At(12, 22, 3)), new(46, At(12, 25)), Array.Empty<ModelUsage>()), "a", zone: Utc);
        Assert.Equal(38, ledger.View(At(12, 22, 1), zone: Utc).Session);
        Assert.Equal(0.6, ledger.View(At(12, 22, 1), zone: Utc).SessionPace.Value, 6);
        Assert.Equal(At(12, 22, 3), ledger.NextTurn(At(12, 22, 1), Utc));
        Assert.Equal(At(12, 25), ledger.NextTurn(At(12, 23), Utc));
        var view = ledger.View(At(12, 26), zone: Utc);
        Assert.Null(view.Session);
        Assert.Equal(0, view.Weekly);
        Assert.True(view.WeeklyEstimated);
        Assert.Equal(At(1, 1).AddYears(1), view.WeeklyResets);
    }

    [Fact]
    public void Nothing_read_shows_nothing()
    {
        var view = new UsageLedger().View(At(12, 22), _ => 5, Utc);
        Assert.Null(view.Weekly);
        Assert.Null(view.Monthly);
        Assert.Null(view.SyncedAt);
    }

    // ---------- the transcripts
    private static string Line(string id, DateTimeOffset at, int output, string model = "claude-opus-5-6") =>
        $$$"""{"type":"assistant","timestamp":"{{{at:O}}}","message":{"id":"{{{id}}}","model":"{{{model}}}","usage":{"input_tokens":0,"output_tokens":{{{output}}} } } }""" + "\n";

    [Fact]
    public void Only_what_is_added_after_the_first_look_counts_and_each_answer_once()
    {
        string folder = Directory.CreateTempSubdirectory("claude-usage-").FullName;
        try
        {
            string old = Path.Combine(folder, "p", "old.jsonl"), fresh = Path.Combine(folder, "p", "sub", "new.jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(fresh));
            File.WriteAllText(old, Line("before", At(12, 20), 1_000_000));
            var meter = new LocalMeter();
            meter.Scan(folder, At(12, 21));
            Assert.Empty(meter.Costs);

            File.AppendAllText(old, Line("a", At(12, 21, 1), 50_000) + Line("a", At(12, 21, 1), 50_000) + "{\"type\":\"user\"}\nnot json\n");
            string half = Line("b", At(12, 21, 2), 50_000);
            File.WriteAllText(fresh, Line("before", At(12, 20), 1_000_000) + half[..40]);
            meter.Scan(folder, At(12, 21, 3));
            Assert.Equal(1, meter.CostSince(At(12, 21)), 6);   // 50,000 output tokens at $20 a million

            File.AppendAllText(fresh, half[40..]);
            meter.Scan(folder, At(12, 21, 3));
            Assert.Equal(2, meter.CostSince(At(12, 21)), 6);
            Assert.Equal(1, meter.CostSince(At(12, 21, 1.5)), 6);

            File.Delete(old);
            meter.Scan(folder, At(12, 21, 3));
            Assert.Single(meter.Offsets);
        }
        finally { TestFolder.Delete(folder); }
    }

    [Fact]
    public void Tokens_are_weighed_by_price()
    {
        using var usage = JsonDocument.Parse("""{"input_tokens":1000000,"output_tokens":1000000,"cache_read_input_tokens":1000000,"cache_creation_input_tokens":2000000,"cache_creation":{"ephemeral_1h_input_tokens":1000000,"ephemeral_5m_input_tokens":1000000}}""");
        Assert.Equal(4 + 20 + 0.2 + 5 + 8, LocalMeter.Cost("claude-opus-5-6", usage.RootElement), 6);
        Assert.Equal(2 + 10 + 0.1 + 2.5 + 4, LocalMeter.Cost("claude-sonnet-5-6", usage.RootElement), 6);
    }

    // ---------- the words
    [Theory]
    [InlineData(2 * 1440 + 13 * 60 + 5, "2d 13h")]
    [InlineData(155, "2h 35m")]
    [InlineData(12, "12m")]
    [InlineData(0, "1m")]
    public void Time_left(int minutes, string text) => Assert.Equal(text, UsageText.Left(TimeSpan.FromMinutes(minutes)));

    [Theory]
    [InlineData(4, "4s")]
    [InlineData(-2, "0s")]
    [InlineData(150, "2m")]
    [InlineData(5 * 3600, "5h")]
    [InlineData(72 * 3600, "3d")]
    public void Time_ago(int seconds, string text) => Assert.Equal(text, UsageText.Ago(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Percentages_round_down()
    {
        Assert.Equal("99%", UsageText.Percent(99.6));
        Assert.Equal("–", UsageText.Percent(null));
    }
}
