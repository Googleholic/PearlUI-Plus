using PearUI.Tiling;
using Xunit;

namespace PearUI.Tests;

/// <summary>The tiler against a pretend Windows: windows that are slow, refuse, have a minimum size, or move by themselves.</summary>
public class TileManagerTests
{
    private static readonly Guid One = new("11111111-1111-1111-1111-111111111111"), Two = new("22222222-2222-2222-2222-222222222222");
    private static readonly TileSpot Wide1 = new(One, "wide"), Tall1 = new(One, "tall"), Wide2 = new(Two, "wide");

    private sealed class Win
    {
        public long Id;
        public TileRect Frame, Normal;
        public Guid Desktop = One;
        public bool Minimized, Maximized, FullScreen, CanTile = true, Small, Elevated, Hung, Silent;
        public int MinW, MinH;
        public int Delay = 20;
        public (TileRect To, long At)? Coming;
        public TileRect? Stubborn;      // goes back here by itself
        public int Asked;
    }

    private sealed class Fake : ITileHost
    {
        public readonly List<Win> All = new();      // front first
        public List<TileScreen> Displays = new()
        {
            new("wide", new(0, 0, 5120, 1440), new(0, 32, 5120, 1330), 1),
            new("tall", new(5120, 0, 2160, 3840), new(5120, 48, 2160, 3700), 1.5),
        };
        public long Now { get; set; } = 100_000;
        public Guid Desktop { get; set; } = One;
        public bool Paused { get; set; }
        public bool MouseDown { get; set; }
        public long Focused => All.FirstOrDefault(w => !w.Minimized && w.Desktop == Desktop)?.Id ?? 0;
        public int Batches;

        public IReadOnlyList<TileScreen> Screens() => Displays;
        public Win this[long id] => All.First(w => w.Id == id);

        private string ScreenAt(TileRect f) =>
            (Displays.FirstOrDefault(s => s.Bounds.Contains(f.X + f.W / 2, f.Y + f.H / 2)) ?? Displays[0]).Id;

        public IReadOnlyList<TileWindow> Windows() => All.Select(w => new TileWindow(w.Id, w.Maximized ? w.Normal : w.Frame, ScreenAt(w.Frame), w.Desktop)
        {
            CanTile = w.CanTile, Small = w.Small, Minimized = w.Minimized, Maximized = w.Maximized, FullScreen = w.FullScreen,
            Cloaked = w.Desktop != Desktop && w.Desktop != Guid.Empty,
        }).ToList();

        public bool TryFrame(long id, out TileRect f)
        {
            var w = All.FirstOrDefault(x => x.Id == id);
            f = w?.Frame ?? default;
            return w is { Minimized: false };
        }

        public bool WrongDesktop;       // a window of another desktop was maximised: that would take the user there
        // A window can close at any moment: like Windows, these answer for one that is gone too.
        private Win Maybe(long id) => All.FirstOrDefault(w => w.Id == id) ?? new Win();
        public bool IsMaximized(long id) => Maybe(id).Maximized;
        public bool IsHung(long id) => Maybe(id).Hung;
        public TileSize MinSize(long id) => Maybe(id).Silent ? default : new(Maybe(id).MinW, Maybe(id).MinH);

        public IReadOnlyList<long> Place(IReadOnlyList<(long Id, TileRect Frame)> moves)
        {
            Batches++;
            foreach (var (id, f) in moves)
            {
                var w = Maybe(id);
                w.Asked++;
                w.Coming = (f, Now + w.Delay);
            }
            return moves.Where(m => Maybe(m.Id).Elevated).Select(m => m.Id).ToList();
        }

        public void PutBack(long id, TileRect f, bool maximized)
        {
            var w = Maybe(id);
            w.Coming = null;
            WrongDesktop |= maximized && !w.Minimized && w.Desktop != Desktop;
            w.Frame = maximized ? Displays.First(s => s.Id == ScreenAt(f)).Work : f;
            w.Normal = f;
            w.Maximized = maximized;
        }

        public void Step()
        {
            foreach (var w in All)
                if (w.Coming is { } c && Now >= c.At && !w.Hung && !w.Elevated)
                {
                    w.Coming = null;
                    w.Maximized = false;
                    w.Frame = w.Stubborn ?? c.To with { W = Math.Max(c.To.W, w.MinW), H = Math.Max(c.To.H, w.MinH) };
                }
        }
    }

