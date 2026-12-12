using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PearUI.Core;

namespace PearUI.MenuBar;

/// <summary>A small progress ring: filled as far as it is known, a slowly turning arc while it isn't, then a tick or an exclamation mark.</summary>
internal sealed class ActivityRing : FrameworkElement
{
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(ActivityRing),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
    private static readonly Brush Green = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));

    private readonly RotateTransform _turn = new();
    private ActivityState _state;
    private double? _fraction;
    private bool _turning;

    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }

    public ActivityRing(double size)
    {
        Width = Height = size;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _turn;
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(InkProperty, "Brush.Text");
        IsVisibleChanged += (_, _) => Turn();   // a bar that is tucked away, or behind a game, has nothing to turn for
    }

    public void Show(ActivityState state, double? fraction)
    {
        if (state == _state && fraction is double a && _fraction is double b && Math.Abs(a - b) < 0.004 || state == _state && fraction == _fraction) return;
        (_state, _fraction) = (state, fraction);
        Turn();
        InvalidateVisual();
    }

    private void Turn()
    {
        bool turn = IsVisible && _state == ActivityState.Running && _fraction == null && !Efficiency.Active;
        if (turn == _turning) return;
        _turning = turn;
        if (!turn) { _turn.BeginAnimation(RotateTransform.AngleProperty, null); return; }
        var a = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(2.4)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(a, 24);   // at this size and pace more frames can't be seen, and the whole bar is drawn for each
        _turn.BeginAnimation(RotateTransform.AngleProperty, a);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Width, stroke = Math.Max(1.8, size / 8), r = (size - stroke) / 2;
        var c = new Point(size / 2, size / 2);
        if (_state != ActivityState.Running)
        {
            bool done = _state == ActivityState.Done;
            dc.DrawEllipse(done ? Green : Red, null, c, size / 2, size / 2);
            var white = Pen(Brushes.White, size / 8.5);
            if (done)
            {
                dc.DrawLine(white, new(size * 0.28, size * 0.52), new(size * 0.44, size * 0.68));
                dc.DrawLine(white, new(size * 0.44, size * 0.68), new(size * 0.73, size * 0.34));
            }
            else
            {
                dc.DrawLine(white, new(size / 2, size * 0.25), new(size / 2, size * 0.54));
                dc.DrawLine(white, new(size / 2, size * 0.74), new(size / 2, size * 0.745));
            }
            return;
        }

        dc.PushOpacity(0.28);
        dc.DrawEllipse(null, new Pen(Ink, stroke), c, r, r);
        dc.Pop();
        double part = _fraction ?? 0.28;
        if (part <= 0.004) return;
        if (part >= 0.999) { dc.DrawEllipse(null, new Pen(Ink, stroke), c, r, r); return; }
        double angle = part * 2 * Math.PI;
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(new(c.X, c.Y - r), false, false);
            x.ArcTo(new(c.X + r * Math.Sin(angle), c.Y - r * Math.Cos(angle)), new(r, r), 0, part > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, Pen(Ink, stroke), g);
    }

    private static Pen Pen(Brush brush, double width) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
