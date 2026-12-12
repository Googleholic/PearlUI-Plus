namespace PearUI.Tiling;

internal enum TileStyle { Main, Dwindle }

/// <summary>The windows of one screen of one desktop, and how they share it. Knows nothing about real windows, only their ids.</summary>
internal abstract class TileLayout
{
    public abstract TileStyle Style { get; }
    public abstract IReadOnlyList<long> Ids { get; }
    /// <summary>Adds a window; <paramref name="near"/> is the one being worked in (0 = none).</summary>
    public abstract void Insert(long id, long near);
    public abstract void Remove(long id);
    public abstract void Swap(long a, long b);
    /// <summary>Puts one window in the place of another.</summary>
    public abstract void Replace(long old, long id);
    public abstract TileLayout Copy();
    /// <summary>The tree for this area. After changing sizes in it, hand it back to <see cref="Keep"/>.</summary>
    public abstract TileNode Tree(TileRect area);
    public abstract void Keep(TileNode tree);

    public int Count => Ids.Count;
    public bool Has(long id) => Ids.Contains(id);

    public static TileLayout New(TileStyle style) => style == TileStyle.Dwindle ? new DwindleLayout() : new MainLayout();

    /// <summary>The same windows, in the same order, in another layout.</summary>
    public TileLayout As(TileStyle style)
    {
        if (style == Style) return this;
        var to = New(style);
        long last = 0;
        foreach (long id in Ids) { to.Insert(id, last); last = id; }
        return to;
    }

    /// <summary>
    /// Works out every rectangle. When the minimum sizes don't all fit, windows are taken out until they do and returned in
    /// <paramref name="dropped"/>: first those larger than the whole area, then the newest one whose leaving is enough.
    /// </summary>
    public TileNode Solve(TileRect area, int gap, Func<long, TileSize> min, IReadOnlyList<long> newestFirst, out List<long> dropped)
    {
        dropped = new();
        foreach (long id in Ids.ToList())
        {
            var m = min(id);
            if (m.W > area.W || m.H > area.H) { Remove(id); dropped.Add(id); }
        }
        while (Count > 0)
        {
            var tree = Tree(area);
            if (tree.Arrange(area, gap, min)) return tree;
            var order = newestFirst.Where(Has).ToList();
            long go = order.FirstOrDefault(id => { var c = Copy(); c.Remove(id); return c.Count == 0 || c.Tree(area).Arrange(area, gap, min); });
            if (go == 0) go = order.Count > 0 ? order[0] : Ids[^1];
            Remove(go);
            dropped.Add(go);
        }
        return null;
    }
}

/// <summary>
/// One main window and the others next to it. On an ultrawide screen the main window is in the middle with the others on both sides; on an
/// ordinary one it is on the left; on a portrait screen everything is in rows with the main window on top.
/// </summary>
internal sealed class MainLayout : TileLayout
{
    private const double Ultrawide = 2.3;   // width : height from which the middle is the best place
    private const int MaxRows = 4;          // portrait: more than this and the rows under the main window hold two each

    private List<long> _order = new();      // the main window first
    private HashSet<long> _left = new();    // which of the others are on the left of a centred main window
    private Dictionary<long, double> _weight = new(), _cross = new();   // in relation to the others in the same column; within a row of two
    private double? _main;                  // the main window's part of the screen; null = not changed by the user
    private double _leftPart = 0.5;         // of what the two sides have together

    public override TileStyle Style => TileStyle.Main;
    public override IReadOnlyList<long> Ids => _order;

    public override void Insert(long id, long near)
    {
        if (Has(id)) return;
        int sides = _order.Count - 1;
        if (sides > 0 && _left.Count < sides - _left.Count) _left.Add(id);
        _order.Add(id);
    }

    public override void Remove(long id)
    {
        if (!_order.Remove(id)) return;
        _left.Remove(id);
        _weight.Remove(id);
        _cross.Remove(id);
        if (_order.Count == 0) return;
        _left.Remove(_order[0]);
        // The right side has as many as the left, or one more.
        while (true)
        {
            int left = _left.Count, right = _order.Count - 1 - left;
            if (left > right) _left.Remove(_order.FindLast(_left.Contains));
            else if (right > left + 1) _left.Add(_order.FindLast(i => i != _order[0] && !_left.Contains(i)));
            else break;
        }
    }

    public override void Swap(long a, long b)
    {
        int i = _order.IndexOf(a), j = _order.IndexOf(b);
        if (i < 0 || j < 0 || i == j) return;
        Exchange(id => id == a ? b : id == b ? a : id);
    }

    public override void Replace(long old, long id)
    {
        if (Has(old) && !Has(id)) Exchange(i => i == old ? id : i);
    }

    // Place, side and size stay with the slot, not with the window.
    private void Exchange(Func<long, long> to)
    {
        _order = _order.Select(to).ToList();
        _left = _left.Select(to).ToHashSet();
        _weight = _weight.ToDictionary(p => to(p.Key), p => p.Value);
        _cross = _cross.ToDictionary(p => to(p.Key), p => p.Value);
    }

    public override TileLayout Copy() => new MainLayout
    {
        _order = new(_order), _left = new(_left), _weight = new(_weight), _cross = new(_cross), _main = _main, _leftPart = _leftPart,
    };

    private TileNode Leaf(long id) => TileNode.Window(id, _weight.GetValueOrDefault(id, 1));
    private TileNode Column(double part, IEnumerable<long> ids)
    {
        var all = ids.ToList();
        return all.Count == 1 ? TileNode.Window(all[0], part) : TileNode.Split(false, part, all.Select(Leaf));
    }