    private readonly Fake _w = new();
    private readonly TileManager _m;

    public TileManagerTests() => _m = new TileManager(_w);

    private Win Open(long id, TileRect? frame = null, Action<Win> with = null)
    {
        var w = new Win { Id = id, Frame = frame ?? new((int)id * 60, 100 + (int)id * 40, 900, 700), Desktop = _w.Desktop };
        with?.Invoke(w);
        _w.All.Insert(0, w);
        _m.Soon();
        return w;
    }

    private void Run(int ms = 3000)
    {
        for (long end = _w.Now + ms; _w.Now < end; _w.Now += 10)
        {
            _w.Step();
            if (_m.Due > 0 && _w.Now >= _m.Due) _m.Tick();
        }
    }

    private void Start(int count, TileSpot spot)
    {
        for (int i = count; i >= 1; i--) Open(i, spot.Screen == "tall" ? new(5200 + i * 20, 200, 900, 700) : null);      // 1 in front
        _m.Set(spot, true);
        Run();
        AssertTiled(spot.Screen, Enumerable.Range(1, count).Select(i => (long)i).ToArray());
    }

    /// <summary>These windows, and only these, fill the screen: each in its place, none over another.</summary>
    private void AssertTiled(string screen, params long[] ids) => AssertTiled(screen, 0, ids);

    /// <param name="off">Pixels a window may be off: the manager leaves one alone that happens to be within 2.</param>
    private void AssertTiled(string screen, int off, long[] ids)
    {
        var s = _w.Displays.First(x => x.Id == screen);
        int gap = (int)(8 * s.Scale);
        var area = s.Work.Deflate(gap);
        var rects = _m.Rects().Where(r => s.Bounds.Contains(r.Value.X + r.Value.W / 2, r.Value.Y + r.Value.H / 2)).ToList();
        Assert.Equal(ids.OrderBy(i => i), rects.Select(r => r.Key).OrderBy(i => i));
        foreach (var (id, r) in rects)
        {
            // In a random day a window that never told its smallest size may use up part of the gap, and no more than that.
            var (w, want) = (_w[id], r);
            if (off > 0 && w.MinW > r.W && w.MinW <= r.W + gap) want = want with { W = w.MinW };
            if (off > 0 && w.MinH > r.H && w.MinH <= r.H + gap) want = want with { H = w.MinH };
            Assert.True(w.Frame.Near(want, off), $"{id}: {w.Frame} is not {want}, smallest {w.MinW}x{w.MinH}");
        }
        var frames = rects.Select(r => r.Value).ToList();
        for (int i = 0; i < frames.Count; i++) for (int j = 0; j < i; j++) Assert.False(frames[i].Overlaps(frames[j]));
        if (frames.Count == 0) return;
        Assert.Equal(area, new TileRect(frames.Min(f => f.X), frames.Min(f => f.Y), frames.Max(f => f.Right) - frames.Min(f => f.X), frames.Max(f => f.Bottom) - frames.Min(f => f.Y)));
    }

    private Dictionary<long, TileRect> Frames() => _w.All.ToDictionary(w => w.Id, w => w.Frame);

    [Fact]
    public void Off_until_asked()
    {
        Open(1); Open(2);
        Run();
        Assert.Equal(0, _w.Batches);
        Assert.Equal(0, _m.Due);
    }

    [Fact]
    public void On_tiles_and_off_puts_everything_back()
    {
        for (int i = 1; i <= 4; i++) Open(i);
        _w[2].Maximized = true;
        _w[2].Normal = new(300, 300, 800, 600);
        _w[2].Frame = _w.Displays[0].Work;
        var before = Frames();
        _m.Set(Wide1, true);
        Run();
        AssertTiled("wide", 1, 2, 3, 4);
        Assert.False(_w[2].Maximized);
        Assert.Equal(0, _m.Due);                 // and then it rests

        _w[3].Minimized = true;                   // also one that happens to be minimised
        _m.Soon();
        Run();
        AssertTiled("wide", 1, 2, 4);
        _m.Set(Wide1, false);
        Run();
        Assert.Equal(before, Frames());
        Assert.True(_w[2].Maximized);
    }

