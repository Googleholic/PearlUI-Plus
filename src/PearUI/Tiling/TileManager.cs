namespace PearUI.Tiling;

/// <summary>
/// Keeps the windows of the desktops and screens that have tiling on side by side. Windows come, go, refuse and move by themselves; this
/// looks at what there is (<see cref="Sync"/>), asks for the places the layout gives, and looks a moment later what became of it
/// (<see cref="Verify"/>). Works on one thread. After every call, call <see cref="Tick"/> again at <see cref="Due"/>.
/// </summary>
internal sealed class TileManager
{
    private const int Tolerance = 2;                 // pixels: rounding, and apps that are a hair off
    private const int SettleMs = 200;                // how long a window gets to follow
    private const int Looks = 5;                     // how often to look at a window that has not moved yet
    private const int MaxTries = 3, TriesMs = 10_000;   // a window that keeps moving away is left alone after this
    private const int DropMs = 120;                  // after a drop: FancyZones moves the window just after it
    private const int DisplaySettleMs = 2500;        // the bars are rebuilt 1.5 s after a display change
    private const int RecoverMs = 12_000;            // after a wake the windows come back one by one
    private const int CalmMs = 3000;                 // the last moments before a display change already belong to it

    private sealed class Space
    {
        public TileSpot Spot;
        public TileLayout Layout;
        /// <summary>The layouts from before windows were minimised, the oldest first, until they are back or the user changes something.</summary>
        public readonly List<TileLayout> Past = new();
        public long LastFocus;
        public long RecoverUntil;        // > 0: the layout from before a display change is being put back
        public readonly Dictionary<long, string> NoRoom = new();   // window -> what the layout was when it did not fit
    }

    private sealed class Tile
    {
        public Space Space;
        public long Age;
        public TileRect Want;            // empty until it has been given a place
        public TileRect Got;             // what it made of that, once it had settled; empty until then
        public bool Settled;             // has been in a place of the layout before
        public TileRect AtAsk;
        public long CheckAt;             // > 0: asked to move, look then
        public int Looked;
        public bool Rough;               // the first place may be a little off (it came from another screen or was maximised): ask once more
        public bool Maximized;           // by the user: it covers the others until it is restored
        public int Tries;
        public long TriesSince;
    }

    private sealed record Before(TileRect Frame, bool Maximized, TileScreen Screen);
    private sealed record Saved(long At, List<(TileSpot Spot, TileLayout Layout)> Spaces);
    private sealed record Drop(long Id, TileRect Start, TileRect End, int X, int Y, bool Shift, long At);

    private readonly ITileHost _host;
    private readonly Dictionary<TileSpot, TileStyle> _on = new();
    private readonly Dictionary<string, TileStyle> _styles = new();     // the last one chosen on a screen, for the next desktop
    private readonly Dictionary<TileSpot, Space> _spaces = new();
    private readonly Dictionary<long, Tile> _tiles = new();
    private readonly Dictionary<long, Before> _before = new();          // where each window was before it became a tile
    private readonly Dictionary<long, (TileSize Size, double Scale)> _mins = new();
    private readonly Dictionary<long, TileSpot> _left = new();          // minimised windows that were tiles
    private readonly HashSet<long> _away = new();                       // went to another desktop: gets its old place back, unless it becomes a tile there
    private readonly Dictionary<long, TileRect> _maximize = new();      // back in its old place, and to be maximised once its desktop is in front
    private readonly HashSet<long> _floating = new();                   // by the user
    private readonly HashSet<long> _stuck = new();                      // can't be moved, or keeps moving away
    private readonly List<Saved> _history = new();
    private readonly Dictionary<string, Saved> _arrangements = new();   // set of screens -> the layouts they had
    private IReadOnlyList<TileScreen> _screens = Array.Empty<TileScreen>();
    private string _screensId = "";

    private long _syncAt, _frozenUntil, _age;
    private bool _displaysChanged, _edited, _moving;
    private (long Id, TileRect Start)? _drag;
    private Drop _drop;

    public TileManager(ITileHost host) => _host = host;

    /// <summary>The space between tiles and around them, in device-independent pixels.</summary>
    public int Gap { get; set; } = 8;

    public bool AnyOn => _on.Count > 0;
    private bool Idle => _on.Count == 0 && _away.Count == 0 && _maximize.Count == 0;
    public IReadOnlyDictionary<TileSpot, TileStyle> On => _on;
    public IReadOnlyCollection<long> Tiled => _tiles.Keys;

