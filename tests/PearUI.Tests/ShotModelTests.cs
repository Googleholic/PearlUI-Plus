using PearUI.Screenshots;
using Xunit;

namespace PearUI.Tests;

public class ShotModelTests
{
    private static (double, double) Measure(ShotMark m) => (m.Text.Length * 10, 20);
    private static ShotMark Mark(ShotTool tool, double x1, double y1, double x2, double y2, double size = 4) => new(tool, new[] { new Dot(x1, y1), new Dot(x2, y2) }, 0xFFFF0000, size);
    private static ShotMark StepAt(double x, double y) => new(ShotTool.Step, new[] { new Dot(x, y) }, 0xFFFF0000, 15);

    [Fact]
    public void A_box_dragged_in_any_direction_is_the_same_box() =>
        Assert.Equal(new Area(10, 20, 30, 40), Area.Between(new Dot(40, 60), new Dot(10, 20)));

    [Fact]
    public void Snapping_never_loses_a_pixel() => Assert.Equal(new Area(10, 20, 31, 41), new Area(10.4, 20.6, 30.2, 40.1).Snapped());

    [Fact]
    public void Undo_and_redo_go_through_every_step()
    {
        var e = new ShotEdits(200, 100);
        var a = Mark(ShotTool.Box, 10, 10, 50, 50);
        e.Add(a);
        e.Replace(a, a.Moved(5, 5));
        Assert.True(e.CropTo(new Area(0, 0, 100, 50)));
        e.Undo();
        Assert.Equal(200, e.Crop.W);
        Assert.Equal(new Dot(15, 15), e.Marks[0].From);
        e.Undo();
        Assert.Equal(new Dot(10, 10), e.Marks[0].From);
        e.Undo();
        Assert.Empty(e.Marks);
        Assert.False(e.CanUndo);
        e.Redo(); e.Redo(); e.Redo();
        Assert.Equal(new Area(0, 0, 100, 50), e.Crop);
        Assert.False(e.CanRedo);
    }

    [Fact]
    public void A_new_mark_ends_the_redo_list()
    {
        var e = new ShotEdits(200, 100);
        e.Add(StepAt(10, 10));
        e.Undo();
        e.Add(StepAt(20, 20));
        Assert.False(e.CanRedo);
    }

    [Fact]
    public void Undoing_everything_leaves_nothing_to_save()
    {
        var e = new ShotEdits(200, 100);
        Assert.False(e.Unsaved);
        e.Add(StepAt(10, 10));
        Assert.True(e.Unsaved);
        e.Undo();
        Assert.False(e.Unsaved);
        e.Redo();
        e.MarkSaved();
        Assert.False(e.Unsaved);
        e.Undo();
        Assert.True(e.Unsaved);
    }

    [Fact]
    public void What_is_marked_while_it_is_being_saved_stays_unsaved()
    {
        var e = new ShotEdits(200, 100);
        e.Add(StepAt(10, 10));
        object moment = e.Moment;   // the saving starts here
        e.Add(StepAt(20, 20));
        e.MarkSaved(moment);
        Assert.True(e.Unsaved);
        e.Undo();                   // back to what is in the file
        Assert.False(e.Unsaved);
    }

    [Fact]
    public void Crops_stay_inside_the_last_one_and_tiny_ones_are_ignored()
    {
        var e = new ShotEdits(200, 100);
        Assert.True(e.CropTo(new Area(50, 20, 500, 500)));
        Assert.Equal(new Area(50, 20, 150, 80), e.Crop);
        Assert.False(e.CropTo(new Area(60, 30, 5, 40)));
        Assert.False(e.CropTo(new Area(0, 0, 200, 100)));
        Assert.Equal(new Area(50, 20, 150, 80), e.Crop);
    }