    [Fact]
    public void All_windows_move_in_one_go()
    {
        Start(5, Wide1);
        _w.Batches = 0;
        Open(6);
        Run();
        Assert.Equal(1, _w.Batches);
    }

    [Fact]
    public void Windows_join_and_leave()
    {
        Start(3, Wide1);
        Open(4);
        Run();
        AssertTiled("wide", 1, 2, 3, 4);
        _w.All.Remove(_w[1]);
        _m.Soon();
        Run();
        AssertTiled("wide", 2, 3, 4);
    }

    [Theory]
    [InlineData(TileStyle.Main)]
    [InlineData(TileStyle.Dwindle)]
    public void Minimised_windows_come_back_to_their_place_in_any_order(TileStyle style)
    {
        _m.SetStyle(Wide1, style);
        Start(5, Wide1);
        var before = Frames();
        foreach (long id in new long[] { 1, 3, 4 }) { _w[id].Minimized = true; _m.Soon(); Run(); }
        AssertTiled("wide", 2, 5);
        foreach (long id in new long[] { 3, 1, 4 }) { _w[id].Minimized = false; _m.Soon(); Run(); }
        Assert.Equal(before, Frames());
    }

    [Fact]
    public void The_portrait_screen_is_its_own_layout()
    {
        Start(3, Tall1);
        Open(10);
        Run();
        AssertTiled("tall", 1, 2, 3);
        Assert.Equal(0, _w[10].Asked);            // the other screen has tiling off
    }

    [Fact]
    public void Floating_kinds_are_left_alone()
    {
        Start(2, Wide1);
        Open(3, with: w => w.CanTile = false);
        Open(4, new(500, 500, 200, 150), w => w.Small = true);
        Open(5, with: w => w.Desktop = Guid.Empty);     // pinned to every desktop
        Run();
        AssertTiled("wide", 1, 2);
        Assert.All(new long[] { 3, 4, 5 }, i => Assert.Equal(0, _w[i].Asked));
    }