    /// <summary>When <see cref="Tick"/> wants to be called; 0 = not until something happens.</summary>
    public long Due
    {
        get
        {
            long due = 0;
            void At(long t) { if (t > 0 && (due == 0 || t < due)) due = t; }
            At(_syncAt);
            if (_drop != null) At(_drop.At);
            foreach (var t in _tiles.Values) At(t.CheckAt);
            foreach (var s in Recovering()) At(s.RecoverUntil);
            return due == 0 ? 0 : Math.Max(due, _frozenUntil);
        }
    }

    private IEnumerable<Space> Recovering() => _spaces.Values.Where(s => s.RecoverUntil > 0 && s.Spot.Desktop == _host.Desktop && _screens.Any(x => x.Id == s.Spot.Screen));

    /// <summary>Where the layout wants each window of the desktop in front.</summary>
    public Dictionary<long, TileRect> Rects() =>
        _tiles.Where(t => t.Value.Space.Spot.Desktop == _host.Desktop && t.Value.Want.W > 0).ToDictionary(t => t.Key, t => t.Value.Want);

    // ---------- what happens ----------

    /// <summary>Something about the windows changed: look at them in so many milliseconds (sooner if that was already planned).</summary>
    public void Soon(int ms = 50)
    {
        if (Idle) return;
        long at = _host.Now + ms;
        _syncAt = _syncAt == 0 ? at : Math.Min(_syncAt, at);
    }

    public void Tick()
    {
        long now = _host.Now;
        if (now < _frozenUntil) return;
        if (_drop != null && now >= _drop.At) FinishDrop();
        if ((_syncAt > 0 && now >= _syncAt) || Recovering().Any(s => now >= s.RecoverUntil)) Sync();
        if (_tiles.Values.Any(t => t.CheckAt > 0 && now >= t.CheckAt)) Verify();
    }

    public void Focus(long id)
    {
        if (_tiles.TryGetValue(id, out var t)) t.Space.LastFocus = id;
    }

    /// <summary>A tile moved without the mouse. With the Windows key down the user did it (Win+Left): it floats from now on.</summary>
    public void Moved(long id, bool windowsKey)
    {
        if (_drag != null || _drop != null || !_tiles.TryGetValue(id, out var t)) return;
        // On another screen (Win+Shift+Left) it is not taken out: it belongs to the layout there.
        if (windowsKey && t.CheckAt == 0 && t.Got.W > 0 && !_host.IsMaximized(id) && _host.TryFrame(id, out var f) && !f.Near(t.Got, Tolerance)
            && ScreenOf(t.Space)?.Bounds.Contains(f.X + f.W / 2, f.Y + f.H / 2) == true) Release(id);
        else
        {
            _moving = true;
            Soon(250);      // once it has finished
        }
    }

    public void DragStarted(long id)
    {
        if (_host.TryFrame(id, out var f)) _drag = (id, f);
    }

    /// <summary>The mouse button came up. With Shift, FancyZones is putting the window in one of its zones: it keeps that place.</summary>
    public void DragEnded(long id, int x, int y, bool shift)
    {
        var drag = _drag;
        _drag = null;
        if (drag?.Id == id && _tiles.ContainsKey(id) && _host.TryFrame(id, out var end))
            _drop = new(id, drag.Value.Start, end, x, y, shift, _host.Now + DropMs);
        else Soon();
    }

    /// <summary>
    /// A screen came, went, slept or changed its resolution. Windows minimises and moves windows around it for a while, so nothing is
    /// touched until that has settled; then the layout these screens last had comes back.
    /// </summary>
    public void DisplaysChanged()
    {
        if (_on.Count == 0) return;
        long now = _host.Now;
        if (!_displaysChanged && _screensId != "" && !_spaces.Values.Any(s => s.RecoverUntil > now))
        {
            var calm = _history.LastOrDefault(h => h.At <= now - CalmMs) ?? _history.FirstOrDefault();
            if (calm != null) _arrangements[_screensId] = calm;
        }
        _history.Clear();
        _displaysChanged = true;
        _drag = null;
        _drop = null;
        _frozenUntil = now + DisplaySettleMs;
        _syncAt = _frozenUntil;
    }

    // ---------- on and off ----------

