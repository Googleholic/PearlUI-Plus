
namespace PearUI.Tiling;

/// <summary>Finds out which windows there are and which of them are tiles.</summary>
internal sealed partial class TileManager
{
    // ---------- looking at what there is ----------

    private void Sync()
    {
        _syncAt = 0;
        if (Idle) return;
        long now = _host.Now;
        if (_drag != null)
        {
            if (_host.MouseDown) { Soon(300); return; }
            _drag = null;       // the end of the drag never came (the app closed, say)
        }
        if (_drop != null) { Soon(DropMs); return; }
        if (_moving && _host.MouseDown) { Soon(200); return; }      // dragged by the menu bar, or by a title bar of the program's own
        _moving = false;
        if (_host.Paused)       // the window in front changes when a game ends, and that brings us back here
        {
            foreach (var s in _spaces.Values) if (s.RecoverUntil > 0) s.RecoverUntil = Math.Max(s.RecoverUntil, now + RecoverMs);
            return;
        }

        string screensBefore = _screensId;
        _screens = _host.Screens();
        string screensNow = string.Join("|", _screens.Select(s => s.Id + "@" + s.Bounds).OrderBy(s => s, StringComparer.Ordinal));
        if (!_displaysChanged && screensBefore != "" && screensNow != screensBefore) { DisplaysChanged(); return; }    // before Windows told us
        _screensId = screensNow;

        Guid desktop = _host.Desktop;
        var list = _host.Windows();
        var windows = list.ToDictionary(w => w.Id);
        bool changed = false;
        if (_displaysChanged) { _displaysChanged = false; Recover(); changed = true; }
        Forget(windows);

        var here = new List<Space>();
        foreach (var (spot, style) in _on)
        {
            if (spot.Desktop != desktop || _screens.All(s => s.Id != spot.Screen)) continue;
            if (!_spaces.TryGetValue(spot, out var s)) _spaces[spot] = s = new Space { Spot = spot, Layout = TileLayout.New(style) };
            here.Add(s);
        }

        // Moved to another desktop, by Task View or by a workspace; also from a desktop that is not in front.
        foreach (var s in _spaces.Values)
            foreach (long id in s.Layout.Ids.ToList())
                if (windows.TryGetValue(id, out var w) && w.Desktop != Guid.Empty && w.Desktop != s.Spot.Desktop) { Leave(id); changed = true; }
        foreach (var (id, spot) in _left.ToList())
            if (windows.TryGetValue(id, out var w) && w.Desktop != Guid.Empty && w.Desktop != spot.Desktop) Leave(id);

        // A screen that is gone, and Windows put its windows on another one.
        foreach (var s in _spaces.Values.Where(s => s.Spot.Desktop == desktop && ScreenOf(s) == null))
            foreach (long id in s.Layout.Ids.ToList())
                if (!windows.TryGetValue(id, out var w) || !(w.Minimized || w.Cloaked)) Take(id);

        foreach (var s in here)
        {
            bool recovering = s.RecoverUntil > 0;
            if (recovering && (now >= s.RecoverUntil || s.Layout.Ids.All(id => !windows.TryGetValue(id, out var w) || (!w.Minimized && !w.Cloaked))))
                s.RecoverUntil = 0;

            foreach (long id in s.Layout.Ids.ToList())
            {
                var t = _tiles[id];
                windows.TryGetValue(id, out var w);
                // While Windows is changing desktops the windows are out of sight already, or not yet: what counts is the desktop they are on.
                bool elsewhere = w != null && (w.Desktop != Guid.Empty ? w.Desktop != s.Spot.Desktop : w.Cloaked);
                if (w == null || elsewhere || w.Minimized || !w.CanTile)
                {
                    bool mayReturn = w != null && !elsewhere && w.CanTile;
                    if (mayReturn && s.RecoverUntil > 0) continue;     // its place is kept until it is back
                    if (mayReturn)
                    {
                        _left[id] = s.Spot;
                        if (s.Past.Count < 20) s.Past.Add(s.Layout.Copy());
                    }
                    if (elsewhere) Leave(id); else Take(id);
                    if (w is { CanTile: false } && !elsewhere) PutBack(id, ScreenOf(s));      // its app was put on the list of floating ones
                    changed = true;
                }
                else if (w.Screen != s.Spot.Screen && !recovering && t.CheckAt == 0 && t.Want.W > 0 && !w.Maximized && !w.FullScreen)
                {
                    // It went to another screen by itself, or by Win+Shift+arrow: it belongs there now.
                    Take(id);
                    changed = true;
                }
            }
        }

        SettleAway(windows, desktop);

        foreach (var s in here.Where(s => s.RecoverUntil == 0))
        {
            long near = s.LastFocus;
            foreach (var w in list)
            {
                if (w.Screen != s.Spot.Screen || w.Desktop != s.Spot.Desktop) continue;       // no desktop: it is on all of them, or not known yet
                if (_tiles.ContainsKey(w.Id) || !w.CanTile || w.Minimized || w.Cloaked || w.FullScreen) continue;
                if (_floating.Contains(w.Id) || _stuck.Contains(w.Id) || (w.Small && !_before.ContainsKey(w.Id))) continue;
                if (s.NoRoom.TryGetValue(w.Id, out string then) && then == Shape(s)) continue;
                Join(s, w, near);
                near = w.Id;        // several at once (tiling was just switched on): one after the other
                changed = true;
            }
        }

        foreach (var s in here) Arrange(s, windows);
        if (changed || _edited || _history.Count == 0) Remember();
    }

