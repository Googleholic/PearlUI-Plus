
namespace PearUI.Tiling;

/// <summary>Puts the tiles in their places, checks that they went there, and follows what the user dragged.</summary>
internal sealed partial class TileManager
{
    // ---------- placing ----------

    private TileScreen ScreenOf(Space s) => _screens.FirstOrDefault(x => x.Id == s.Spot.Screen);
    private int GapOn(Space s) => (int)Math.Round(Gap * (ScreenOf(s)?.Scale ?? 1));
    private TileRect? Area(Space s) => ScreenOf(s)?.Work.Deflate(GapOn(s));
    private string Shape(Space s) => Area(s) + ":" + s.Layout.Style + string.Join(",", s.Layout.Ids.OrderBy(i => i));

    private TileSize Min(Space s, long id)
    {
        double scale = ScreenOf(s)?.Scale ?? 1;
        if (!_mins.TryGetValue(id, out var m) || m.Scale != scale) _mins[id] = m = (_host.MinSize(id), scale);
        return m.Size;
    }

    private void SetMin(Space s, long id, int w, int h) => _mins[id] = (new(w, h), ScreenOf(s)?.Scale ?? 1);

    private void ArrangeNow(Space s)
    {
        Arrange(s, _host.Windows().ToDictionary(w => w.Id));
        Remember();
    }

    private void Arrange(Space s, Dictionary<long, TileWindow> windows)
    {
        if (Area(s) is not { } area) return;
        long now = _host.Now;
        while (true)
        {
            var tree = s.Layout.Solve(area, GapOn(s), id => Min(s, id), s.Layout.Ids.OrderByDescending(i => _tiles[i].Age).ToList(), out var dropped);
            foreach (long id in dropped)
            {
                // No room: it floats where it was, until the layout changes.
                _tiles.Remove(id);
                s.NoRoom[id] = Shape(s);
                PutBack(id, ScreenOf(s));
            }
            if (tree == null) return;

            var moves = new List<(long, TileRect)>();
            bool again = false;
            foreach (var n in tree.Windows())
            {
                var t = _tiles[n.Id];
                bool same = t.Want == n.Box;
                t.Want = n.Box;
                if (!same) t.Got = default;
                if (!windows.TryGetValue(n.Id, out var w) || w.Minimized || w.Cloaked || w.FullScreen) continue;
                if (w.Maximized)
                {
                    if (t.Settled && !t.Rough) t.Maximized = true;      // it was a tile already
                    if (t.Maximized) { t.CheckAt = 0; continue; }
                }
                else t.Maximized = false;
                if (same && t.CheckAt > 0) continue;             // on its way there
                if (!w.Maximized && t.CheckAt == 0 && w.Frame.Near(n.Box, Tolerance)) { t.Got = w.Frame; t.Settled = true; t.Rough = false; continue; }
                if (!w.Maximized && same && w.Frame.Near(t.Got, Tolerance)) continue;        // as near as it can get
                // The same place, but the window is not in it any more: it moved itself. That is put right a few times, then it may float.
                if (t.Got.W > 0 && s.RecoverUntil == 0 && !Try(t, now)) { GiveUp(n.Id); again = true; break; }
                Ask(t, w.Frame, now);
                moves.Add((n.Id, n.Box));
            }
            if (moves.Count > 0)
                foreach (long id in _host.Place(moves)) { GiveUp(id); again = true; }
            if (!again) return;
        }
    }

    private static void Ask(Tile t, TileRect frame, long now)
    {
        t.AtAsk = frame;
        t.Looked = 0;
        t.CheckAt = now + SettleMs;
    }

    private static bool Try(Tile t, long now)
    {
        if (t.TriesSince == 0 || now - t.TriesSince > TriesMs) { t.TriesSince = now; t.Tries = 0; }
        return ++t.Tries <= MaxTries;
    }

    private void GiveUp(long id)
    {
        _stuck.Add(id);
        Take(id);
        Lose(id, out _);
    }