    /// <summary>What was on when PearUI last ran.</summary>
    public void Load(IEnumerable<(TileSpot Spot, TileStyle Style)> on)
    {
        _floating.Clear();
        _stuck.Clear();
        foreach (var (spot, style) in on) { _on[spot] = style; _styles[spot.Screen] = style; }
        Soon();
    }

    public TileStyle StyleOf(TileSpot spot) => _on.TryGetValue(spot, out var s) || _styles.TryGetValue(spot.Screen, out s) ? s : TileStyle.Main;

    public void Set(TileSpot spot, bool on)
    {
        if (on == _on.ContainsKey(spot)) return;
        if (on)
        {
            _on[spot] = StyleOf(spot);
            // Switching it on is a fresh start, also for windows that were taken out earlier.
            _stuck.Clear();
            foreach (var w in _host.Windows()) if (w.Screen == spot.Screen && w.Desktop == spot.Desktop) _floating.Remove(w.Id);
            Soon(0);
            return;
        }
        _on.Remove(spot);
        _history.Clear();
        foreach (var a in _arrangements.Values) a.Spaces.RemoveAll(s => s.Spot == spot);
        _spaces.Remove(spot);
        var gone = _tiles.Where(t => t.Value.Space.Spot == spot).Select(t => t.Key).Concat(_left.Where(l => l.Value == spot).Select(l => l.Key)).ToHashSet();
        var order = _host.Windows().Select(w => w.Id).ToList();
        var screen = _host.Screens().FirstOrDefault(s => s.Id == spot.Screen);
        foreach (long id in gone.OrderByDescending(order.IndexOf))     // from the back to the front, so the front one stays in front
        {
            _tiles.Remove(id);
            _left.Remove(id);
            PutBack(id, screen);
        }
        if (_away.Count > 0) Soon(0);       // some may have come here from another desktop, to become tiles
    }

    /// <summary>These desktops are gone. Windows has put their windows on another one: tiles there, or else back to their old size.</summary>
    public void Closed(IEnumerable<TileSpot> spots)
    {
        foreach (var spot in spots)
        {
            _on.Remove(spot);
            foreach (var a in _arrangements.Values) a.Spaces.RemoveAll(s => s.Spot == spot);
            foreach (long id in _tiles.Where(t => t.Value.Space.Spot == spot).Select(t => t.Key).Concat(_left.Where(l => l.Value == spot).Select(l => l.Key)).ToList()) Leave(id);
            _spaces.Remove(spot);
        }
        _history.Clear();
        Soon(0);
    }

    public void SetStyle(TileSpot spot, TileStyle style)
    {
        _styles[spot.Screen] = style;
        if (!_on.ContainsKey(spot)) return;
        _on[spot] = style;
        if (!_spaces.TryGetValue(spot, out var s)) return;
        s.Layout = s.Layout.As(style);
        Edited(s);
        s.NoRoom.Clear();
        Soon(0);
    }

    /// <summary>The gap or the list of floating apps changed.</summary>
    public void SettingsChanged()
    {
        foreach (var s in _spaces.Values) s.NoRoom.Clear();
        Soon(0);
    }

    /// <summary>Where windows were before they became tiles, so it survives a restart of PearUI.</summary>
    public IEnumerable<(long Id, TileRect Frame, bool Maximized, TileScreen Screen)> Origins() =>
        _before.Where(b => b.Value != null).Select(b => (b.Key, b.Value.Frame, b.Value.Maximized, b.Value.Screen));

    /// <summary>Changes when <see cref="Origins"/> does.</summary>
    public int OriginsVersion { get; private set; }

    public void LoadOrigin(long id, TileRect frame, bool maximized, TileScreen screen)
    {
        Keep(id, new(frame, maximized, screen));
        _away.Add(id);      // it may be on a desktop without tiling by now
    }

    private void Keep(long id, Before b)
    {
        _before[id] = b;
        OriginsVersion++;
    }

    private bool Lose(long id, out Before b)
    {
        if (!_before.Remove(id, out b)) return false;
        OriginsVersion++;
        return true;
    }

    // ---------- commands ----------