    /// <summary>Closed windows leave nothing behind.</summary>
    private void Forget(Dictionary<long, TileWindow> windows)
    {
        foreach (long id in _left.Keys.Where(i => !windows.ContainsKey(i)).ToList()) _left.Remove(id);
        foreach (long id in _before.Keys.Where(i => !windows.ContainsKey(i)).ToList()) Lose(id, out _);
        foreach (long id in _maximize.Keys.Where(i => !windows.ContainsKey(i)).ToList()) _maximize.Remove(id);
        _away.RemoveWhere(i => !windows.ContainsKey(i));
        foreach (long id in _mins.Keys.Where(i => !windows.ContainsKey(i)).ToList()) _mins.Remove(id);
        _floating.RemoveWhere(i => !windows.ContainsKey(i));
        _stuck.RemoveWhere(i => !windows.ContainsKey(i));
    }

    private void Join(Space s, TileWindow w, long near)
    {
        // Still to be maximised: that is what it goes back to.
        bool maximize = _maximize.Remove(w.Id, out var old) && !w.Maximized && w.Frame.Near(old, Tolerance);
        if (_before.GetValueOrDefault(w.Id) == null) Keep(w.Id, new(maximize ? old : w.Frame, maximize || w.Maximized, ScreenOf(s)));
        _away.Remove(w.Id);
        // It was only minimised: the layout as it was, without those that are still away, so everything is where it was.
        bool back = _left.Remove(w.Id, out var spot) && spot == s.Spot;
        var then = back ? s.Past.FirstOrDefault(p => p.Has(w.Id) && s.Layout.Ids.All(p.Has))?.Copy() : null;
        if (then != null)
        {
            foreach (long id in then.Ids.ToList()) if (id != w.Id && !s.Layout.Has(id)) then.Remove(id);
            s.Layout = then;
        }
        else s.Layout.Insert(w.Id, near);
        if (!_left.ContainsValue(s.Spot)) s.Past.Clear();
        _tiles[w.Id] = new Tile { Space = s, Age = ++_age, Rough = w.Maximized };
        if (_host.Focused == w.Id) s.LastFocus = w.Id;
    }

    private void Take(long id)
    {
        if (!_tiles.Remove(id, out var t)) return;
        t.Space.Layout.Remove(id);
        if (t.Space.LastFocus == id) t.Space.LastFocus = 0;
    }

    private void PutBack(long id, TileScreen screen)
    {
        if (Lose(id, out var b) && b != null) _host.PutBack(id, FrameOn(b, screen), b.Maximized);
    }

    // The screen it came from may be gone, or it was dragged to this one since.
    private static TileRect FrameOn(Before b, TileScreen screen) =>
        screen != null && b.Screen.Id != screen.Id ? b.Frame.Carry(b.Screen.Work, screen.Work) : b.Frame;

    /// <summary>It is on another desktop now.</summary>
    private void Leave(long id)
    {
        Take(id);
        _left.Remove(id);
        if (_before.GetValueOrDefault(id) != null) _away.Add(id);
    }

    /// <summary>The windows that went to another desktop get their old size back there, unless tiling is on there: then they become tiles.</summary>
    private void SettleAway(Dictionary<long, TileWindow> windows, Guid desktop)
    {
        foreach (var (id, frame) in _maximize.ToList())
        {
            if (!windows.TryGetValue(id, out var w) || w.Desktop != desktop || w.Cloaked || w.Minimized || _on.ContainsKey(new(w.Desktop, w.Screen))) continue;
            _maximize.Remove(id);
            if (!w.Maximized && w.Frame.Near(frame, Tolerance)) _host.PutBack(id, frame, true);     // else it was moved since
        }
        foreach (long id in _away.ToList())
        {
            if (!windows.TryGetValue(id, out var w) || w.FullScreen || (w.Desktop == Guid.Empty && desktop != Guid.Empty)) continue;     // not known yet
            if (_on.ContainsKey(new(w.Desktop, w.Screen))) continue;
            bool here = w.Desktop == desktop || w.Minimized;
            if (w.Maximized && !here) continue;
            _away.Remove(id);
            if (!Lose(id, out var b) || b == null) continue;
            var frame = FrameOn(b, _screens.FirstOrDefault(x => x.Id == w.Screen));
            bool maximized = b.Maximized || w.Maximized;
            // Maximising a window also activates it, and Windows would go to its desktop: that part waits until you are there.
            if (maximized && !here) _maximize[id] = frame;
            _host.PutBack(id, frame, maximized && here);
        }
    }
}