    /// <summary>Looks whether the windows that were asked to move did. Some can't be that small: the layout then makes room for them.</summary>
    private void Verify()
    {
        long now = _host.Now;
        var asked = _tiles.Where(t => t.Value.CheckAt > 0 && now >= t.Value.CheckAt).ToList();
        if (_drag != null || _drop != null) { foreach (var (_, t) in asked) t.CheckAt = now + SettleMs; return; }
        if (_host.Paused) { foreach (var (_, t) in asked) t.CheckAt = 0; return; }

        var again = new HashSet<Space>();
        var moves = new List<(long, TileRect)>();
        foreach (var (id, t) in asked)
        {
            t.CheckAt = 0;
            if (!_host.TryFrame(id, out var f)) { Soon(0); continue; }
            if (f.Near(t.Want, Tolerance))
            {
                t.Got = f;
                t.Settled = true;
                if (t.Rough) _mins.Remove(id);       // what it said on the other screen may not hold here
                t.Rough = false;
                continue;
            }
            if (f == t.AtAsk)
            {
                // Nothing yet. An app that hangs gets all the time it needs; the others a little more, before this counts as its answer.
                if (_host.IsHung(id)) { t.CheckAt = now + 2000; continue; }
                if (++t.Looked < Looks) { t.CheckAt = now + SettleMs * t.Looked; continue; }
            }
            // Maximised or full screen in the meantime.
            var screen = ScreenOf(t.Space);
            if (!t.Rough && (_host.IsMaximized(id) || (screen != null && f.W >= screen.Bounds.W && f.H >= screen.Bounds.H))) { Soon(0); continue; }
            if (t.Rough)
            {
                t.Rough = false;
                _mins.Remove(id);
                Ask(t, f, now);
                moves.Add((id, t.Want));
                continue;
            }

            int wider = f.W - t.Want.W, taller = f.H - t.Want.H, gap = Math.Max(Tolerance, GapOn(t.Space));
            bool placed = Math.Abs(f.X - t.Want.X) <= Tolerance && Math.Abs(f.Y - t.Want.Y) <= Tolerance;
            t.Got = f;
            t.Settled = true;
            if (placed && wider <= gap && taller <= gap) continue;      // smaller, or over by less than the gap (terminals size by the letter)
            if (!Try(t, now)) { GiveUp(id); again.Add(t.Space); continue; }
            if (wider > gap || taller > gap)
            {
                var min = Min(t.Space, id);
                SetMin(t.Space, id, wider > gap ? f.W : min.W, taller > gap ? f.H : min.H);
                again.Add(t.Space);
                continue;
            }
            Ask(t, f, now);
            moves.Add((id, t.Want));
        }
        if (moves.Count > 0)
            foreach (long id in _host.Place(moves)) { again.Add(_tiles[id].Space); GiveUp(id); }
        if (again.Count == 0) return;
        var windows = _host.Windows().ToDictionary(w => w.Id);
        foreach (var s in again) Arrange(s, windows);
        Remember();
    }

    // ---------- after a drag ----------

    private void FinishDrop()
    {
        var d = _drop;
        _drop = null;
        Soon(0);
        if (!_tiles.TryGetValue(d.Id, out var t) || !_host.TryFrame(d.Id, out var f) || _host.IsMaximized(d.Id)) return;
        // Put somewhere by FancyZones, or by anything else that moves a window when it is dropped.
        if (d.Shift || !f.Near(d.End, Tolerance)) { Release(d.Id); return; }
        var s = t.Space;
        if (Area(s) is not { } area) return;
        s.RecoverUntil = 0;
        t.Want = t.Got = default;       // what it looks like now is not its answer to the layout: it is placed again in any case
        t.CheckAt = 0;
        t.Tries = 0;

        var drag = TileDrag.Read(d.Start, d.End, d.X, d.Y);
        if (drag.Resized)
        {
            var min = Min(s, d.Id);     // it can be this small after all
            SetMin(s, d.Id, Math.Min(min.W, d.End.W), Math.Min(min.H, d.End.H));
            var tree = s.Layout.Tree(area);
            foreach (var (side, by) in new[] { (TileSide.Left, drag.Left), (TileSide.Right, drag.Right), (TileSide.Up, drag.Up), (TileSide.Down, drag.Down) })
            {
                if (by == 0) continue;
                if (!tree.Arrange(area, GapOn(s), id => Min(s, id))) return;
                if (tree.MoveEdge(d.Id, side, by)) s.Layout.Keep(tree);
            }
            Edited(s);
            return;
        }

        var screen = _screens.FirstOrDefault(x => x.Bounds.Contains(d.X, d.Y));
        if (screen == null) return;
        var spot = new TileSpot(s.Spot.Desktop, screen.Id);
        long under = _tiles.FirstOrDefault(x => x.Key != d.Id && x.Value.Space.Spot == spot && x.Value.Want.Contains(d.X, d.Y)).Key;
        if (spot == s.Spot)
        {
            if (under == 0) return;
            s.Layout.Swap(d.Id, under);
            Edited(s);
            return;
        }
        Take(d.Id);
        Edited(s);
        if (!_on.ContainsKey(spot) || !_spaces.TryGetValue(spot, out var to)) { Lose(d.Id, out _); return; }   // no tiling there: it stays where it was dropped
        to.RecoverUntil = 0;
        to.Layout.Insert(d.Id, under != 0 ? under : to.LastFocus);
        if (under != 0 && to.Layout.Style == TileStyle.Main) to.Layout.Swap(d.Id, under);      // it takes the place it was dropped on
        Edited(to);
        _tiles[d.Id] = new Tile { Space = to, Age = ++_age, Rough = true };
    }
}