    [Fact]
    public void Taking_a_step_away_renumbers_the_rest()
    {
        var e = new ShotEdits(200, 100);
        var (a, b, c) = (StepAt(10, 10), StepAt(50, 10), StepAt(90, 10));
        e.Add(a); e.Add(Mark(ShotTool.Box, 0, 0, 5, 5)); e.Add(b); e.Add(c);
        Assert.Equal(3, e.StepNumber(c));
        e.Remove(b);
        Assert.Equal(2, e.StepNumber(c));
    }

    [Fact]
    public void The_top_mark_is_the_one_clicked()
    {
        var e = new ShotEdits(200, 100);
        var below = Mark(ShotTool.Highlight, 0, 0, 100, 100);
        var above = Mark(ShotTool.Highlight, 50, 50, 150, 100);
        e.Add(below); e.Add(above);
        Assert.Same(above, e.At(new Dot(75, 75), 2, Measure));
        Assert.Same(below, e.At(new Dot(20, 20), 2, Measure));
        Assert.Null(e.At(new Dot(190, 10), 2, Measure));
    }

    [Fact]
    public void Lines_are_clicked_on_the_line_and_boxes_on_the_edge()
    {
        Assert.True(Mark(ShotTool.Arrow, 0, 0, 100, 100).Hit(new Dot(52, 50), 3, Measure));
        Assert.False(Mark(ShotTool.Arrow, 0, 0, 100, 100).Hit(new Dot(90, 10), 3, Measure));
        Assert.True(Mark(ShotTool.Box, 0, 0, 100, 100).Hit(new Dot(1, 50), 3, Measure));
        Assert.False(Mark(ShotTool.Box, 0, 0, 100, 100).Hit(new Dot(50, 50), 3, Measure));
        Assert.True(new ShotMark(ShotTool.Text, new[] { new Dot(10, 10) }, 0, 20, "hello").Hit(new Dot(55, 20), 3, Measure));
    }

    [Fact]
    public void An_arrow_points_exactly_where_it_was_dragged()
    {
        Assert.Contains(new Dot(100, 40), ShotMath.Arrow(new Dot(10, 10), new Dot(100, 40), 5));
        Assert.All(ShotMath.Arrow(new Dot(10, 10), new Dot(10, 10), 5), p => Assert.False(double.IsNaN(p.X)));
    }

    [Theory]
    [InlineData(300, 20, 1, 16)]     // one line of small text: a single row of squares
    [InlineData(300, 30, 1.5, 24)]   // the same on a larger scale
    [InlineData(900, 700, 1, 100)]
    public void Blur_squares_are_never_smaller_than_a_line_of_text(double w, double h, double scale, int square) => Assert.Equal(square, ShotMath.BlurSquare(w, h, scale));

    [Fact]
    public void Shift_makes_squares_and_straight_lines()
    {
        Assert.Equal(new Dot(50, -50), ShotMath.Straighten(ShotTool.Box, new Dot(0, 0), new Dot(50, -20)));
        var flat = ShotMath.Straighten(ShotTool.Arrow, new Dot(0, 0), new Dot(100, 8));
        Assert.Equal(0, flat.Y, 6);
    }

    [Fact]
    public void A_click_takes_the_front_window_and_only_the_part_on_this_screen()
    {
        var screen = new Area(0, 0, 1000, 800);
        var windows = new[] { new Area(100, 100, 200, 200), new Area(50, 50, 2000, 500) };
        Assert.Equal(new Area(100, 100, 200, 200), ShotTarget.WindowAt(windows, new Dot(150, 150), screen));
        Assert.Equal(new Area(50, 50, 950, 500), ShotTarget.WindowAt(windows, new Dot(400, 400), screen));
        Assert.Null(ShotTarget.WindowAt(windows, new Dot(10, 10), screen));
    }

    [Fact]
    public void Files_are_named_the_way_Windows_names_them() => Assert.Equal("Screenshot 2026-12-12 194530", ShotTarget.FileName(new DateTime(2026, 12, 12, 19, 45, 30)));
}
