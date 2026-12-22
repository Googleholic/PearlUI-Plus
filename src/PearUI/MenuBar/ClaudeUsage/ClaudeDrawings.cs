using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>Colours and shapes the bar item and the card share.</summary>
internal static class ClaudeLook
{
    public static readonly Brush Orange = Frozen(Color.FromRgb(0xE0, 0x7A, 0x52)), Red = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A)), Amber = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));

    private static readonly double[] Rays = { 1, 0.86, 0.95, 0.84, 1, 0.9, 0.96, 0.84, 1, 0.88, 0.94, 0.86 };

    /// <summary>A simple starburst, drawn here: not Anthropic's logo file.</summary>
    public static void Mark(DrawingContext dc, Brush ink, Point centre, double size)
    {
        var pen = new Pen(ink, size * 0.085) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        double r = size / 2 - pen.Thickness / 2;
        for (int i = 0; i < Rays.Length; i++)
        {
            double a = (i * 360.0 / Rays.Length - 86) * Math.PI / 180;
            dc.DrawLine(pen, centre, new(centre.X + Math.Cos(a) * r * Rays[i], centre.Y + Math.Sin(a) * r * Rays[i]));
        }
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}

/// <summary>Draws in the text colour of where it is: on the bar that is the ink chosen for that display's wallpaper.</summary>
internal abstract class InkElement : FrameworkElement
{
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register("Ink", typeof(Brush), typeof(InkElement),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    protected InkElement() => SetResourceReference(InkProperty, "Brush.Text");
}

internal sealed class ClaudeMark : InkElement
{
    public ClaudeMark(double size) { Width = Height = size; VerticalAlignment = VerticalAlignment.Center; }
    protected override void OnRender(DrawingContext dc) => ClaudeLook.Mark(dc, Ink, new(Width / 2, Height / 2), Width);
}

/// <summary>
/// The menu bar item: the mark (amber when a session wants you) with the number of sessions at work, and the weekly and monthly bars one above the other. Drawn like the bar's own symbols: only the ink of that
/// display, plain weight, and what is not filled dimmed as far as <see cref="ActivityRing"/> and <see cref="Shell.GlassIcon"/> dim it.
/// </summary>
internal sealed class ClaudeBarItem : InkElement
{
    private const double MarkSize = 15, LabelX = 21, BarX = 35, BarW = 42, BarH = 4.5, Font = 10.5, Dim = 0.28;
    private const double Narrow = 109, Digit = 6, DigitGap = 4;
    private double? _week, _month;
    private int _working;
    private bool _needsYou;

    public ClaudeBarItem() { Width = Narrow; Height = 22; }

    private double Shift => _working == 0 ? 0 : _working.ToString(CultureInfo.InvariantCulture).Length * Digit + DigitGap;

    public void ShowSessions(int working, bool needsYou)
    {
        if (working == _working && needsYou == _needsYou) return;
        (_working, _needsYou) = (working, needsYou);
        Width = Narrow + Shift;
        InvalidateVisual();
    }

    public void Show(double? week, double? month)
    {
        if (week == _week && month == _month) return;
        (_week, _month) = (week, month);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        ClaudeLook.Mark(dc, _needsYou ? ClaudeLook.Amber : Ink, new(MarkSize / 2, Height / 2), MarkSize);
        if (_working > 0)
        {
            var count = Text(_working.ToString(CultureInfo.InvariantCulture));
            dc.DrawText(count, new(MarkSize + 3, (Height - count.Height) / 2));
        }
        dc.PushTransform(new TranslateTransform(Shift, 0));
        Row(dc, 5.5, "W", _week);
        Row(dc, 16.5, "M", _month);
        dc.Pop();
    }

    private void Row(DrawingContext dc, double y, string label, double? percent)
    {
        var name = Text(label);
        dc.DrawText(name, new(LabelX + (10 - name.Width) / 2, y - name.Height / 2));
        double r = BarH / 2, top = y - r;
        dc.PushOpacity(Dim);
        dc.DrawRoundedRectangle(Ink, null, new Rect(BarX, top, BarW, BarH), r, r);
        dc.Pop();
        if (percent > 0)
            dc.DrawRoundedRectangle(percent >= UsageText.High ? ClaudeLook.Red : Ink, null, new Rect(BarX, top, Math.Max(BarH, BarW * Math.Min(1, percent.Value / 100)), BarH), r, r);
        var number = Text(UsageText.Percent(percent));
        dc.DrawText(number, new(Narrow - number.Width, y - number.Height / 2));
    }

    private FormattedText Text(string s) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Font, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

/// <summary>
/// A bar of the card: the pill of <see cref="Shell.PillSlider"/> (height, ends, track, and the hairline round its knob) with an orange fill and
/// no knob, since it can't be moved. The fill is the true share of the width, but never less than a round dot. The mark is where even use would be by now.
/// </summary>
internal sealed class ClaudeUsageBar : Grid
{
    private const double H = 26, MarkWidth = 2.5;

    private readonly Border _track = new() { CornerRadius = new CornerRadius(H / 2), BorderThickness = new Thickness(0.5) };
    private readonly Border _fill = new()
    {
        CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left,
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0, 0, 0)), BorderThickness = new Thickness(0.5),
    };
    private readonly Border _mark = new() { Width = MarkWidth, Height = 14, CornerRadius = new CornerRadius(MarkWidth / 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private double? _percent, _pace;

    public ClaudeUsageBar()
    {
        Height = H;
        Background = Brushes.Transparent;   // the tooltip works on all of it
        _track.SetResourceReference(Border.BackgroundProperty, "Brush.SliderTrack");
        _track.SetResourceReference(Border.BorderBrushProperty, "Brush.SliderEdge");
        _mark.SetResourceReference(Border.BackgroundProperty, "Brush.Text");
        Children.Add(_track);
        Children.Add(_fill);
        Children.Add(_mark);
        SizeChanged += (_, _) => Place();
    }

    public void Show(double? percent, double? pace)
    {
        (_percent, _pace) = (percent, pace);
        Place();
    }

    private void Place()
    {
        double w = ActualWidth;
        _fill.Visibility = _percent > 0 ? Visibility.Visible : Visibility.Collapsed;
        _mark.Visibility = _pace == null ? Visibility.Collapsed : Visibility.Visible;
        if (w <= H) return;
        double Share(double part) => Math.Round(w * Math.Clamp(part, 0, 1), 1);   // rounded: the clock asks every second, and only a visible step should draw
        _fill.Width = Math.Max(H, Share((_percent ?? 0) / 100));
        _fill.Background = _percent >= UsageText.High ? ClaudeLook.Red : ClaudeLook.Orange;
        _mark.Margin = new Thickness(Math.Clamp(Share(_pace ?? 0) - MarkWidth / 2, H / 4, w - H / 4 - MarkWidth), 0, 0, 0);
    }
}
