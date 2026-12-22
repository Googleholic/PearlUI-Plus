using PearUI.ActivityMonitor;
using Xunit;

namespace PearUI.Tests;

public class ActivityReadingsTests
{
    private static readonly DateTime Start = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_first_reading_has_nothing_to_compare_with()
    {
        Assert.Null(new Growth().Next(Start, new long[] { 5_000_000 }));
    }

    [Fact]
    public void A_failed_reading_is_left_out_and_the_next_one_covers_both()
    {
        var g = new Growth();
        g.Next(Start, new long[] { 1000, 10 });
        Assert.Null(g.Next(Start.AddSeconds(2), null));
        var (seconds, by) = g.Next(Start.AddSeconds(4), new long[] { 1400, 30 }).Value;
        Assert.Equal(4, seconds, 3);
        Assert.Equal(new long[] { 400, 20 }, by);
    }

    [Fact]
    public void A_counter_that_went_back_grew_by_nothing()
    {
        var g = new Growth();
        g.Next(Start, new long[] { 1000 });
        Assert.Equal(new long[] { 0 }, g.Next(Start.AddSeconds(1), new long[] { 400 }).Value.By);
    }

    [Fact]
    public void One_failure_is_tried_again_soon_and_is_not_lasting()
    {
        var r = new Retry();
        Assert.True(r.Due(Start));
        r.Failed(Start);
        Assert.False(r.Lasting);
        Assert.False(r.Due(Start.AddSeconds(1)));
        Assert.True(r.Due(Start.AddSeconds(1.5)));
    }

    [Fact]
    public void It_never_gives_up_and_starts_afresh_once_it_works()
    {
        var r = new Retry();
        for (int i = 0; i < 100; i++) r.Failed(Start);
        Assert.True(r.Lasting);
        Assert.False(r.Due(Start.AddSeconds(59)));
        Assert.True(r.Due(Start.AddSeconds(60)));
        r.Worked();
        Assert.False(r.Lasting);
        Assert.True(r.Due(Start));
    }
}
