using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

public class TileLayoutTests
{
    private static readonly TileRect Wide = new(0, 40, 5120, 1300), Portrait = new(5120, 40, 2160, 3700), Normal = new(0, 0, 2560, 1400);
    private static readonly TileSize None = default;

    private static TileLayout Fill(TileStyle style, int count)
    {
        var l = TileLayout.New(style);
        for (int i = 1; i <= count; i++) l.Insert(i, i - 1);
        return l;
    }

    private static Dictionary<long, TileRect> Rects(TileLayout l, TileRect area, int gap = 8, Func<long, TileSize> min = null)
    {
        var tree = l.Tree(area);
        Assert.True(tree.Arrange(area, gap, min ?? (_ => None)));
        return tree.Windows().ToDictionary(n => n.Id, n => n.Box);
    }

    /// <summary>Inside the area, no overlap, every gap exact: the windows plus the gaps between them make up the whole area.</summary>
    private static void AssertFills(TileNode n, TileRect area, int gap)
    {
        Assert.Equal(area, n.Box);
        if (n.IsWindow) return;
        int at = n.Across ? area.X : area.Y;
        foreach (var c in n.Children)
        {
            var b = c.Box;
            Assert.Equal(at, n.Across ? b.X : b.Y);
            if (n.Across) { Assert.Equal(area.Y, b.Y); Assert.Equal(area.H, b.H); at = b.Right + gap; }
            else { Assert.Equal(area.X, b.X); Assert.Equal(area.W, b.W); at = b.Bottom + gap; }
            AssertFills(c, b, gap);
        }
        Assert.Equal((n.Across ? area.Right : area.Bottom) + gap, at);
    }

    [Fact]
    public void One_window_fills_the_area() => Assert.Equal(Wide, Rects(Fill(TileStyle.Main, 1), Wide)[1]);

    [Fact]
    public void Ultrawide_puts_the_main_window_in_the_middle_with_stacks_both_sides()
    {
        var r = Rects(Fill(TileStyle.Main, 5), Wide);
        Assert.True(r[3].Right < r[1].X && r[1].Right < r[2].X);      // 2 and 4 on the right, 3 and 5 on the left
        Assert.Equal(r[2].X, r[4].X);
        Assert.Equal(r[3].X, r[5].X);
        Assert.InRange(r[1].W, 2545, 2560);
        Assert.InRange(Math.Abs(r[1].X + r[1].W / 2 - (Wide.X + Wide.W / 2)), 0, 2);
    }

