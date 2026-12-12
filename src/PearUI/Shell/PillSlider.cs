using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PearUI.Shell;

/// <summary>
/// macOS Control Center slider: one rounded pill, a white fill whose rounded end is the knob, and the
/// symbol (sun / speaker) inside the white part so it is always readable. Value is 0–100.
/// Drag or click anywhere on it; the mouse wheel nudges it.
/// </summary>
public sealed class PillSlider : Grid
{
    private const double H = 26;

    private readonly Border _track = new() { CornerRadius = new CornerRadius(H / 2) };
    private readonly Border _fill = new()
    {
        CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left,
        Background = new SolidColorBrush(Color.FromRgb(0xFA, 0xFA, 0xFA)),
    };
    private readonly Border _knob = new()
    {
        Width = H, Height = H, CornerRadius = new CornerRadius(H / 2), HorizontalAlignment = HorizontalAlignment.Left,
        Background = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0, 0, 0)), BorderThickness = new Thickness(0.5),
        Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 0.5, Direction = 0, Opacity = 0.22 },
    };
    private readonly GlassIcon _icon = new()
    {
        Size = 16, Margin = new Thickness((H - 16) / 2, 0, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
        Foreground = new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x73)),
    };

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(PillSlider),
        new FrameworkPropertyMetadata(0.0, (d, _) => ((PillSlider)d).UpdateLayoutParts()));

    /// <summary>0–100.</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, Math.Clamp(value, 0, 100));
    }

    /// <summary>Raised only when the user moves the slider (not when Value is set in code).</summary>
    public event EventHandler<double> UserChanged;

    /// <summary>Raised when a drag begins, before the value changes.</summary>
    public event EventHandler DragStarted;

    /// <summary>The symbol was clicked. With a handler it is a button of its own (sliding can still start on it); without one it is part of the slider.</summary>
    public event EventHandler IconClicked
    {
        add { _iconClicked += value; _iconArea.Visibility = Visibility.Visible; }
        remove => _iconClicked -= value;
    }
    private EventHandler _iconClicked;
    private double _pressedIconAt = -1;   // where the symbol was pressed, until that turns into sliding

    private readonly Border _iconArea = new()
    {
        Width = H + 4, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
    };

    public string IconTip { set => _iconArea.ToolTip = value; }

    public string Glyph
    {
        get => _icon.Text;
        set => _icon.Text = value;
    }

    public PillSlider()
    {
        Height = H;
        Background = Brushes.Transparent; // whole area is clickable
        Cursor = Cursors.Arrow;
        _track.SetResourceReference(Border.BackgroundProperty, "Brush.SliderTrack");
        Children.Add(_track);
        Children.Add(_fill);
        Children.Add(_knob);
        Children.Add(_icon);
        Children.Add(_iconArea);
        SizeChanged += (_, _) => UpdateLayoutParts();
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
    }

    private void UpdateLayoutParts()
    {
        double w = ActualWidth;
        if (w <= H) return;
        double x = (w - H) * Value / 100.0; // knob's left edge
        _fill.Width = x + H;
        _knob.Margin = new Thickness(x, 0, 0, 0);
    }

    private void SetFromPointer(double px)
    {
        double w = ActualWidth;
        if (w <= H) return;
        double v = Math.Clamp((px - H / 2) / (w - H) * 100.0, 0, 100);
        Value = v;
        UserChanged?.Invoke(this, v);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled) return;
        double x = e.GetPosition(this).X;
        bool icon = _iconClicked != null && x <= _iconArea.Width;
        // Before the capture: taking it sends a mouse move at once, which would count as sliding.
        if (icon) _pressedIconAt = x;
        else DragStarted?.Invoke(this, EventArgs.Empty);
        CaptureMouse();
        if (!icon) SetFromPointer(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        double x = e.GetPosition(this).X;
        if (_pressedIconAt >= 0)
        {
            if (Math.Abs(x - _pressedIconAt) < 5) return;   // still a click
            _pressedIconAt = -1;
            DragStarted?.Invoke(this, EventArgs.Empty);
        }
        SetFromPointer(x);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool icon = _pressedIconAt >= 0;
        _pressedIconAt = -1;
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (icon) _iconClicked?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!IsEnabled) return;
        DragStarted?.Invoke(this, EventArgs.Empty);
        Value += e.Delta > 0 ? 5 : -5;
        UserChanged?.Invoke(this, Value);
        e.Handled = true;
    }
}
