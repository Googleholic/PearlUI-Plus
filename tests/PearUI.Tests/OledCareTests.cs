using PearUI.Shell;
using Xunit;

namespace PearUI.Tests;

public class OledCareTests
{
    [Fact]
    public void Shifts_go_a_pixel_at_a_time_and_stay_close()
    {
        for (int i = 0; i < OledCarePlan.Steps * 2; i++)
        {
            var (x, y) = OledCarePlan.Shift(i);
            var (nx, ny) = OledCarePlan.Shift(i + 1);
            Assert.InRange(Math.Abs(nx - x), 0, 1);
            Assert.InRange(Math.Abs(ny - y), 0, 1);
            Assert.True((nx, ny) != (x, y));
            Assert.InRange(x, -2, 2);
            Assert.InRange(y, -1, 1);
        }
    }

    [Fact]
    public void Shifts_do_not_lean_to_one_side()
    {
        var all = Enumerable.Range(0, OledCarePlan.Steps).Select(OledCarePlan.Shift).ToList();
        Assert.InRange(all.Average(p => p.X), -0.25, 0.25);
        Assert.InRange(all.Average(p => p.Y), -0.25, 0.25);
        Assert.Equal((0, 0), OledCarePlan.Shift(0));   // switched off: exactly in place
    }

    [Fact]
    public void Any_step_has_a_place()
    {
        OledCarePlan.Shift(int.MaxValue);
        OledCarePlan.Shift(int.MinValue);
        OledCarePlan.Shift(-1);
    }

    [Theory]
    [InlineData(0, 0, 300)]       // just used: the whole time
    [InlineData(200, 0, 100)]     // the rest of it
    [InlineData(300, 0, 1)]
    [InlineData(9999, 0, 1)]
    [InlineData(0, 590, 10)]      // a shift comes first
    [InlineData(0, 700, 1)]
    public void One_timer_for_whatever_comes_first(int idle, int sinceShift, int wait) =>
        Assert.Equal(TimeSpan.FromSeconds(wait), OledCarePlan.Next(TimeSpan.FromSeconds(idle), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(sinceShift)));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(5, 5)]
    [InlineData(100000, 60)]
    public void Limit_stays_sensible(int set, int minutes) => Assert.Equal(TimeSpan.FromMinutes(minutes), OledCarePlan.Limit(set));

    [Theory]
    [InlineData(false, false, "vlc", false)]
    [InlineData(true, false, "vlc", true)]
    [InlineData(true, true, "Spotify.exe", false)]
    [InlineData(true, true, "Brave", true)]
    [InlineData(true, true, "MSEdge", true)]
    [InlineData(true, true, null, false)]
    public void Music_is_not_a_video_but_a_browser_may_be(bool playing, bool music, string app, bool video) => Assert.Equal(video, OledCarePlan.IsVideo(playing, music, app));
}
