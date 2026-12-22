using PearUI.MenuBar.Vpn;
using Xunit;

namespace PearUI.Tests;

public class VpnTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset At(double seconds) => T0.AddSeconds(seconds);

    [Theory]
    [InlineData("Connected", (int)VpnState.Connected)]
    [InlineData("Connected\r", (int)VpnState.Connected)]
    [InlineData("DisconnectingToReconnect", (int)VpnState.DisconnectingToReconnect)]
    [InlineData("", (int)VpnState.Unknown)]
    [InlineData(null, (int)VpnState.Unknown)]
    [InlineData("3", (int)VpnState.Unknown)]
    [InlineData("Something new", (int)VpnState.Unknown)]
    public void States(string line, int state) => Assert.Equal((VpnState)state, VpnText.State(line));

    [Theory]
    [InlineData("au-sydney", "AU Sydney")]
    [InlineData("us-new-york-city", "US New York City")]
    [InlineData("auto", "Auto")]
    [InlineData("Unknown", "")]
    [InlineData(null, "")]
    public void Regions(string id, string name) => Assert.Equal(name, VpnText.Region(id));

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("Unknown", "")]
    [InlineData(null, "")]
    public void Addresses(string line, string address) => Assert.Equal(address, VpnText.Address(line));

    [Theory]
    [InlineData(300, "5:00")]
    [InlineData(61.2, "1:02")]
    [InlineData(-4, "0:00")]
    public void Time_left(double seconds, string text) => Assert.Equal(text, VpnText.Left(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_pause_reconnects_when_its_time_is_up_and_ends_once_connected()
    {
        var p = new VpnPause();
        p.Begin(T0);
        Assert.Equal(PauseStep.Nothing, p.Look(At(1), VpnState.Connected));        // not disconnected yet: not the end of the pause
        Assert.Equal(PauseStep.Nothing, p.Look(At(3), VpnState.Disconnected));
        Assert.Equal(PauseStep.Nothing, p.Look(At(299), VpnState.Disconnected));
        Assert.Equal(PauseStep.Reconnect, p.Look(At(300), VpnState.Disconnected));
        Assert.True(p.On);
        Assert.Equal(PauseStep.Nothing, p.Look(At(302), VpnState.Connecting));
        Assert.Equal(PauseStep.Over, p.Look(At(306), VpnState.Connected));
        Assert.False(p.On);
        Assert.Null(p.NextLook(At(306)));
    }

    [Fact]
    public void It_never_gives_up()
    {
        var p = new VpnPause();
        p.Begin(T0);
        int asked = 0;
        for (int s = 0; s <= 6 * 3600; s += 5)
            if (p.Look(At(s), s % 2 == 0 ? VpnState.Disconnected : VpnState.Unknown) == PauseStep.Reconnect) asked++;
        Assert.True(p.On);
        Assert.InRange(asked, 60, 90);     // every 5 minutes in the end
    }

    [Fact]
    public void A_connection_on_its_way_is_left_a_minute()
    {
        var p = new VpnPause();
        p.Begin(T0);
        Assert.Equal(PauseStep.Reconnect, p.Look(At(300), VpnState.Disconnected));
        Assert.Equal(PauseStep.Nothing, p.Look(At(330), VpnState.Connecting));
        Assert.Equal(PauseStep.Reconnect, p.Look(At(361), VpnState.Connecting));
    }

    [Fact]
    public void Connecting_somewhere_else_ends_the_pause()
    {
        var p = new VpnPause();
        p.Begin(T0);
        p.Look(At(2), VpnState.Disconnecting);
        Assert.Equal(PauseStep.Over, p.Look(At(60), VpnState.Connected));
    }

    [Fact]
    public void After_a_restart_an_overdue_pause_reconnects_at_once()
    {
        var p = new VpnPause();
        p.Resume(At(-1000), T0);
        Assert.Equal(PauseStep.Reconnect, p.Look(T0, VpnState.Disconnected));
    }

    [Fact]
    public void After_a_restart_the_rest_of_the_pause_is_kept()
    {
        var p = new VpnPause();
        p.Resume(At(100), T0);
        Assert.Equal(PauseStep.Nothing, p.Look(At(50), VpnState.Disconnected));
        Assert.Equal(PauseStep.Reconnect, p.Look(At(100), VpnState.Disconnected));
    }

    [Fact]
    public void A_clock_that_was_put_back_does_not_make_the_pause_longer()
    {
        var p = new VpnPause();
        p.Resume(At(4000), T0);
        Assert.Equal(PauseStep.Reconnect, p.Look(T0, VpnState.Disconnected));

        p = new VpnPause();
        p.Begin(T0);
        Assert.Equal(PauseStep.Reconnect, p.Look(At(-3600), VpnState.Disconnected));

        p = new VpnPause();
        p.Begin(T0);
        Assert.Equal(PauseStep.Reconnect, p.Look(At(300), VpnState.Disconnected));
        Assert.Equal(PauseStep.Reconnect, p.Look(At(-3000), VpnState.Disconnected));
    }

    [Fact]
    public void A_disconnect_that_never_happened_ends_with_the_time()
    {
        var p = new VpnPause();
        p.Begin(T0);
        Assert.Equal(PauseStep.Nothing, p.Look(At(200), VpnState.Connected));
        Assert.Equal(PauseStep.Over, p.Look(At(300), VpnState.Connected));
    }

    [Fact]
    public void Reconnect_now()
    {
        var p = new VpnPause();
        p.Begin(T0);
        p.Look(At(2), VpnState.Disconnected);
        p.EndNow(At(20));
        Assert.Equal(PauseStep.Reconnect, p.Look(At(20), VpnState.Disconnected));
        Assert.Equal(PauseStep.Over, p.Look(At(25), VpnState.Connected));
    }

    [Fact]
    public void Looks_come_often_enough_for_a_PC_that_slept()
    {
        var p = new VpnPause();
        p.Begin(T0);
        Assert.InRange(p.NextLook(At(1)).Value.TotalSeconds, 0.2, 10);
        Assert.InRange(p.NextLook(At(299.95)).Value.TotalSeconds, 0.2, 10);
        Assert.InRange(p.NextLook(At(900)).Value.TotalSeconds, 0.2, 10);
    }
}
