namespace PearUI.Tiling;

/// <summary>
/// One window, or a split that shares its space between its children, side by side or on top of each other. Every layout comes down to a
/// tree of these, so minimum sizes, gaps, rounding and resizing are worked out in one place.
/// </summary>
internal sealed class TileNode
{
    public long Id { get; set; }
    /// <summary>Null for a window.</summary>
    public List<TileNode> Children { get; private init; }
    /// <summary>Side by side (otherwise on top of each other).</summary>
    public bool Across { get; set; }
    /// <summary>How much of the parent it takes in relation to its siblings.</summary>
    public double Weight { get; set; } = 1;
    public TileNode Parent { get; private set; }
    public TileRect Box { get; private set; }
    private TileSize _min;

    public bool IsWindow => Children == null;

    public static TileNode Window(long id, double weight = 1) => new() { Id = id, Weight = weight };

    public static TileNode Split(bool across, double weight, params IEnumerable<TileNode> children)
    {
        var n = new TileNode { Children = children.ToList(), Across = across, Weight = weight };
        foreach (var c in n.Children) c.Parent = n;
        return n;
    }

    public TileNode Copy()
    {
        if (IsWindow) return new() { Id = Id, Weight = Weight, Box = Box };
        var n = Split(Across, Weight, Children.Select(c => c.Copy()));
        n.Box = Box;
        return n;
    }

    public IEnumerable<TileNode> Windows() => IsWindow ? new[] { this } : Children.SelectMany(c => c.Windows());

    public TileNode Find(long id) => Windows().FirstOrDefault(n => n.Id == id);

    public void Replace(TileNode child, TileNode by)
    {
        Children[Children.IndexOf(child)] = by;
        by.Parent = this;
        child.Parent = null;
    }

    public void Detach() => Parent = null;

    // ---------- working out the rectangles ----------

    /// <summary>
    /// Gives every window its rectangle. The tiles fill the area exactly, with the gap between them and nothing left over. A window gets at
    /// least its minimum and the others shrink for it. False (and nothing changed) when all the minimums together don't fit.
    /// </summary>
    public bool Arrange(TileRect area, int gap, Func<long, TileSize> min)
    {
        Measure(gap, min);
        if (_min.W > area.W || _min.H > area.H) return false;
        Place(area, gap);
        return true;
    }

    private void Measure(int gap, Func<long, TileSize> min)
    {
        if (IsWindow)
        {
            var m = min?.Invoke(Id) ?? default;
            _min = new(Math.Max(1, m.W), Math.Max(1, m.H));
            return;
        }
        foreach (var c in Children) c.Measure(gap, min);
        int gaps = gap * (Children.Count - 1);
        _min = Across
            ? new(Children.Sum(c => c._min.W) + gaps, Children.Max(c => c._min.H))
            : new(Children.Max(c => c._min.W), Children.Sum(c => c._min.H) + gaps);
    }

    private void Place(TileRect box, int gap)
    {
        Box = box;
        if (IsWindow) return;
        int total = (Across ? box.W : box.H) - gap * (Children.Count - 1);
        var sizes = Share(total, Children.Select(c => c.Weight).ToArray(), Children.Select(c => Across ? c._min.W : c._min.H).ToArray());
        int at = Across ? box.X : box.Y;
        for (int i = 0; i < sizes.Length; i++)
        {
            Children[i].Place(Across ? new(at, box.Y, sizes[i], box.H) : new(box.X, at, box.W, sizes[i]), gap);
            at += sizes[i] + gap;
        }
    }

    /// <summary>Splits a length by weight into whole pixels that add up exactly, none below its minimum (the minimums must fit).</summary>
    internal static int[] Share(int total, double[] weights, int[] mins)
    {
        int n = weights.Length;
        var sizes = new int[n];
        var held = new bool[n];       // at its minimum: takes no part in sharing the rest
        while (true)
        {
            double rest = total, sum = 0;
            for (int i = 0; i < n; i++) if (held[i]) rest -= mins[i]; else sum += Math.Max(1e-6, weights[i]);
            bool again = false;
            for (int i = 0; i < n; i++)
                if (!held[i] && rest * Math.Max(1e-6, weights[i]) / sum < mins[i] - 1e-6) { held[i] = true; again = true; }
            if (again) continue;

            var loose = new List<(double Part, int Index)>();
            int left = total;
            for (int i = 0; i < n; i++)
            {
                double exact = held[i] ? mins[i] : rest * Math.Max(1e-6, weights[i]) / sum;
                sizes[i] = (int)Math.Floor(exact + 1e-6);
                left -= sizes[i];
                if (!held[i]) loose.Add((exact - sizes[i], i));
            }
            // The few pixels lost by rounding down go to those that lost most.
            foreach (var (_, i) in loose.OrderByDescending(l => l.Part)) { if (left <= 0) break; sizes[i]++; left--; }
            if (left > 0) sizes[n - 1] += left;   // everything is at its minimum and there is a little over
            return sizes;
        }
    }

    // ---------- resizing ----------

    private int Length(TileNode split) => split.Across ? Box.W : Box.H;
    private int Least(TileNode split) => split.Across ? _min.W : _min.H;

    /// <summary>Moves one edge of a window outwards by so many pixels (inwards when negative); what is next to it gives or takes the space.</summary>
    public bool MoveEdge(long id, TileSide side, int pixels)
    {
        bool across = side is TileSide.Left or TileSide.Right, before = side is TileSide.Left or TileSide.Up;
        for (var n = Find(id); n?.Parent != null; n = n.Parent)
        {
            var p = n.Parent;
            if (p.Across != across) continue;
            int i = p.Children.IndexOf(n) + (before ? -1 : 1);
            if (i < 0 || i >= p.Children.Count) continue;     // the edge of this split: the one that moves belongs to a split further out
            var other = p.Children[i];
            int by = Math.Min(Math.Max(pixels, n.Least(p) - n.Length(p)), other.Length(p) - other.Least(p));
            p.Freeze();
            n.Weight += by;
            other.Weight -= by;
            return by != 0;
        }
        return false;
    }

    /// <summary>Makes a window larger (or smaller) along the given direction if it can, otherwise along the other one.</summary>
    public bool Grow(long id, int pixels, bool across)
    {
        var leaf = Find(id);
        TileNode Pick(bool any) { for (var n = leaf; n?.Parent != null; n = n.Parent) if (any || n.Parent.Across == across) return n; return null; }
        var node = Pick(false) ?? Pick(true);
        if (node == null) return false;
        var p = node.Parent;
        var others = p.Children.Where(c => c != node).ToList();
        int now = node.Length(p), rest = others.Sum(c => c.Length(p)), most = now + others.Sum(c => c.Length(p) - c.Least(p));
        int next = Math.Clamp(now + pixels, Math.Min(node.Least(p), most), most);
        if (next == now || rest <= 0) return false;
        p.Freeze();
        node.Weight = next;
        foreach (var c in others) c.Weight *= (double)(rest - (next - now)) / rest;
        return true;
    }

    /// <summary>The sizes as they are become the weights, so changing two of them leaves the rest alone.</summary>
    private void Freeze() { foreach (var c in Children) c.Weight = Math.Max(1, c.Length(this)); }
}
