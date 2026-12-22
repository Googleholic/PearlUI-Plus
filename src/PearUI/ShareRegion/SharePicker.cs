using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Tiling;

namespace PearUI.ShareRegion;

/// <summary>Darkens one screen and lets the user mark the part to share: three ready ones, or a box drawn with the mouse.</summary>
internal sealed class SharePicker : Window
{
    private static SharePicker _open;

    public static void Ask(TileRect screen, double scale, Action<TileRect> then)
    {
        if (_open != null) { _open.Close(); return; }
        _open = new SharePicker(screen, scale, then);
        _open.Show();
        _open.Activate();
        Win32.ActivateWindow(new WindowInteropHelper(_open).Handle);
    }

    private readonly TileRect _screen;
    private readonly double _scale;
    private readonly Action<TileRect> _then;
    private readonly RectangleGeometry _hole = new(), _plate = new() { RadiusX = 22, RadiusY = 22 };   // the glass lies under this window: nothing dark over it
    private readonly Rectangle _box = new() { Stroke = Brushes.White, StrokeThickness = 2, Visibility = Visibility.Collapsed };
    private readonly Border _help = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(28, 22, 28, 22), CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Cursor = Cursors.Arrow };
    private Point? _from;
    private TileRect _marked;
    private bool _done;

    private SharePicker(TileRect screen, double scale, Action<TileRect> then)
    {
        (_screen, _scale, _then) = (screen, scale, then);
        Title = "PearUI Share";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        SetResourceReference(FontFamilyProperty, "Font.UI");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        WindowStartupLocation = WindowStartupLocation.Manual;

        var all = new RectangleGeometry(new Rect(0, 0, screen.W / scale, screen.H / scale));
        var dark = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), Data = new CombinedGeometry(GeometryCombineMode.Exclude, all, new GeometryGroup { FillRule = FillRule.Nonzero, Children = { _hole, _plate } }) };
        var canvas = new Canvas();
        canvas.Children.Add(_box);

        var help = new StackPanel();
        help.Children.Add(new TextBlock { Text = Loc.T("Draw a box around the part to share"), FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        help.Children.Add(new TextBlock { Text = Loc.T("It has the shape of a normal screen. Hold Shift for any shape. Esc cancels."), Opacity = 0.7, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 18) });
        var ready = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        string[] names = screen.W >= screen.H ? new[] { "Left Part", "Middle Part", "Right Part" } : new[] { "Top Part", "Middle Part", "Bottom Part" };
        for (int i = 0; i < 3; i++)
        {
            var part = ShareGeometry.Part(screen, i);
            var b = new Button { Content = Loc.T(names[i]), Margin = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand };
            b.SetResourceReference(StyleProperty, "FlatButton");
            b.MouseEnter += (_, _) => Mark(part);
            b.MouseLeave += (_, _) => { if (_from == null && !_done) Mark(default); };
            b.Click += (_, _) => Finish(part);
            ready.Children.Add(b);
        }
        help.Children.Add(ready);
        _help.Child = help;
        _help.SetResourceReference(Border.BackgroundProperty, "Brush.LiquidFill");
        _help.SetResourceReference(Border.BorderBrushProperty, "Brush.LiquidRim");
        LiquidGlass.SetRadius(_help, 22);
        _help.MouseLeftButtonDown += (_, e) => e.Handled = true;   // a box starts outside it

        // Not quite clear: Windows lets a click through where a window is, and it would land on what is behind.
        var grid = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        grid.Children.Add(dark);
        grid.Children.Add(canvas);
        grid.Children.Add(_help);
        Content = grid;

        void Plate() => _plate.Rect = _help.IsVisible && IsAncestorOf(_help) ? _help.TransformToAncestor(this).TransformBounds(new Rect(_help.RenderSize)) : Rect.Empty;
        _help.SizeChanged += (_, _) => Plate();
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Plate);
        _help.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Plate);

        SourceInitialized += (_, _) => Win32.SetWindowPos(new WindowInteropHelper(this).Handle, Win32.HWND_TOPMOST, screen.X, screen.Y, screen.W, screen.H, Win32.SWP_NOACTIVATE);
        MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(this); _help.Visibility = Visibility.Collapsed; CaptureMouse(); };
        MouseMove += (_, e) => { if (_from != null) Draw(e.GetPosition(this)); };
        MouseLeftButtonUp += (_, e) =>
        {
            if (_from == null) return;
            Draw(e.GetPosition(this));
            _from = null;
            ReleaseMouseCapture();
            if (ShareGeometry.LargeEnough(_marked)) Finish(_marked);
            else { Mark(default); _help.Visibility = Visibility.Visible; }   // a click, or too small to read
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        Deactivated += (_, _) => { if (!_done) Close(); };
        Closing += (_, _) => _done = true;
        Closed += (_, _) => { if (_open == this) _open = null; };
    }

    private void Draw(Point to)
    {
        int X(double x) => _screen.X + (int)Math.Round(x * _scale);
        int Y(double y) => _screen.Y + (int)Math.Round(y * _scale);
        Mark(ShareGeometry.Drag(_screen, X(_from.Value.X), Y(_from.Value.Y), X(to.X), Y(to.Y), free: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
    }

    private void Mark(TileRect r)
    {
        _marked = r;
        var shown = r.W > 0 ? new Rect((r.X - _screen.X) / _scale, (r.Y - _screen.Y) / _scale, r.W / _scale, r.H / _scale) : new Rect(0, 0, 0, 0);
        _hole.Rect = shown;
        _box.Visibility = r.W > 0 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_box, shown.X);
        Canvas.SetTop(_box, shown.Y);
        (_box.Width, _box.Height) = (shown.Width, shown.Height);
    }

    private void Finish(TileRect region)
    {
        _done = true;
        Close();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => _then(region));
    }
}
