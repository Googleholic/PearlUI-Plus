using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class AutoHideAskingTests
{
    private static bool Free() => true;
    private static bool Taken() => false;

    [Fact]
    public void Asks_at_once_when_auto_hide_went_off() => Assert.True(new AutoHideAsking().ShouldAsk(false, 1000, Free));

    [Fact]
    public void Leaves_a_taskbar_that_auto_hides_alone() =>
        Assert.False(new AutoHideAsking().ShouldAsk(true, 1000, () => throw new InvalidOperationException("no need to look")));

    [Fact]
    public void Never_asks_while_the_edge_is_taken_and_asks_as_soon_as_it_is_free()
    {
        var asking = new AutoHideAsking();
        for (long t = 0; t < 60_000; t += 1000) Assert.False(asking.ShouldAsk(false, t, Taken));
        Assert.True(asking.ShouldAsk(false, 60_000, Free));
    }

    [Fact]
    public void Asks_less_and_less_often_when_asking_does_not_help()
    {
        var asking = new AutoHideAsking();
        var asked = new List<long>();
        for (long t = 0; t < 3_600_000; t += 1000) if (asking.ShouldAsk(false, t, Free)) asked.Add(t);
        Assert.Equal(new long[] { 0, 5_000, 15_000, 35_000 }, asked.Take(4));
        Assert.InRange(asked.Count, 5, 13);
        Assert.Equal(AutoHideAsking.LongestWaitMs, asked[^1] - asked[^2]);
    }

    [Fact]
    public void Starts_afresh_once_it_worked()
    {
        var asking = new AutoHideAsking();
        Assert.True(asking.ShouldAsk(false, 0, Free));
        Assert.False(asking.ShouldAsk(true, 1000, Free));
        Assert.True(asking.ShouldAsk(false, 2000, Free));
    }
}