    [Fact]
    public void An_ordinary_screen_has_the_main_window_on_the_left_and_the_rest_in_order()
    {
        var r = Rects(Fill(TileStyle.Main, 4), Normal);
        Assert.Equal(Normal.X, r[1].X);
        Assert.Equal(Normal.H, r[1].H);
        Assert.True(r[2].Y < r[3].Y && r[3].Y < r[4].Y);
        Assert.All(new[] { r[2], r[3], r[4] }, x => Assert.True(x.X > r[1].Right));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Portrait_stacks_full_width_rows(int count)
    {
        var r = Rects(Fill(TileStyle.Main, count), Portrait);
        Assert.All(r.Values, x => Assert.Equal(Portrait.W, x.W));
        for (int i = 2; i <= count; i++) Assert.True(r[i].Y > r[i - 1].Y);
        if (count == 2) Assert.InRange(Math.Abs(r[1].H - r[2].H), 0, 1);
    }

    [Fact]
    public void Portrait_puts_two_in_a_row_when_there_are_many()
    {
        var r = Rects(Fill(TileStyle.Main, 8), Portrait);      // main, one whole row, three rows of two
        Assert.Equal(Portrait.W, r[2].W);
        Assert.Equal(r[3].Y, r[4].Y);
        Assert.True(r[3].W < Portrait.W / 2 && r[8].H > 400);
    }

    [Fact]
    public void Dwindle_halves_the_window_in_use_along_its_longer_side()
    {
        var r = Rects(Fill(TileStyle.Dwindle, 3), Normal, gap: 0);
        Assert.Equal(new TileRect(0, 0, 1280, 1400), r[1]);
        Assert.Equal(new TileRect(1280, 0, 1280, 700), r[2]);
        Assert.Equal(new TileRect(1280, 700, 1280, 700), r[3]);

        var l = Fill(TileStyle.Dwindle, 3);
        l.Insert(4, 1);
        r = Rects(l, Normal, gap: 0);
        Assert.Equal(new TileRect(0, 0, 1280, 700), r[1]);
        Assert.Equal(new TileRect(0, 700, 1280, 700), r[4]);
        Assert.Equal(new TileRect(1280, 0, 1280, 700), r[2]);
    }

    [Fact]
    public void Dwindle_gives_the_space_back_and_turns_what_is_left()
    {
        var l = Fill(TileStyle.Dwindle, 3);
        l.Remove(1);
        var r = Rects(l, Normal, gap: 0);
        Assert.Equal(new TileRect(0, 0, 1280, 1400), r[2]);     // side by side, not two flat strips
        Assert.Equal(new TileRect(1280, 0, 1280, 1400), r[3]);
    }

    [Fact]
    public void Dwindle_on_portrait_starts_with_rows()
    {
        var r = Rects(Fill(TileStyle.Dwindle, 2), Portrait);
        Assert.True(r[1].W == Portrait.W && r[2].Y > r[1].Bottom);
    }

    [Theory]
    [InlineData(100, new[] { 1.0, 1, 1 }, new[] { 0, 0, 0 })]
    [InlineData(1001, new[] { 1.0, 2, 4, 8 }, new[] { 1, 1, 1, 1 })]
    [InlineData(1000, new[] { 1.0, 1, 1 }, new[] { 500, 1, 400 })]
    [InlineData(900, new[] { 1.0, 1 }, new[] { 450, 450 })]
    public void Share_adds_up_and_respects_minimums(int total, double[] weights, int[] mins)
    {
        var s = TileNode.Share(total, weights, mins);
        Assert.Equal(total, s.Sum());
        for (int i = 0; i < s.Length; i++) Assert.True(s[i] >= mins[i]);
    }

    [Fact]
    public void A_window_with_a_minimum_gets_it_and_the_others_shrink()
    {
        var r = Rects(Fill(TileStyle.Main, 4), Normal, 8, id => id == 3 ? new(1600, 900) : default);
        Assert.True(r[3].W >= 1600 && r[3].H == 900);
        Assert.Equal(r[2].H, r[4].H);
        Assert.Equal(Normal.W, r[1].W + 8 + r[3].W);
    }

    [Fact]
    public void When_minimums_do_not_fit_the_newest_that_is_enough_leaves()
    {
        var l = Fill(TileStyle.Main, 4);       // three in the stack, 500 high each, does not fit in 1400
        var tree = l.Solve(Normal, 8, id => id == 1 ? default : new(300, 500), new long[] { 4, 3, 2, 1 }, out var dropped);
        Assert.Equal(new long[] { 4 }, dropped);
        AssertFills(tree, Normal, 8);

        l = Fill(TileStyle.Main, 4);           // the newest is not to blame: the giant goes
        l.Solve(Normal, 8, id => id == 2 ? new(3000, 100) : default, new long[] { 4, 3, 2, 1 }, out dropped);
        Assert.Equal(new long[] { 2 }, dropped);
    }

    [Fact]
    public void Pulling_an_edge_moves_the_neighbour_and_nothing_else()
    {
        var l = Fill(TileStyle.Main, 4);
        var before = Rects(l, Normal);
        var tree = l.Tree(Normal);
        tree.Arrange(Normal, 8, _ => None);
        Assert.True(tree.MoveEdge(3, TileSide.Down, 100));
        l.Keep(tree);
        var r = Rects(l, Normal);
        Assert.Equal(before[3].H + 100, r[3].H);
        Assert.Equal(before[4].H - 100, r[4].H);
        Assert.Equal(before[2], r[2]);
        Assert.Equal(before[1], r[1]);

        tree = l.Tree(Normal);
        tree.Arrange(Normal, 8, _ => None);
        Assert.True(tree.MoveEdge(4, TileSide.Left, 200));     // the column's edge: the main window gives way
        l.Keep(tree);
        r = Rects(l, Normal);
        Assert.Equal(before[1].W - 200, r[1].W);
        Assert.Equal(before[3].H + 100, r[3].H);
        Assert.False(l.Tree(Normal).MoveEdge(1, TileSide.Left, 50));   // the edge of the screen
    }

    [Fact]
    public void Pulling_an_edge_stops_at_the_neighbours_minimum()
    {
        var l = Fill(TileStyle.Dwindle, 2);
        var tree = l.Tree(Normal);
        tree.Arrange(Normal, 0, id => id == 2 ? new(1000, 0) : default);
        tree.MoveEdge(1, TileSide.Right, 900);
        l.Keep(tree);
        Assert.Equal(1000, Rects(l, Normal, 0)[2].W);
    }

    [Theory]
    [InlineData(TileStyle.Main)]
    [InlineData(TileStyle.Dwindle)]
    public void Grow_and_shrink(TileStyle style)
    {
        var l = Fill(style, 4);
        int w = Rects(l, Wide)[1].W;
        foreach (int by in new[] { 200, -200, -300 })
        {
            var tree = l.Tree(Wide);
            tree.Arrange(Wide, 8, _ => None);
            Assert.True(tree.Grow(1, by, across: true));
            l.Keep(tree);
            w += by;
            Assert.InRange(Rects(l, Wide)[1].W, w - 1, w + 1);
        }
    }

    [Fact]
    public void Swapping_exchanges_places_and_sizes()
    {
        foreach (var style in new[] { TileStyle.Main, TileStyle.Dwindle })
        {
            var l = Fill(style, 5);
            var before = Rects(l, Wide);
            l.Swap(1, 3);
            var r = Rects(l, Wide);
            Assert.Equal(before[1], r[3]);
            Assert.Equal(before[3], r[1]);
            Assert.Equal(before[5], r[5]);
        }
    }

    [Fact]
    public void Neighbours()
    {
        var r = Rects(Fill(TileStyle.Main, 5), Wide);
        Assert.Equal(2, TileGeometry.Neighbour(new Dictionary<long, TileRect> { [1] = r[1], [2] = r[2], [3] = r[3] }, 1, TileSide.Right));
        Assert.Equal(1, TileGeometry.Neighbour(r, 3, TileSide.Right));
        Assert.Equal(5, TileGeometry.Neighbour(r, 3, TileSide.Down));
        Assert.Equal(0, TileGeometry.Neighbour(r, 3, TileSide.Up));
        Assert.Equal(0, TileGeometry.Neighbour(r, 3, TileSide.Left));
    }

    [Fact]
    public void Drags_are_told_from_resizes()
    {
        var s = new TileRect(100, 100, 800, 600);
        Assert.Equal(new TileDrag(true, 0, 50, 0, 0), TileDrag.Read(s, s with { W = 850 }, 950, 300));
        Assert.Equal(new TileDrag(true, 20, 0, 0, -30), TileDrag.Read(s, new(80, 100, 820, 570), 80, 670));
        Assert.False(TileDrag.Read(s, s with { X = 300 }, 400, 110).Resized);
        Assert.False(TileDrag.Read(s, s with { W = 1500 }, 100, 300).Resized);   // Windows snapped it: the pointer is elsewhere
        Assert.False(TileDrag.Read(s, s, 400, 300).Resized);
    }

    [Fact]
    public void Carrying_a_rectangle_to_another_screen_keeps_it_on_that_screen()
    {
        var r = new TileRect(4000, 900, 1100, 400).Carry(Wide, Portrait);
        Assert.True(r.X >= Portrait.X && r.Right <= Portrait.Right && r.Y >= Portrait.Y && r.Bottom <= Portrait.Bottom);
    }

    /// <summary>Thousands of random histories: whatever happens, the tiles fill the area exactly and respect every minimum.</summary>
    [Theory]
    [InlineData(TileStyle.Main)]
    [InlineData(TileStyle.Dwindle)]
    public void Random_histories_never_leave_holes_or_overlaps(TileStyle style)
    {
        var rnd = new Random(7);
        for (int round = 0; round < 400; round++)
        {
            var l = TileLayout.New(style);
            var mins = new Dictionary<long, TileSize>();
            TileSize Min(long id) => mins.GetValueOrDefault(id);
            int gap = rnd.Next(0, 25);
            long next = 1;
            for (int step = 0; step < 30; step++)
            {
                var area = rnd.Next(4) switch { 0 => Wide, 1 => Portrait, 2 => Normal, _ => new TileRect(-1917, 13, 1917, 1033) }; // odd sizes, negative place
                area = area.Deflate(gap);
                long any = l.Count == 0 ? 0 : l.Ids[rnd.Next(l.Count)];
                int what = rnd.Next(10);
                if (what < 4 || l.Count == 0)
                {
                    mins[next] = rnd.Next(3) == 0 ? new(rnd.Next(1400), rnd.Next(900)) : default;
                    l.Insert(next++, any);
                }
                else if (what < 6) l.Remove(any);
                else if (what == 6) l.Swap(any, l.Ids[rnd.Next(l.Count)]);
                var tree = l.Solve(area, gap, Min, l.Ids.OrderByDescending(i => i).ToList(), out _);
                if (tree == null) { Assert.Equal(0, l.Count); continue; }
                if (what > 6)
                {
                    long id = l.Ids[rnd.Next(l.Count)];
                    if (what == 7) tree.Grow(id, rnd.Next(-400, 400), rnd.Next(2) == 0); else tree.MoveEdge(id, (TileSide)rnd.Next(4), rnd.Next(-400, 400));
                    l.Keep(tree);
                    tree = l.Solve(area, gap, Min, l.Ids.ToList(), out var dropped);
                    Assert.Empty(dropped);
                }
                AssertFills(tree, area, gap);
                Assert.Equal(l.Ids.OrderBy(i => i), tree.Windows().Select(n => n.Id).OrderBy(i => i));
                foreach (var n in tree.Windows()) Assert.True(n.Box.W >= Min(n.Id).W && n.Box.H >= Min(n.Id).H);
            }
        }
    }
}