    [Fact]
    public void An_elevated_window_is_tried_once_and_then_floats()
    {
        Start(2, Wide1);
        Open(3, with: w => w.Elevated = true);
        Run();
        AssertTiled("wide", 1, 2);
        Open(4);
        Run();
        Assert.Equal(1, _w[3].Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]       // the window does not say so: found out by trying
    public void Minimum_sizes_are_respected(bool silent)
    {
        Start(4, Wide1);
        Open(5, with: w => { w.MinW = 1700; w.MinH = 900; w.Silent = silent; });
        Run();
        AssertTiled("wide", 1, 2, 3, 4, 5);
        Assert.True(_w[5].Frame.W >= 1700 && _w[5].Frame.H >= 900);
    }

    [Fact]
    public void Too_large_for_the_layout_floats_until_there_is_room()
    {
        Start(5, Wide1);      // two in each side stack
        foreach (long id in new long[] { 2, 3, 4, 5 }) _w[id].MinH = 600;
        var late = Open(6, with: w => { w.MinH = 600; w.Silent = true; });
        var place = late.Frame;
        Run();
        AssertTiled("wide", 1, 2, 3, 4, 5);
        Assert.Equal(place, late.Frame);          // back where it opened
        int asked = late.Asked;
        _m.Soon();
        Run();
        Assert.Equal(asked, late.Asked);          // not again and again
        _w.All.Remove(_w[2]);
        _m.Soon();
        Run();
        AssertTiled("wide", 1, 3, 4, 5, 6);
    }

    [Fact]
    public void A_window_that_keeps_moving_away_is_left_alone()
    {
        Start(3, Wide1);
        _w[2].Stubborn = new(700, 300, 640, 480);
        _w[2].Frame = new(700, 300, 640, 480);
        _m.Moved(2, false);
        Run(20_000);
        Assert.InRange(_w[2].Asked, 2, 6);
        AssertTiled("wide", 1, 3);
        Assert.Equal(0, _m.Due);
    }

    [Fact]
    public void A_slow_window_is_not_taken_for_a_large_one()
    {
        Start(3, Wide1);
        Open(4, new(0, 100, 2400, 1300), w => w.Delay = 700);
        Run(5000);
        AssertTiled("wide", 1, 2, 3, 4);
        Assert.True(_w[4].Frame.H < 700);
    }

    [Fact]
    public void A_hung_window_is_waited_for()
    {
        Start(3, Wide1);
        _w[2].Hung = true;
        Open(4);
        Run(20_000);
        Assert.Contains(2L, _m.Tiled);
        _w[2].Hung = false;
        Run(5000);
        AssertTiled("wide", 1, 2, 3, 4);
    }

    private void Drag(long id, TileRect to, int x, int y, bool shift = false, TileRect? then = null)
    {
        _m.DragStarted(id);
        _w.MouseDown = true;
        _w[id].Frame = to;
        _m.Moved(id, false);
        Run(400);
        Assert.Equal(to, _w[id].Frame);           // nothing happens while it is held
        _w.MouseDown = false;
        _m.DragEnded(id, x, y, shift);
        if (then is { } t) { Run(50); _w[id].Frame = t; }
        Run();
    }

    [Fact]
    public void Pulling_an_edge_resizes_the_neighbour()
    {
        Start(3, Wide1);
        var before = Frames();
        var f = before[1];
        Drag(1, f with { W = f.W + 300 }, f.Right + 300, 700);
        AssertTiled("wide", 1, 2, 3);
        Assert.Equal(f.W + 300, _w[1].Frame.W);
        Assert.Equal(before[2].W - 300, _w[2].Frame.W);
        Assert.Equal(before[3], _w[3].Frame);
    }

    [Fact]
    public void Pulling_past_the_neighbours_minimum_snaps_back_to_it()
    {
        Start(2, Wide1);
        _w[2].MinW = 2000; _w[2].Silent = true;
        var f = _w[1].Frame;
        Drag(1, f with { W = f.W + 1500 }, f.Right + 1500, 700);
        AssertTiled("wide", 1, 2);
        Assert.Equal(2000, _w[2].Frame.W);
    }

    [Fact]
    public void Dropping_on_another_tile_swaps_and_elsewhere_returns()
    {
        Start(3, Wide1);
        var before = Frames();
        var two = before[2];
        Drag(1, before[1] with { X = 2000, Y = 300 }, two.X + 50, two.Y + 50);
        Assert.Equal(before[2], _w[1].Frame);
        Assert.Equal(before[1], _w[2].Frame);
        Drag(1, _w[1].Frame with { X = 3000, Y = 300 }, _w[1].Frame.X + 60, 300);
        Assert.Equal(before[2], _w[1].Frame);
    }

    [Fact]
    public void Dropping_on_the_other_screen_joins_its_layout()
    {
        Start(3, Wide1);
        Open(11, new(5300, 300, 900, 700));
        Open(12, new(5300, 900, 900, 700));
        _m.Set(Tall1, true);
        Run();
        AssertTiled("tall", 11, 12);
        var top = _w[12].Frame;
        Drag(1, new(4400, 100, 1600, 900), top.X + 40, top.Y + 20);      // most of it still on the old screen
        AssertTiled("wide", 2, 3);
        AssertTiled("tall", 1, 11, 12);
        Assert.Equal(top.Y, _w[1].Frame.Y);       // where it was dropped

        _m.Set(Tall1, false);                      // and it goes back to a place on the screen it is on now
        Run();
        Assert.True(_w.Displays[1].Work.Contains(_w[1].Frame.X, _w[1].Frame.Y));
    }

    [Fact]
    public void Dropping_on_a_screen_without_tiling_stays_there()
    {
        Start(3, Wide1);
        Drag(1, new(5400, 500, 1000, 800), 5800, 520);
        AssertTiled("wide", 2, 3);
        Assert.Equal(new TileRect(5400, 500, 1000, 800), _w[1].Frame);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]      // FancyZones set to snap without Shift: noticed because the window moved after the drop
    public void FancyZones_wins(bool shift)
    {
        Start(3, Wide1);
        var zone = new TileRect(1700, 40, 1700, 1300);
        Drag(1, _w[1].Frame with { X = 1900, Y = 200 }, 2000, 210, shift, then: zone);
        AssertTiled("wide", 2, 3);
        Assert.Equal(zone, _w[1].Frame);
        _m.ToggleFloat(1);
        Run();
        AssertTiled("wide", 1, 2, 3);
    }

    [Fact]
    public void Win_and_an_arrow_floats()
    {
        Start(3, Wide1);
        _w[2].Frame = new(0, 32, 2560, 1330);
        _m.Moved(2, windowsKey: true);
        Run();
        AssertTiled("wide", 1, 3);
        Assert.Equal(2560, _w[2].Frame.W);
    }

    [Fact]
    public void Maximising_a_tile_keeps_its_place()
    {
        Start(3, Wide1);
        var f = _w[2].Frame;
        _w[2].Maximized = true;
        _w[2].Normal = f;
        _w[2].Frame = _w.Displays[0].Work;
        _m.Moved(2, true);
        Run();
        Assert.True(_w[2].Maximized);
        Open(4);
        Run();
        Assert.True(_w[2].Maximized);
        _w[2].Maximized = false;
        _w[2].Frame = f;
        _m.Moved(2, false);
        Run();
        AssertTiled("wide", 1, 2, 3, 4);
    }

    [Fact]
    public void Commands()
    {
        Start(3, Wide1);                          // 3 left, 1 middle, 2 right
        Assert.Equal(2, _m.Neighbour(1, TileSide.Right));
        Assert.Equal(3, _m.Neighbour(1, TileSide.Left));
        var before = Frames();
        _m.Swap(1, TileSide.Left);
        Run();
        Assert.Equal(before[3], _w[1].Frame);
        _m.MakeMain(1);
        Run();
        Assert.Equal(before, Frames());
        _m.Grow(1, 1);
        Run();
        Assert.True(_w[1].Frame.W > before[1].W + 100);
        AssertTiled("wide", 1, 2, 3);
        _m.Grow(1, -1);
        Run();
        Assert.InRange(_w[1].Frame.W, before[1].W - 2, before[1].W + 2);
        _m.SetStyle(Wide1, TileStyle.Dwindle);
        Run();
        AssertTiled("wide", 1, 2, 3);
        _m.ToggleFloat(2);
        Run();
        AssertTiled("wide", 1, 3);
        Assert.Equal(new TileRect(120, 180, 900, 700), _w[2].Frame);
    }

    [Fact]
    public void Swapping_across_screens()
    {
        Start(2, Wide1);
        Open(11, new(5300, 300, 900, 700));
        _m.Set(Tall1, true);
        Run();
        Assert.Equal(11, _m.Neighbour(2, TileSide.Right));
        _m.Swap(2, TileSide.Right);
        Run();
        AssertTiled("wide", 1, 11);
        AssertTiled("tall", 2);
    }

    [Fact]
    public void Each_desktop_has_its_own_and_switching_changes_nothing()
    {
        Start(3, Wide1);
        _w.Desktop = Two;
        Open(21); Open(22);
        _m.Soon();
        Run();
        Assert.Equal(0, _w[21].Asked);            // off on the second desktop
        _m.Set(Wide2, true);
        Run();
        AssertTiled("wide", 21, 22);
        var all = Frames();
        _w.Batches = 0;
        for (int i = 0; i < 3; i++) { _w.Desktop = One; _m.Soon(); Run(300); _w.Desktop = Two; _m.Soon(); Run(300); }
        Assert.Equal(0, _w.Batches);
        Assert.Equal(all, Frames());

        _w[21].Desktop = One;                     // moved to the first desktop
        _m.Soon();
        Run();
        AssertTiled("wide", 22);
        _w.Desktop = One;
        _m.Soon();
        Run();
        AssertTiled("wide", 1, 2, 3, 21);
    }

    // ---------- windows that go to another desktop ----------

    private void MoveTo(long id, Guid desktop)
    {
        _w[id].Desktop = desktop;
        _m.Soon();
        Run();
    }

    private void GoTo(Guid desktop)
    {
        _w.Desktop = desktop;
        _m.Soon();
        Run();
    }

    /// <summary>Windows 1 and 2 as tiles on the first desktop. Returns where the second was.</summary>
    private TileRect Two_tiles(bool tiledThere = false, bool maximized = false)
    {
        var two = Open(2, with: w => { w.Normal = w.Frame; w.Maximized = maximized; }).Frame;
        Open(1);
        _m.Set(Wide1, true);
        if (tiledThere) _m.Load(new[] { (Wide2, TileStyle.Main) });
        Run();
        Assert.NotEqual(two, _w[2].Frame);
        Assert.False(_w[2].Maximized);
        return two;
    }

    [Fact]
    public void Where_tiling_is_off_it_gets_its_old_size_back()
    {
        var two = Two_tiles();
        MoveTo(2, Two);
        Assert.Equal(two, _w[2].Frame);
        AssertTiled("wide", 1);
        Assert.DoesNotContain(_m.Origins(), o => o.Id == 2);
    }

    [Fact]
    public void Also_when_it_left_a_desktop_that_is_not_in_front()
    {
        var two = Two_tiles();
        GoTo(Two);
        MoveTo(2, Two);
        Assert.Equal(two, _w[2].Frame);
    }

    [Fact]
    public void A_minimised_one_stays_minimised_and_comes_up_in_its_old_size()
    {
        var two = Two_tiles();
        _w[2].Minimized = true;
        _m.Soon();
        Run();
        MoveTo(2, Two);
        Assert.Equal(two, _w[2].Frame);
        Assert.True(_w[2].Minimized);
    }

    [Fact]
    public void Where_tiling_is_on_it_becomes_a_tile_and_still_knows_its_old_size()
    {
        var two = Two_tiles(tiledThere: true);
        MoveTo(2, Two);
        Assert.NotEqual(two, _w[2].Frame);
        GoTo(Two);
        AssertTiled("wide", 2);
        _m.Set(Wide2, false);
        Run();
        Assert.Equal(two, _w[2].Frame);
    }

    [Fact]
    public void It_went_on_before_it_became_a_tile_there()
    {
        var two = Two_tiles(tiledThere: true);
        MoveTo(2, Two);
        MoveTo(2, Guid.NewGuid());
        Assert.Equal(two, _w[2].Frame);
    }

    [Fact]
    public void Tiling_went_off_there_before_it_became_a_tile()
    {
        var two = Two_tiles(tiledThere: true);
        MoveTo(2, Two);
        _m.Set(Wide2, false);
        Run();
        Assert.Equal(two, _w[2].Frame);
    }

    [Fact]
    public void It_is_maximised_again_only_once_its_desktop_is_in_front()
    {
        var two = Two_tiles(maximized: true);
        MoveTo(2, Two);
        Assert.Equal(two, _w[2].Frame);
        Assert.False(_w[2].Maximized);
        GoTo(Two);
        Assert.True(_w[2].Maximized);
        Assert.Equal(two, _w[2].Normal);
        Assert.False(_w.WrongDesktop);
    }

    [Fact]
    public void Back_before_that_it_still_knows_it_was_maximised()
    {
        Two_tiles(maximized: true);
        MoveTo(2, Two);
        MoveTo(2, One);
        AssertTiled("wide", 1, 2);
        _m.Set(Wide1, false);
        Run();
        Assert.True(_w[2].Maximized);
    }

    [Fact]
    public void Nothing_is_put_back_while_Windows_does_not_say_where_it_is()
    {
        Two_tiles();
        var tile = _w[2].Frame;
        _m.LoadOrigin(2, new(10, 20, 300, 400), false, _w.Displays[0]);
        MoveTo(2, Guid.Empty);
        Assert.Equal(tile, _w[2].Frame);
        Assert.Contains(_m.Origins(), o => o.Id == 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_closed_desktop_gives_its_windows_back(bool tiledHere)
    {
        var before = new[] { Open(1).Frame, Open(2).Frame };
        _m.Set(Wide1, true);
        if (tiledHere) _m.Load(new[] { (Wide2, TileStyle.Main) });
        Run();
        foreach (var w in _w.All) w.Desktop = Two;
        _w.Desktop = Two;
        _m.Closed(new[] { Wide1 });
        Run();
        Assert.Equal(tiledHere, _m.AnyOn);
        if (tiledHere)
        {
            AssertTiled("wide", 1, 2);
            _m.Set(Wide2, false);
            Run();
        }
        Assert.Equal(before, new[] { _w[1].Frame, _w[2].Frame });
        Assert.Empty(_m.Origins());
        Assert.Equal(0, _m.Due);
    }

    [Fact]
    public void After_a_crash_the_old_places_are_still_known()
    {
        var before = new[] { Open(1).Frame, Open(2).Frame, Open(3).Frame };
        int version = _m.OriginsVersion;
        _m.Set(Wide1, true);
        Run();
        Assert.NotEqual(version, _m.OriginsVersion);      // what gets the file written
        version = _m.OriginsVersion;
        _m.Grow(1, 1);
        Run();
        Assert.Equal(version, _m.OriginsVersion);

        _w[3].Desktop = Two;                              // while PearUI was not there
        var m = new TileManager(_w);
        foreach (var o in _m.Origins()) m.LoadOrigin(o.Id, o.Frame, o.Maximized, o.Screen);
        m.Load(new[] { (Wide1, TileStyle.Main) });
        void Go() { for (long end = _w.Now + 3000; _w.Now < end; _w.Now += 10) { _w.Step(); if (m.Due > 0 && _w.Now >= m.Due) m.Tick(); } }
        Go();
        Assert.Equal(new long[] { 1, 2 }, m.Tiled.OrderBy(i => i));
        Assert.Equal(before[2], _w[3].Frame);
        m.Set(Wide1, false);
        Go();
        Assert.Equal(before, new[] { _w[1].Frame, _w[2].Frame, _w[3].Frame });
    }

    [Fact]
    public void Nothing_moves_while_a_game_is_in_front()
    {
        Start(3, Wide1);
        _w.Batches = 0;
        _w.Paused = true;
        Open(4);
        Run();
        Assert.Equal(0, _w.Batches);
        Assert.Equal(0, _m.Due);                  // not even looking
        _w.Paused = false;
        _m.Soon();
        Run();
        AssertTiled("wide", 1, 2, 3, 4);
    }

    [Fact]
    public void A_full_screen_tile_is_not_touched()
    {
        Start(3, Wide1);
        _w[2].FullScreen = true;
        _w[2].Frame = _w.Displays[0].Bounds;
        Open(4);
        Run();
        Assert.Equal(_w.Displays[0].Bounds, _w[2].Frame);
    }

    [Fact]
    public void The_work_area_and_the_gap_are_followed()
    {
        Start(3, Wide1);
        _w.Displays[0] = _w.Displays[0] with { Work = new(0, 32, 5120, 1400) };      // the Dock hides
        _m.Soon();
        Run();
        AssertTiled("wide", 1, 2, 3);
        _m.Gap = 20;
        _m.SettingsChanged();
        Run();
        Assert.Equal(20, _w[3].Frame.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]       // the windows are minimised before Windows says that the screens changed
    public void A_screen_that_sleeps_comes_back_as_it_was(bool early)
    {
        Start(5, Wide1);
        Open(11, new(5300, 300, 900, 700));
        Open(12, new(5300, 900, 900, 700));
        _m.Set(Tall1, true);
        Run();
        _m.Swap(1, TileSide.Left);
        _m.Grow(2, 1);
        Run(6000);
        var before = Frames();

        // The ultrawide goes: Windows minimises four of its windows and throws one on the other screen.
        var screens = _w.Displays.ToList();
        void Asleep()
        {
            foreach (long id in new long[] { 1, 2, 3, 4 }) _w[id].Minimized = true;
            _w[5].Frame = new(5200, 100, 1200, 900);
        }
        if (early) { Asleep(); _m.Soon(); Run(100); _w.Displays.RemoveAt(0); Run(100); }
        else { _w.Displays.RemoveAt(0); Asleep(); }
        _m.DisplaysChanged();
        Run(60_000);
        AssertTiled("tall", 5, 11, 12);           // it makes do with what there is

        // It wakes; the windows come back one at a time, anywhere.
        _w.Displays = screens;
        _m.DisplaysChanged();
        Run(1000);
        foreach (long id in new long[] { 3, 1, 4, 2 })
        {
            _w[id].Minimized = false;
            _w[id].Frame = new(100, 100, 1000, 700);
            _m.Soon();
            Run(1500);
        }
        Run(15_000);
        Assert.Equal(before, Frames());
        Assert.Equal(0, _m.Due);
    }

    [Fact]
    public void After_a_wake_windows_that_stay_away_give_up_their_place()
    {
        Start(4, Wide1);
        Run(5000);
        _m.DisplaysChanged();
        _w[2].Minimized = true;
        Run(5000);
        Assert.Equal(3, _m.Rects().Count(r => r.Key != 2));
        Run(15_000);
        AssertTiled("wide", 1, 3, 4);
        Assert.Equal(0, _m.Due);
    }

    [Fact]
    public void Other_desktops_are_put_back_when_they_are_visited()
    {
        Start(4, Wide1);
        Run(5000);
        var before = Frames();
        _w.Desktop = Two;
        _m.Soon();
        Run();
        _m.DisplaysChanged();
        foreach (long id in new long[] { 1, 2, 3, 4 }) _w[id].Frame = new(5300, 400, 800, 600);     // all on the other screen
        Run(60_000);
        _w.Desktop = One;
        _m.Soon();
        Run();
        Assert.Equal(before, Frames());
    }

    /// <summary>Anything at all, in any order: it always comes to rest, and what is tiled is where it should be.</summary>
    [Fact]
    public void Random_days_always_settle()
    {
        int tiled = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var t = new TileManagerTests();
            try { tiled += t.RandomDay(new Random(seed)); } catch (Exception e) { throw new Exception("seed " + seed, e); }
        }
        Assert.True(tiled > 0, "Nothing was tiled at the end of any day.");   // each day only checks the windows the manager says it tiles
    }

    /// <summary>Gives how many windows were tiled at the end.</summary>
    private int RandomDay(Random r)
    {
        long next = 1;
        _m.Set(Wide1, true);
        _m.Set(Tall1, true);
        var screens = _w.Displays.ToList();
        for (int step = 0; step < 60; step++)
        {
            var any = _w.All.Count > 0 ? _w.All[r.Next(_w.All.Count)] : null;
            bool visible = any is { Minimized: false } && any.Desktop == _w.Desktop;
            switch (r.Next(16))
            {
                case 0: case 1: case 2:
                    Open(next++, new(r.Next(6800), r.Next(900), 500 + r.Next(900), 400 + r.Next(500)), w =>
                    {
                        w.MinW = r.Next(1200); w.MinH = r.Next(700); w.Silent = r.Next(2) == 0; w.Delay = r.Next(400); w.Elevated = r.Next(10) == 0;
                    });
                    break;
                case 3: if (any != null) _w.All.Remove(any); break;
                case 4: if (any != null) any.Minimized = !any.Minimized; break;
                case 5: _w.Desktop = _w.Desktop == One ? Two : One; break;
                case 6: if (any != null) _m.ToggleFloat(any.Id); break;
                case 7: if (visible) _m.Swap(any.Id, (TileSide)r.Next(4)); break;
                case 8: if (visible) _m.Grow(any.Id, r.Next(2) * 2 - 1); break;
                case 9: _m.SetStyle(r.Next(2) == 0 ? Wide1 : Tall1, (TileStyle)r.Next(2)); break;
                case 10: _m.Set(Wide2, !_m.On.ContainsKey(Wide2)); break;
                case 11:
                    if (visible)
                    {
                        _m.DragStarted(any.Id);
                        any.Frame = any.Frame with { X = r.Next(6000), Y = r.Next(1000) };
                        _m.DragEnded(any.Id, r.Next(7000), r.Next(1400), r.Next(4) == 0);
                    }
                    break;
                case 12:
                    _w.Displays = _w.Displays.Count == 2 ? new() { screens[r.Next(2)] } : screens.ToList();
                    _m.DisplaysChanged();
                    break;
                case 14: if (any != null) any.Desktop = any.Desktop == One ? Two : One; break;
                case 15:
                    if (r.Next(3) > 0 || !_m.On.ContainsKey(Wide2)) break;
                    foreach (var w in _w.All) if (w.Desktop == Two) w.Desktop = One;
                    _w.Desktop = One;
                    _m.Closed(new[] { Wide2 });
                    break;
                case 13: if (visible) { any.Frame = any.Frame with { W = any.Frame.W + 90, X = any.Frame.X + 70 }; _m.Moved(any.Id, r.Next(2) == 0); } break;
            }
            _m.Soon();
            Run(r.Next(3) == 0 ? 30 : 1500);
        }
        Run(60_000);
        Assert.Equal(0, _m.Due);
        Assert.False(_w.WrongDesktop);
        int tiled = 0;
        foreach (var s in _w.Displays)
        {
            if (!_m.On.ContainsKey(new(_w.Desktop, s.Id))) continue;
            var ids = _m.Rects().Where(x => s.Bounds.Contains(x.Value.X + x.Value.W / 2, x.Value.Y + x.Value.H / 2)).Select(x => x.Key).ToArray();
            AssertTiled(s.Id, 2, ids);
            tiled += ids.Length;
        }
        return tiled;
    }
}
