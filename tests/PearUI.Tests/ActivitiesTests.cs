using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

/// <summary>Live activities: which one the menu bar shows, the time left, and telling a download from a leftover.</summary>
public class ActivitiesTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ActivityInfo Run(double? fraction, double? seconds = null) => new(ActivityState.Running, fraction, seconds is double s ? TimeSpan.FromSeconds(s) : null);
    private static readonly ActivityInfo Done = new(ActivityState.Done, 1, null), Failed = new(ActivityState.Failed, 0.4, null);

    // ---------- which one ----------
    [Fact]
    public void Shows_the_one_that_ends_first()
    {
        Assert.Equal(-1, ActivityPick.Choose([]));
        Assert.Equal(1, ActivityPick.Choose([Run(0.9, 300), Run(0.2, 20), Run(null)]));
        Assert.Equal(2, ActivityPick.Choose([Run(null), Run(0.3), Run(0.6)]));
        Assert.Equal(0, ActivityPick.Choose([Run(null), Run(null)]));
    }

    [Fact]
    public void Running_comes_before_failed_and_failed_before_finished()
    {
        Assert.Equal(2, ActivityPick.Choose([Done, Failed, Run(null)]));
        Assert.Equal(1, ActivityPick.Choose([Done, Failed]));
        Assert.Equal(1, ActivityPick.Choose([Failed, Run(0.1)], shown: 0));
    }

    [Fact]
    public void Keeps_the_one_it_shows_until_another_is_clearly_nearer()
    {
        Assert.Equal(0, ActivityPick.Choose([Run(0.5, 100), Run(0.5, 90)], shown: 0));
        Assert.Equal(1, ActivityPick.Choose([Run(0.5, 100), Run(0.5, 40)], shown: 0));
    }

    [Fact]
    public void Counts_the_others_without_the_finished_ones() => Assert.Equal(2, ActivityPick.Others([Run(0.5), Done, Failed, Run(null)], 0));

    [Fact]
    public void Percentages_are_never_rounded_up_and_never_made_up()
    {
        Assert.Null(ActivityPick.Percent(null));
        Assert.Equal("0%", ActivityPick.Percent(0.004));
        Assert.Equal("29%", ActivityPick.Percent(0.29));   // 0.29 * 100 is 28.999999999999996
        Assert.Equal("62%", ActivityPick.Percent(0.629));
        Assert.Equal("99%", ActivityPick.Percent(1));
    }

    // ---------- time left ----------
    [Fact]
    public void Says_nothing_until_it_has_seen_enough()
    {
        var t = new TimeLeft();
        Assert.Null(t.Remaining(T0));
        t.Add(0, T0);
        t.Add(0.05, T0.AddSeconds(1));
        Assert.Null(t.Remaining(T0.AddSeconds(1)));
    }

    [Fact]
    public void A_steady_pace_gives_the_right_time()
    {
        var t = new TimeLeft();
        for (int s = 0; s <= 30; s++) t.Add(s / 100.0, T0.AddSeconds(s));
        Assert.InRange(t.Remaining(T0.AddSeconds(30)).Value.TotalSeconds, 68, 72);
    }

    [Fact]
    public void One_slow_second_hardly_moves_it()
    {
        var t = new TimeLeft();
        int s = 0;
        for (; s <= 60; s++) t.Add(s / 200.0, T0.AddSeconds(s));
        double before = t.Remaining(T0.AddSeconds(60)).Value.TotalSeconds;
        t.Add(60 / 200.0 + 0.0005, T0.AddSeconds(s));
        Assert.InRange(t.Remaining(T0.AddSeconds(s)).Value.TotalSeconds, before, before * 1.1);
    }

    [Fact]
    public void Whole_percents_are_long_steps_not_standstills()
    {
        var t = new TimeLeft();
        // 1% every 10 seconds, asked twice a second
        for (int i = 0; i <= 400; i++) t.Add(Math.Floor(i / 20.0) / 100, T0.AddSeconds(i / 2.0));
        Assert.InRange(t.Remaining(T0.AddSeconds(200)).Value.TotalSeconds, 780, 820);
        Assert.NotNull(t.Remaining(T0.AddSeconds(209)));
    }

    [Fact]
    public void Stops_guessing_when_it_stands_still_or_starts_over()
    {
        var t = new TimeLeft();
        for (int s = 0; s <= 30; s++) t.Add(s / 100.0, T0.AddSeconds(s));
        Assert.Null(t.Remaining(T0.AddSeconds(60)));
        t.Add(0.02, T0.AddSeconds(61));
        Assert.Null(t.Remaining(T0.AddSeconds(61)));
    }

    [Fact]
    public void Minutes_only_go_down_while_the_pace_holds()
    {
        var t = new TimeLeft();
        int last = int.MaxValue, changes = 0;
        for (int s = 0; s <= 590; s++)
        {
            t.Add(s / 600.0 + 0.0004 * (s % 3), T0.AddSeconds(s));   // a jittery ten minutes
            if (s < 30 || t.Minutes(T0.AddSeconds(s)) is not int m) continue;
            Assert.True(m <= last, $"went from {last} to {m} minutes at {s} s");
            if (m != last) changes++;
            last = m;
        }
        Assert.Equal(0, last);
        Assert.InRange(changes, 8, 11);
    }

    // ---------- downloads ----------
    [Theory]
    [InlineData("film.mp4.crdownload", "film.mp4")]
    [InlineData("Unconfirmed 482913.crdownload", null)]
    [InlineData("film.Ab3dEf9h.mp4.part", "film.mp4")]
    [InlineData("setup.exe.part", "setup.exe")]
    [InlineData("5f1c-22.tmp", null)]
    [InlineData("song.mp3.opdownload", "song.mp3")]
    public void Knows_what_the_file_will_be_called(string file, string name)
    {
        Assert.True(PartialDownload.IsPartial(file));
        Assert.Equal(name, PartialDownload.NameOf(file));
    }

    [Fact]
    public void Finished_files_are_not_downloads() => Assert.False(PartialDownload.IsPartial("part.zip"));

    [Fact]
    public void A_growing_file_counts_and_its_speed_is_evened_out()
    {
        var d = new PartialDownload();
        for (int s = 0; s <= 10; s++) d.Add(s * 1_000_000L, T0.AddSeconds(s));
        Assert.True(d.Started);
        Assert.Equal(10_000_000, d.Size);
        Assert.InRange(d.Speed, 990_000, 1_010_000);
        Assert.Equal(TimeSpan.FromSeconds(3), d.Quiet(T0.AddSeconds(13)));
    }

    [Fact]
    public void A_leftover_or_a_file_that_is_there_at_once_never_counts()
    {
        var leftover = new PartialDownload();
        for (int s = 0; s <= 10; s++) leftover.Add(5_000_000, T0.AddSeconds(s));
        Assert.False(leftover.Started);
        Assert.Equal(TimeSpan.FromSeconds(10), leftover.Quiet(T0.AddSeconds(10)));

        var quick = new PartialDownload();
        quick.Add(0, T0);
        quick.Add(4000, T0.AddSeconds(1));
        quick.Add(4000, T0.AddSeconds(2));
        Assert.False(quick.Started);
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(2048, "2 KB")]
    [InlineData(157286400, "150 MB")]
    public void Sizes_read_like_in_File_Explorer(double bytes, string text) => Assert.Equal(text, PartialDownload.Bytes(bytes));
}