    /// <summary>Takes a window out of the layout and gives it its old place back, or puts it (back) in.</summary>
    public void ToggleFloat(long id)
    {
        if (_tiles.TryGetValue(id, out var t))
        {
            var screen = _screens.FirstOrDefault(s => s.Id == t.Space.Spot.Screen);
            Release(id, keepBefore: true);
            PutBack(id, screen);
            return;
        }
        _floating.Remove(id);
        _stuck.Remove(id);
        foreach (var s in _spaces.Values) s.NoRoom.Remove(id);
        _before.TryAdd(id, null);       // asked for by hand, so it is not too small
        Soon(0);
    }

    /// <summary>The window is placed by something else from now on; it stays where it is and the others take its space.</summary>
    public void Release(long id, bool keepBefore = false)
    {
        if (!_tiles.TryGetValue(id, out var t)) return;
        _floating.Add(id);
        Take(id);
        if (!keepBefore) Lose(id, out _);
        Edited(t.Space);
        Soon(0);
    }

    /// <summary>The tile on that side of a window, also on another screen; 0 when there is none.</summary>
    public long Neighbour(long id, TileSide side) => TileGeometry.Neighbour(Rects(), id, side);

    public void Swap(long id, TileSide side) => Exchange(id, Neighbour(id, side));

    /// <summary>The window takes the main place (in dwindle: the first one).</summary>
    public void MakeMain(long id)
    {
        if (_tiles.TryGetValue(id, out var t)) Exchange(id, t.Space.Layout.Ids[0]);
    }

    public void Grow(long id, int direction)
    {
        if (!_tiles.TryGetValue(id, out var t) || Area(t.Space) is not { } area) return;
        var s = t.Space;
        var tree = s.Layout.Tree(area);
        bool across = area.W >= area.H;
        if (!tree.Arrange(area, GapOn(s), i => Min(s, i)) || !tree.Grow(id, direction * (across ? area.W : area.H) / 20, across)) return;
        s.Layout.Keep(tree);
        Edited(s);
        ArrangeNow(s);
    }

    /// <summary>The user arranged something by hand: what was before no longer counts.</summary>
    private void Edited(Space s)
    {
        s.Past.Clear();
        _edited = true;
    }

    private void Exchange(long a, long b)
    {
        if (a == b || !_tiles.TryGetValue(a, out var x) || !_tiles.TryGetValue(b, out var y)) return;
        Edited(x.Space);
        if (x.Space == y.Space)
        {
            x.Space.Layout.Swap(a, b);
            ArrangeNow(x.Space);
            return;
        }
        Edited(y.Space);
        x.Space.Layout.Replace(a, b);
        y.Space.Layout.Replace(b, a);
        (x.Space, y.Space) = (y.Space, x.Space);
        x.Rough = y.Rough = true;
        ArrangeNow(x.Space);
        ArrangeNow(y.Space);
    }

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

    // ---------- screens that come and go ----------

    private void Remember()
    {
        long now = _host.Now;
        if (_displaysChanged || _spaces.Values.Any(s => s.RecoverUntil > now)) return;
        _edited = false;
        _history.Add(new(now, _spaces.Values.Select(s => (s.Spot, s.Layout.Copy())).ToList()));
        // Only the last calm one matters, and what came after it.
        int calm = _history.FindLastIndex(h => h.At <= now - CalmMs);
        if (calm > 0) _history.RemoveRange(0, calm);
        if (_history.Count > 50) _history.RemoveRange(1, _history.Count - 50);
    }

    /// <summary>Brings back the layouts this set of screens had. The windows may still be on their way.</summary>
    private void Recover()
    {
        if (!_arrangements.TryGetValue(_screensId, out var saved)) return;
        foreach (var (spot, layout) in saved.Spaces)
        {
            if (!_on.TryGetValue(spot, out var style) || layout.Count == 0) continue;
            if (!_spaces.TryGetValue(spot, out var s)) _spaces[spot] = s = new Space { Spot = spot, Layout = TileLayout.New(style) };
            foreach (long id in s.Layout.Ids.ToList()) Take(id);
            var back = layout.Copy();
            foreach (long id in back.Ids.ToList())
            {
                if (_floating.Contains(id)) { back.Remove(id); continue; }
                Take(id);       // it waited on another screen
                _left.Remove(id);
                _stuck.Remove(id);
                _tiles[id] = new Tile { Space = s, Age = ++_age, Rough = true };
            }
            s.Layout = back.As(style);
            s.Past.Clear();
            s.NoRoom.Clear();
            s.RecoverUntil = _host.Now + RecoverMs;
        }
    }
}
