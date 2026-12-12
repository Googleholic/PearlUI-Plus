using System.Windows;
using System.Windows.Media;

namespace PearUI.ActivityMonitor;

/// <summary>A small live line graph: one or more series that scroll to the left as new values arrive.</summary>
internal sealed class GraphView : FrameworkElement
{
    private const int Points = 90;
    private readonly List<(Color Color, List<double> Values)> _series = new();
    private readonly Dictionary<string, List<double>[]> _history = new();   // every graph's values, so switching away and back loses nothing
    private double _fixedMax;

    /// <summary>Shows the graph called <paramref name="name"/>, with what it has recorded so far: its series (their colours) and the highest
    /// value it shows; 0 lets it follow the data.</summary>
    public void Show(string name, double fixedMax, params Color[] colors)
    {
        _fixedMax = fixedMax;
        _series.Clear();
        var values = History(name, colors.Length);
        for (int i = 0; i < colors.Length; i++) _series.Add((colors[i], values[i]));
        InvalidateVisual();
    }

    private List<double>[] History(string name, int series)
    {
        if (!_history.TryGetValue(name, out var lists))
            _history[name] = lists = Enumerable.Range(0, series).Select(_ => new List<double>()).ToArray();
        return lists;
    }

    /// <summary>Records the next values of a graph, whether or not it is the one on show.</summary>
    public void Add(string name, params double[] values)
    {
        var lists = History(name, values.Length);
        for (int i = 0; i < lists.Length && i < values.Length; i++)
        {
            var list = lists[i];
            list.Add(values[i]);
            if (list.Count > Points) list.RemoveAt(0);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)), 1);
        for (int i = 1; i < 4; i++) dc.DrawLine(grid, new Point(0, h * i / 4), new Point(w, h * i / 4));

        double max = _fixedMax > 0 ? _fixedMax : Math.Max(1, _series.SelectMany(s => s.Values).DefaultIfEmpty(1).Max() * 1.15);
        foreach (var (color, values) in _series)
        {
            if (values.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int i = 0; i < values.Count; i++)
                {
                    double x = w - (values.Count - 1 - i) * w / (Points - 1);
                    double y = h - Math.Min(1, values[i] / max) * (h - 2) - 1;
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false, false); else ctx.LineTo(new Point(x, y), true, true);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.3) { LineJoin = PenLineJoin.Round }, geo);
        }
    }
}
