using PearUI.Themes;
using Xunit;

namespace PearUI.Tests;

public class WheelMathTests
{
    [Theory]
    [InlineData(-120, 3, 600, 108)]      // a notch towards you: three lines down
    [InlineData(120, 3, 600, -108)]
    [InlineData(-240, 3, 600, 216)]
    [InlineData(-12, 3, 600, 10.8)]      // a touchpad's small step stays small
    [InlineData(-120, 1, 600, 36)]
    [InlineData(-120, 0, 600, 0)]
    [InlineData(-120, -1, 600, 540)]     // Windows set to one page at a time
    [InlineData(-120, 100, 600, 540)]
    [InlineData(-120, 3, 50, 45)]        // a small list never jumps past anything
    [InlineData(-120, 3, 0, 0)]
    public void Distance(int delta, int lines, double viewport, double pixels) => Assert.Equal(pixels, WheelMath.Distance(delta, lines, viewport), 6);

    [Fact]
    public void Notches_before_the_next_drawing_add_up()
    {
        double? going = null;
        for (int i = 0; i < 15; i++) going = WheelMath.Target(0, going, 108, 5000);   // the drawn place stays 0 all the while
        Assert.Equal(15 * 108, going);
        Assert.Equal(1000, WheelMath.Target(0, 950, 108, 1000));
        Assert.Equal(0, WheelMath.Target(50, null, -108, 1000));
        Assert.Equal(0, WheelMath.Target(0, null, 108, -5));
    }

    [Fact]
    public void Lists_move_by_whole_rows_and_keep_what_is_left()
    {
        double rest = 0;
        Assert.Equal(3, WheelMath.Rows(-120, 3, 20, ref rest));
        Assert.Equal(-3, WheelMath.Rows(120, 3, 20, ref rest));
        Assert.Equal(19, WheelMath.Rows(-120, -1, 20, ref rest));
        Assert.Equal(1, WheelMath.Rows(-120, 3, 1, ref rest));
        Assert.Equal(3, Enumerable.Range(0, 10).Sum(_ => WheelMath.Rows(-12, 3, 20, ref rest)));   // a touchpad: ten small steps are one notch
        rest = 0.9;
        Assert.Equal(0, WheelMath.Rows(12, 3, 20, ref rest));      // turned round: starts anew
        Assert.Equal(-0.3, rest, 6);
    }

    [Fact]
    public void At_the_end_the_wheel_is_for_the_page_around_it()
    {
        Assert.True(WheelMath.CanMove(0, null, 108, 1000));
        Assert.False(WheelMath.CanMove(0, null, -108, 1000));
        Assert.False(WheelMath.CanMove(1000, null, 108, 1000));
        Assert.False(WheelMath.CanMove(300, 1000, 108, 1000));   // on its way there already
        Assert.True(WheelMath.CanMove(1000, null, -108, 1000));
        Assert.False(WheelMath.CanMove(0, null, 108, 0));
    }
}
