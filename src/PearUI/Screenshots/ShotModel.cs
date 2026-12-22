namespace PearUI.Screenshots;

/// <summary>What can be put on a screenshot.</summary>
public enum ShotTool { Select, Arrow, Box, Pen, Highlight, Text, Step, Blur, Crop }

/// <summary>A point in the picture, in its own pixels.</summary>
public readonly record struct Dot(double X, double Y);

/// <summary>A rectangle in the picture, in its own pixels.</summary>
public readonly record struct Area(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;

    /// <summary>The rectangle between two corners, in whichever direction it was dragged.</summary>
    public static Area Between(Dot a, Dot b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>The part of it inside <paramref name="o"/> (empty when they don't meet).</summary>
    public Area Within(Area o)
    {
        double x = Math.Max(X, o.X), y = Math.Max(Y, o.Y);
        return new(x, y, Math.Max(0, Math.Min(Right, o.Right) - x), Math.Max(0, Math.Min(Bottom, o.Bottom) - y));
    }

    /// <summary>Whole pixels, so a cropped picture has no half-covered edge.</summary>
    public Area Snapped()
    {
        double x = Math.Floor(X), y = Math.Floor(Y);
        return new(x, y, Math.Ceiling(Right) - x, Math.Ceiling(Bottom) - y);
    }

    public Area Grown(double by) => new(X - by, Y - by, W + 2 * by, H + 2 * by);
    public bool Has(Dot p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;
}

/// <summary>One arrow, box, word or other mark. It never changes: moving one makes a new one, which is what makes undo simple.</summary>
/// <param name="Points">Two points (from, to) for most marks, the whole line for the pen, one for text (its top left) and a step (its middle).</param>
/// <param name="Size">The thickness of a line; the height of the letters for text; the radius of a step.</param>
public sealed record ShotMark(ShotTool Tool, IReadOnlyList<Dot> Points, uint Color, double Size, string Text = null)
{
    public Dot From => Points[0];
    public Dot To => Points[^1];
    public Area Between => Area.Between(From, To);

    public ShotMark Moved(double dx, double dy) => this with { Points = Points.Select(p => new Dot(p.X + dx, p.Y + dy)).ToArray() };

    /// <summary>The space it takes up. Text knows its own width only once it is drawn, so that is passed in.</summary>
    public Area Bounds(Func<ShotMark, (double W, double H)> measure) => Tool switch
    {
        ShotTool.Text => measure(this) is var (w, h) ? new Area(From.X, From.Y, w, h) : default,
        ShotTool.Step => new Area(From.X - Size, From.Y - Size, 2 * Size, 2 * Size),
        ShotTool.Pen => Area.Between(new Dot(Points.Min(p => p.X), Points.Min(p => p.Y)), new Dot(Points.Max(p => p.X), Points.Max(p => p.Y))).Grown(Size / 2),
        _ => Between.Grown(Tool is ShotTool.Arrow or ShotTool.Box ? Size / 2 : 0),
    };

    /// <summary>Whether a click at <paramref name="p"/> means this mark: near the line for lines, anywhere on it for the rest.</summary>
    public bool Hit(Dot p, double slack, Func<ShotMark, (double W, double H)> measure)
    {
        if (!Bounds(measure).Grown(slack).Has(p)) return false;
        double reach = Size / 2 + slack;
        if (Tool == ShotTool.Arrow) return ShotMath.Distance(p, From, To) <= reach * 2;
        if (Tool == ShotTool.Pen) return Enumerable.Range(0, Math.Max(1, Points.Count - 1)).Any(i => ShotMath.Distance(p, Points[i], Points[Math.Min(i + 1, Points.Count - 1)]) <= reach);
        if (Tool == ShotTool.Box) return !Between.Grown(-reach).Has(p) || Between.W < 4 * reach || Between.H < 4 * reach;
        return true;
    }
}

public static class ShotMath
{
    /// <summary>How far <paramref name="p"/> is from the line between two points.</summary>
    public static double Distance(Dot p, Dot a, Dot b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
        double t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        double x = p.X - a.X - t * dx, y = p.Y - a.Y - t * dy;
        return Math.Sqrt(x * x + y * y);
    }

    /// <summary>The outline of an arrow: a shaft that widens towards a solid head, with its point exactly at <paramref name="to"/>.</summary>
    public static Dot[] Arrow(Dot from, Dot to, double thickness)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return new[] { from, to, from };
        double ux = dx / length, uy = dy / length;
        double head = Math.Min(thickness * 4.2, length * 0.6), wide = head * 0.5, thin = Math.Min(thickness / 2, wide * 0.6);
        Dot At(double along, double aside) => new(from.X + ux * along - uy * aside, from.Y + uy * along + ux * aside);
        return new[]
        {
            At(0, thin * 0.35), At(length - head * 0.86, thin), At(length - head, wide), to,
            At(length - head, -wide), At(length - head * 0.86, -thin), At(0, -thin * 0.35),
        };
    }

    /// <summary>
    /// How big the squares are that a blurred part is averaged into. Letters must not be readable (or possible to work out again) from what is
    /// left, so a square is never smaller than about a line of text, and grows with the part.
    /// </summary>
    public static int BlurSquare(double w, double h, double scale) =>
        (int)Math.Round(Math.Max(16 * Math.Max(1, scale), Math.Min(w, h) / 7));

    /// <summary>Shift held down: a straight line at 45° steps for an arrow, a square for a box.</summary>
    public static Dot Straighten(ShotTool tool, Dot a, Dot b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        if (tool == ShotTool.Arrow || tool == ShotTool.Highlight)
        {
            double length = Math.Sqrt(dx * dx + dy * dy), angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
            return new Dot(a.X + length * Math.Cos(angle), a.Y + length * Math.Sin(angle));
        }
        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        return new Dot(a.X + (dx < 0 ? -side : side), a.Y + (dy < 0 ? -side : side));
    }
}

/// <summary>The marks on a screenshot and the part of it that is kept, with undo and redo. The picture itself is never touched until it is saved.</summary>
public sealed class ShotEdits
{
    private sealed record State(IReadOnlyList<ShotMark> Marks, Area Crop);

    private readonly Stack<State> _undo = new(), _redo = new();
    private readonly Area _whole;
    private State _now, _saved;

    public ShotEdits(double width, double height)
    {
        _whole = new Area(0, 0, width, height);
        _now = _saved = new State(Array.Empty<ShotMark>(), _whole);
    }

    public IReadOnlyList<ShotMark> Marks => _now.Marks;
    public Area Crop => _now.Crop;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>Something would be lost if the window closed now.</summary>
    public bool Unsaved => !ReferenceEquals(_now, _saved);
    public void MarkSaved() => _saved = _now;

    /// <summary>What the picture looks like at this moment, to hand to <see cref="MarkSaved(object)"/> once that is on the disk.</summary>
    public object Moment => _now;
    /// <summary>What was marked after that moment stays unsaved.</summary>
    public void MarkSaved(object moment) => _saved = (State)moment;

    private void Set(State next) { _undo.Push(_now); _redo.Clear(); _now = next; }

    public void Add(ShotMark m) => Set(_now with { Marks = _now.Marks.Append(m).ToArray() });
    public void Remove(ShotMark m) { if (_now.Marks.Contains(m)) Set(_now with { Marks = _now.Marks.Where(x => !ReferenceEquals(x, m)).ToArray() }); }
    public void Replace(ShotMark old, ShotMark now) { if (_now.Marks.Contains(old)) Set(_now with { Marks = _now.Marks.Select(x => ReferenceEquals(x, old) ? now : x).ToArray() }); }

    /// <summary>Keeps only this part. False (and nothing happens) when it is too small to be meant.</summary>
    public bool CropTo(Area part)
    {
        part = part.Snapped().Within(_now.Crop);
        if (part.W < 8 || part.H < 8 || part == _now.Crop) return false;
        Set(_now with { Crop = part });
        return true;
    }

    public void Undo() { if (CanUndo) { _redo.Push(_now); _now = _undo.Pop(); } }
    public void Redo() { if (CanRedo) { _undo.Push(_now); _now = _redo.Pop(); } }

    /// <summary>The number in a step's circle: its place among the steps, so taking one away renumbers the rest.</summary>
    public int StepNumber(ShotMark step) => _now.Marks.Where(m => m.Tool == ShotTool.Step).TakeWhile(m => !ReferenceEquals(m, step)).Count() + 1;

    /// <summary>The mark under the pointer: the one drawn last wins.</summary>
    public ShotMark At(Dot p, double slack, Func<ShotMark, (double W, double H)> measure) => _now.Marks.LastOrDefault(m => m.Hit(p, slack, measure));
}

/// <summary>Picks the window a click on the frozen screen means.</summary>
public static class ShotTarget
{
    /// <param name="front">The windows on the screen, the front one first.</param>
    public static Area? WindowAt(IEnumerable<Area> front, Dot p, Area screen)
    {
        foreach (var w in front)
            if (w.Has(p) && w.Within(screen) is { W: > 8, H: > 8 } seen) return seen;
        return null;
    }

    /// <summary>"Screenshot 2026-12-12 194530.png", the name Windows gives its own.</summary>
    public static string FileName(DateTime at) => "Screenshot " + at.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
}
