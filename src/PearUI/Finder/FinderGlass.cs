using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.Native;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>
/// Finder's look in this fork, after macOS 26: the sidebar is a rounded pane of glass inside a solid window, and the buttons of the toolbar
/// sit together in glass capsules. The files themselves stay on a solid surface, where names are easy to read.
/// </summary>
internal sealed partial class FinderWindow
{
    private const double SidebarWidth = 216, SidebarInset = 8, SidebarRadius = 14, BarHeight = 52;

    // Room above the sidebar's first row: only as much as the window needs to be grabbed there, or the red, yellow and green buttons when they are on that side.
    private double SidebarTop => _lightsRight != _rightToLeft ? 24 : BarHeight;

    /// <summary>The accent colour, made lighter (or darker) until it can be seen on the window.</summary>
    private static Brush AccentInk
    {
        get
        {
            var c = ThemeManager.Accent;
            double Light(Color q) => (0.299 * q.R + 0.587 * q.G + 0.114 * q.B) / 255;
            byte to = Dark ? (byte)255 : (byte)0;
            for (int i = 0; i < 12 && (Dark ? Light(c) < 0.6 : Light(c) > 0.5); i++)
                c = Color.FromRgb((byte)(c.R + (to - c.R) * 0.12), (byte)(c.G + (to - c.G) * 0.12), (byte)(c.B + (to - c.B) * 0.12));
            return new SolidColorBrush(c);
        }
    }

    private readonly Surface _surface = new();
    private readonly Border _sidebarPane = new() { Margin = new Thickness(SidebarInset), CornerRadius = new CornerRadius(SidebarRadius), BorderThickness = new Thickness(1) };
    private readonly List<Border> _capsules = new();

    /// <summary>Buttons that belong together, in one capsule of glass.</summary>
    private Border Capsule(params UIElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in buttons) row.Children.Add(b);
        var capsule = new Border { Child = row, Height = 32, Padding = new Thickness(2), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
        _capsules.Add(capsule);
        return capsule;
    }

    /// <summary>Colours for the theme that is on.</summary>
    private void PaintGlass()
    {
        // Light from above: a bright edge at the top that fades down the sides and comes back, weaker, at the bottom.
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        Color Edge(double dark, double light) => Dark ? Color.FromArgb((byte)(dark * 255), 255, 255, 255) : Color.FromArgb((byte)(light * 255), 0, 0, 0);
        rim.GradientStops.Add(new GradientStop(Edge(0.30, 0.07), 0));
        rim.GradientStops.Add(new GradientStop(Edge(0.10, 0.09), 0.5));
        rim.GradientStops.Add(new GradientStop(Edge(0.18, 0.14), 1));
        rim.Freeze();

        _sidebarPane.BorderBrush = rim;
        _sidebarPane.Background = Backdrop.BlurAvailable ? (Dark ? InkBrush(0.03) : Brushes.Transparent) : InkBrush(0.05);
        foreach (var c in _capsules)
        {
            c.BorderBrush = rim;
            c.Background = Dark ? InkBrush(0.09) : new SolidColorBrush(Color.FromArgb(0x0D, 0, 0, 0));
        }
        _surface.Fill = new SolidColorBrush(Dark ? Color.FromArgb(0xF6, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xF8, 0xFC, 0xFC, 0xFD));
        _surface.OnRight = _rightToLeft;
        _surface.InvalidateVisual();
    }

    /// <summary>The window's solid surface, with a hole where the sidebar is.</summary>
    private sealed class Surface : FrameworkElement
    {
        public Brush Fill;
        public bool OnRight;

        public Surface() => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            double x = OnRight ? ActualWidth - SidebarWidth : 0;
            var hole = new Rect(x + SidebarInset, SidebarInset, SidebarWidth - 2 * SidebarInset, Math.Max(0, ActualHeight - 2 * SidebarInset));
            dc.DrawGeometry(Fill, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(RenderSize)), new RectangleGeometry(hole, SidebarRadius, SidebarRadius)));
        }
    }
}
