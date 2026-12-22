using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearUI.Screenshots;

/// <summary>Draws a screenshot with its marks. The editor and the saved file use the same code, so what is saved is what was on the screen.</summary>
internal sealed class ShotDraw
{
    private static readonly Typeface Letters = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly BitmapSource _picture;
    private readonly double _scale;
    private readonly Dictionary<Area, (ImageSource Small, Brush Average)> _blurred = new();

    private byte[] _strip = Array.Empty<byte>();   // used again for every blur box: dragging one out measures it on each mouse move

    public ShotDraw(BitmapSource picture, double scale) { _picture = picture; _scale = scale; }

    private static Color ToColor(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    private static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static bool Light(Color c) => c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 150;
    private static Point P(Dot d) => new(d.X, d.Y);
    private static Rect R(Area a) => new(a.X, a.Y, a.W, a.H);

    private static FormattedText Words(string text, double size, Brush brush) =>
        new(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Letters, size, brush, 1);

    public static (double W, double H) Measure(ShotMark m)
    {
        var t = Words(m.Text, m.Size, Brushes.Black);
        return (t.WidthIncludingTrailingWhitespace, t.Height);
    }

    /// <summary>Everything in the picture's own pixels. <paramref name="number"/> gives the number in a step's circle.</summary>
    public void Draw(DrawingContext dc, IEnumerable<ShotMark> marks, Func<ShotMark, int> number)
    {
        dc.DrawImage(_picture, new Rect(0, 0, _picture.PixelWidth, _picture.PixelHeight));
        foreach (var m in marks) Draw(dc, m, number);
    }

    private void Draw(DrawingContext dc, ShotMark m, Func<ShotMark, int> number)
    {
        var color = ToColor(m.Color);
        var brush = Solid(color);
        switch (m.Tool)
        {
            case ShotTool.Arrow:
            {
                var outline = ShotMath.Arrow(m.From, m.To, m.Size);
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(P(outline[0]), true, true); c.PolyLineTo(outline.Skip(1).Select(P).ToList(), true, true); }
                g.Freeze();
                dc.DrawGeometry(brush, new Pen(brush, m.Size * 0.25) { LineJoin = PenLineJoin.Round }, g);
                break;
            }
            case ShotTool.Box:
                dc.DrawRoundedRectangle(null, new Pen(brush, m.Size), R(m.Between), m.Size, m.Size);
                break;
            case ShotTool.Pen:
            {
                var g = new StreamGeometry();
                using (var c = g.Open()) { c.BeginFigure(P(m.From), false, false); c.PolyLineTo(m.Points.Skip(1).Select(P).ToList(), true, true); }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(brush, m.Size) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
                break;
            }
            case ShotTool.Highlight:
                dc.DrawRectangle(Solid(Color.FromArgb(0x66, color.R, color.G, color.B)), null, R(m.Between));
                break;
            case ShotTool.Text:
            {
                // A thin edge in the opposite shade keeps the words readable on anything.
                var letters = Words(m.Text, m.Size, brush).BuildGeometry(P(m.From));
                dc.DrawGeometry(null, new Pen(Light(color) ? Solid(Color.FromArgb(0xB0, 0, 0, 0)) : Brushes.White, m.Size * 0.14) { LineJoin = PenLineJoin.Round }, letters);
                dc.DrawGeometry(brush, null, letters);
                break;
            }
            case ShotTool.Step:
            {
                dc.DrawEllipse(brush, new Pen(Brushes.White, m.Size * 0.14), P(m.From), m.Size, m.Size);
                var t = Words(number(m).ToString(CultureInfo.CurrentCulture), m.Size * 1.15, Light(color) ? Brushes.Black : Brushes.White);
                dc.DrawText(t, new Point(m.From.X - t.Width / 2, m.From.Y - t.Height / 2));
                break;
            }
            case ShotTool.Blur:
            {
                var part = m.Between.Snapped().Within(new Area(0, 0, _picture.PixelWidth, _picture.PixelHeight));
                if (part.W < 1 || part.H < 1) break;
                if (!_blurred.TryGetValue(part, out var b)) { if (_blurred.Count > 200) _blurred.Clear(); _blurred[part] = b = Average(part); }
                dc.DrawRectangle(b.Average, null, R(part));   // nothing of the picture shows through at the soft edges
                dc.DrawImage(b.Small, R(part));
                break;
            }
        }
    }

    /// <summary>One colour for every square of the part: what was written there is gone, not just hard to read.</summary>
    private (ImageSource, Brush) Average(Area part)
    {
        int w = (int)part.W, h = (int)part.H, square = ShotMath.BlurSquare(w, h, _scale);
        int across = Math.Max(1, (int)Math.Ceiling(w / (double)square)), down = Math.Max(1, (int)Math.Ceiling(h / (double)square));
        var source = _picture.Format == PixelFormats.Pbgra32 || _picture.Format == PixelFormats.Bgr32 ? _picture : new FormatConvertedBitmap(_picture, PixelFormats.Pbgra32, null, 0);
        const int Rows = 16;   // read a few rows at a time, not a copy of the whole part
        if (_strip.Length < w * Rows * 4) _strip = new byte[w * Rows * 4];
        var pixels = _strip;
        var sums = new long[across * down * 4];
        for (int y = 0; y < h; y++)
        {
            if (y % Rows == 0) source.CopyPixels(new Int32Rect((int)part.X, (int)part.Y + y, w, Math.Min(Rows, h - y)), pixels, w * 4, 0);
            for (int x = 0, row = y * down / h * across; x < w; x++)
            {
                int cell = (row + x * across / w) * 4, i = (y % Rows * w + x) * 4;
                sums[cell] += pixels[i]; sums[cell + 1] += pixels[i + 1]; sums[cell + 2] += pixels[i + 2]; sums[cell + 3]++;
            }
        }
        var small = new byte[across * down * 4];
        long b = 0, g = 0, r = 0, n = 0;
        for (int c = 0; c < sums.Length; c += 4)
        {
            long count = Math.Max(1, sums[c + 3]);
            small[c] = (byte)(sums[c] / count); small[c + 1] = (byte)(sums[c + 1] / count); small[c + 2] = (byte)(sums[c + 2] / count); small[c + 3] = 255;
            b += sums[c]; g += sums[c + 1]; r += sums[c + 2]; n += sums[c + 3];
        }
        var image = BitmapSource.Create(across, down, 96, 96, PixelFormats.Bgr32, null, small, across * 4);
        image.Freeze();
        return (image, Solid(Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n))));
    }

    /// <summary>The finished picture, cut to the part that is kept.</summary>
    public BitmapSource Render(ShotEdits edits)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, edits.Crop.W, edits.Crop.H));
            dc.PushTransform(new TranslateTransform(-edits.Crop.X, -edits.Crop.Y));
            Draw(dc, edits.Marks, edits.StepNumber);
            dc.Pop();
        }
        var drawn = new RenderTargetBitmap((int)edits.Crop.W, (int)edits.Crop.H, 96, 96, PixelFormats.Pbgra32);
        drawn.Render(visual);
        var result = new FormatConvertedBitmap(drawn, PixelFormats.Bgr32, null, 0);   // a screenshot has nothing see-through in it
        result.Freeze();
        return result;
    }
}
