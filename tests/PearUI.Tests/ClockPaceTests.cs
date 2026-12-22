using PearUI.MenuBar;
using Xunit;

namespace PearUI.Tests;

public class ClockPaceTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("  ", true, true)]
    [InlineData("HH:mm", true, false)]      // the user's own format counts, not the setting
    [InlineData("HH:mm:ss", false, true)]
    [InlineData("h:mm 'secs'", false, false)]
    [InlineData("h:mm \\s", false, false)]
    [InlineData("ddd d MMM h:mm tt", false, false)]
    [InlineData("T", false, true)]
    [InlineData("t", false, false)]
    [InlineData("f", false, false)]         // on its own: the long date with a short time
    [InlineData("mm:ff", false, true)]
    public void KnowsWhetherSecondsShow(string format, bool setting, bool expected) => Assert.Equal(expected, ClockPace.HasSeconds(format, setting));

    [Fact]
    public void WaitsForTheNextMinuteOrSecond()
    {
        var at = new DateTime(2026, 3, 4, 10, 20, 45, 250);
        Assert.Equal(14_770, ClockPace.Wait(at, false).TotalMilliseconds);
        Assert.Equal(770, ClockPace.Wait(at, true).TotalMilliseconds);
        var turn = new DateTime(2026, 3, 4, 10, 20, 0);
        Assert.Equal(60_020, ClockPace.Wait(turn, false).TotalMilliseconds);
    }
}