    public override TileNode Tree(TileRect area)
    {
        if (_order.Count == 0) return null;
        if (_order.Count == 1) return TileNode.Window(_order[0]);
        var others = _order.Skip(1).ToList();
        bool portrait = area.H > area.W, centred = !portrait && others.Count >= 2 && area.W >= area.H * Ultrawide;
        // Rows are the same height until there are more than three; the main window then keeps a third.
        double main = _main ?? (portrait ? Math.Max(1.0 / _order.Count, 0.34) : 0.5);
        if (portrait) return TileNode.Split(false, 1, TileNode.Window(_order[0], main), Rows(1 - main, others));
        if (!centred) return TileNode.Split(true, 1, TileNode.Window(_order[0], main), Column(1 - main, others));
        return TileNode.Split(true, 1,
            Column((1 - main) * _leftPart, others.Where(_left.Contains)),
            TileNode.Window(_order[0], main),
            Column((1 - main) * (1 - _leftPart), others.Where(i => !_left.Contains(i))));
    }

    private TileNode Rows(double part, List<long> ids)
    {
        if (ids.Count <= MaxRows) return Column(part, ids);
        var rows = new List<TileNode>();
        int i = 0;
        if (ids.Count % 2 == 1) rows.Add(Leaf(ids[i++]));
        for (; i < ids.Count; i += 2)
            rows.Add(TileNode.Split(true, _weight.GetValueOrDefault(ids[i], 1),
                TileNode.Window(ids[i], _cross.GetValueOrDefault(ids[i], 1)), TileNode.Window(ids[i + 1], _cross.GetValueOrDefault(ids[i + 1], 1))));
        return TileNode.Split(false, part, rows);
    }

    public override void Keep(TileNode tree)
    {
        if (tree == null || tree.IsWindow) return;
        double sum = tree.Children.Sum(c => c.Weight);
        var main = tree.Children.First(c => c.IsWindow && c.Id == _order[0]);
        _main = Math.Clamp(main.Weight / sum, 0.05, 0.95);
        if (tree.Children.Count == 3) _leftPart = Math.Clamp(tree.Children[0].Weight / (tree.Children[0].Weight + tree.Children[2].Weight), 0.05, 0.95);
        foreach (var column in tree.Children.Where(c => !c.IsWindow))
        {
            double each = column.Children.Average(c => c.Weight);     // so a window that joins later (weight 1) gets an average share
            foreach (var row in column.Children)
            {
                _weight[row.Windows().First().Id] = row.Weight / each;
                if (row.IsWindow) continue;
                double half = row.Children.Average(c => c.Weight);
                foreach (var c in row.Children) _cross[c.Id] = c.Weight / half;
            }
        }
    }
}

/// <summary>
/// Hyprland's dwindle: a new window takes half of the one you are working in, along its longer side, and gives the space back to its
/// neighbour when it goes.
/// </summary>
internal sealed class DwindleLayout : TileLayout
{
    private TileNode _root;
    private TileRect _area;
    private bool _turn;      // windows came or went: look again which way each split goes

    public override TileStyle Style => TileStyle.Dwindle;
    public override IReadOnlyList<long> Ids => _root == null ? Array.Empty<long>() : _root.Windows().Select(n => n.Id).ToList();

    public override void Insert(long id, long near)
    {
        if (_root == null) { _root = TileNode.Window(id); return; }
        if (_root.Find(id) != null) return;
        var at = _root.Find(near) ?? _root.Windows().Last();
        var parent = at.Parent;
        double weight = at.Weight;
        var slot = TileNode.Window(at.Id);
        var split = TileNode.Split(true, weight, slot, TileNode.Window(id));
        if (parent == null) _root = split; else parent.Replace(at, split);
        _turn = true;
    }

    public override void Remove(long id)
    {
        var n = _root?.Find(id);
        if (n == null) return;
        _turn = true;
        var p = n.Parent;
        if (p == null) { _root = null; return; }
        var stays = p.Children.First(c => c != n);
        stays.Weight = p.Weight;
        if (p.Parent == null) { _root = stays; stays.Detach(); } else p.Parent.Replace(p, stays);
    }

    public override void Swap(long a, long b)
    {
        var x = _root?.Find(a);
        var y = _root?.Find(b);
        if (x != null && y != null) (x.Id, y.Id) = (b, a);
    }

    public override void Replace(long old, long id)
    {
        if (_root?.Find(old) is { } n && _root.Find(id) == null) n.Id = id;
    }

    public override TileLayout Copy() => new DwindleLayout { _root = _root?.Copy(), _area = _area, _turn = _turn };

    public override TileNode Tree(TileRect area)
    {
        if (_turn || (area.W >= area.H) != (_area.W >= _area.H)) Turn(_root, area.W, area.H);
        _turn = false;
        _area = area;
        return _root;
    }

    // The tree handed out is the layout's own, so there is nothing to copy back.
    public override void Keep(TileNode tree) { }

    private static void Turn(TileNode n, double w, double h)
    {
        if (n == null || n.IsWindow) return;
        n.Across = w >= h;
        double sum = n.Children.Sum(c => c.Weight);
        foreach (var c in n.Children)
            if (n.Across) Turn(c, w * c.Weight / sum, h); else Turn(c, w, h * c.Weight / sum);
    }
}
