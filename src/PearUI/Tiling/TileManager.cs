namespace PearUI.Tiling;

/// <summary>
/// Keeps the windows of the desktops and screens that have tiling on side by side. Windows come, go, refuse and move by themselves; this
/// looks at what there is (<see cref="Sync"/>), asks for the places the layout gives, and looks a moment later what became of it
/// (<see cref="Verify"/>). Works on one thread. After every call, call <see cref="Tick"/> again at <see cref="Due"/>.
/// </summary>
internal sealed partial class TileManager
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
}
