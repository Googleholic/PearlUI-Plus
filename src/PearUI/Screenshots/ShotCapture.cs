using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Screenshots;

/// <summary>
/// Takes a screenshot: every screen freezes, then you drag a box, click a window, or press Enter for the whole screen. The picture is on the
/// clipboard and in the Screenshots folder at once, and <see cref="ShotPreview"/> offers it for marking up.
/// </summary>
internal sealed class ShotCapture : Window
{
    private static readonly List<ShotCapture> Open = new();

    /// <summary>A screenshot the way Settings → General says: PearUI's own, or Windows' Snipping Tool.</summary>
    public static void Start()
    {
        if (!SettingsStore.Current.ScreenshotTool) { Win32.PressKeys(Win32.VK_LWIN, 0x10 /*Shift*/, (byte)'S'); return; }
        if (Open.Count > 0) { Cancel(); return; }
        try
        {
            if (ShotPreview.CloseAll()) DwmFlush();   // the last one's preview is not part of this picture
            // Every screen is photographed, and the windows noted, before the first window of this covers them.
            var windows = WindowsOnScreen();
            var shots = Forms.Screen.AllScreens.Select(s => (Screen: s, Shot: TextGrab.Photograph(s.Bounds))).ToList();
            foreach (var (screen, shot) in shots) Open.Add(new ShotCapture(screen, shot, windows));
            foreach (var w in Open) w.Show();
            var here = Open.FirstOrDefault(w => w._screen.Bounds.Contains(Forms.Cursor.Position)) ?? Open[0];
            here.Activate();
            Win32.ActivateWindow(here.Handle);
            here.Point(Mouse.GetPosition(here));
        }
        catch (Exception ex) { ErrorLog.Note(ex); Cancel(); ShortcutToast.Show(Loc.T("Screenshot"), ex.Message); }
    }

    private static void Cancel()
    {
        var all = Open.ToList();
        Open.Clear();
        foreach (var w in all) w.Close();
    }

    /// <summary>The ordinary windows that can be seen, the front one first, in screen pixels.</summary>
    private static List<Area> WindowsOnScreen()
    {
        var found = new List<Area>();
        Win32.EnumWindows((h, _) =>
        {
            if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h) || Win32.IsCloaked(h)) return true;
            if ((Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64() & (Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | 0x20 /* clicks go through it */)) != 0) return true;
            var name = new System.Text.StringBuilder(64);
            Win32.GetClassName(h, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW") return true;   // the desktop
            var r = Win32.GetFrameBounds(h);
            if (r.Width > 40 && r.Height > 30) found.Add(new Area(r.Left, r.Top, r.Width, r.Height));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private readonly Forms.Screen _screen;
    private readonly System.Drawing.Bitmap _shot;
    private readonly List<Area> _windows;
    private readonly RectangleGeometry _all = new(), _hole = new();
    private readonly Border _box = new() { BorderThickness = new Thickness(1.5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private readonly Border _size, _hint;
    private readonly TextBlock _sizeText = new() { Foreground = Brushes.White, FontSize = 12 };
    private Point? _from;
    private bool _dragging;

    private IntPtr Handle => new WindowInteropHelper(this).Handle;
    private double Kx => _shot.Width / Math.Max(1, ActualWidth);
    private double Ky => _shot.Height / Math.Max(1, ActualHeight);

    private ShotCapture(Forms.Screen screen, System.Drawing.Bitmap shot, List<Area> windows)
    {
        _screen = screen;
        _shot = shot;
        _windows = windows;
        Title = "PearUI Screenshot";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(FontFamilyProperty, "Font.UI");
        _box.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent");

        Border Pill(UIElement child, double radius, Thickness padding) => new()
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x24)), CornerRadius = new CornerRadius(radius), Padding = padding,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Child = child,
        };
        _hint = Pill(new TextBlock { Text = Loc.T("Drag a box, or click a window  ·  Enter for the whole screen  ·  Esc to cancel"), Foreground = Brushes.White, FontSize = 14 }, 17, new Thickness(18, 8, 18, 9));
        _hint.HorizontalAlignment = HorizontalAlignment.Center;
        _hint.Margin = new Thickness(0, 70, 0, 0);
        _size = Pill(_sizeText, 7, new Thickness(8, 3, 8, 4));
        _size.HorizontalAlignment = HorizontalAlignment.Left;
        _size.Visibility = Visibility.Collapsed;

        var root = new Grid();
        root.Children.Add(new Image { Source = ShotStore.FromGdi(shot), Stretch = Stretch.Fill });
        root.Children.Add(new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(0x59, 0, 0, 0)), Data = new CombinedGeometry(GeometryCombineMode.Exclude, _all, _hole) });
        root.Children.Add(_box);
        root.Children.Add(_size);
        root.Children.Add(_hint);
        Content = root;

        SizeChanged += (_, _) => _all.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        SourceInitialized += (_, _) =>
        {
            Win32.AddExStyle(Handle, Win32.WS_EX_TOOLWINDOW);
            SetProp(Handle, "NonRudeHWND", new IntPtr(1));   // not a full-screen app: the menu bar and the Dock stay as they are
            for (int i = 0; i < 2; i++) Cover();             // twice: the first move can change the window's scale, and WPF then resizes it
        };
        ContentRendered += (_, _) => Cover();
        Deactivated += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => { if (Open.Contains(this) && !Open.Any(w => w.IsActive)) Cancel(); });
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Cancel(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var here = Open.FirstOrDefault(w => w._screen.Bounds.Contains(Forms.Cursor.Position)) ?? this;
                here.Take(new Area(0, 0, here._shot.Width, here._shot.Height));
            }
        };
        MouseRightButtonUp += (_, _) => Cancel();
        MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(this); _dragging = false; _hint.Visibility = Visibility.Collapsed; CaptureMouse(); };
        MouseMove += (_, e) => Move(e.GetPosition(this));
        MouseLeave += (_, _) => { if (_from == null) Show(null, false); };
        MouseLeftButtonUp += (_, e) => Finish(e.GetPosition(this));
        Closed += (_, _) => _shot.Dispose();
    }

    private void Cover()
    {
        var b = _screen.Bounds;
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, Win32.SWP_NOACTIVATE);
    }

    private void Move(Point p)
    {
        if (!IsActive && IsMouseOver && _from == null) Activate();   // so Esc and Enter work on whichever screen the pointer is
        if (_from is not { } from) { Point(p); return; }
        if (!_dragging && (p - from).Length < 5) return;   // still a click
        _dragging = true;
        Show(Dragged(from, p), true);
    }

    /// <summary>Shows what a click here would take.</summary>
    private void Point(Point p) => Show(Under(p), false);

    private Area Dragged(Point a, Point b) =>
        Area.Between(new Dot(a.X * Kx, a.Y * Ky), new Dot(b.X * Kx, b.Y * Ky)).Within(new Area(0, 0, _shot.Width, _shot.Height)).Snapped();

    /// <summary>The window under the pointer, or the whole screen where there is none, in this picture's pixels.</summary>
    private Area Under(Point p)
    {
        var b = _screen.Bounds;
        var screen = new Area(b.Left, b.Top, b.Width, b.Height);
        var hit = ShotTarget.WindowAt(_windows, new Dot(b.Left + p.X * Kx, b.Top + p.Y * Ky), screen) ?? screen;
        return new Area(hit.X - b.Left, hit.Y - b.Top, hit.W, hit.H);
    }

    private void Show(Area? part, bool size)
    {
        _box.Visibility = part == null ? Visibility.Collapsed : Visibility.Visible;
        _size.Visibility = size && part != null ? Visibility.Visible : Visibility.Collapsed;
        if (part is not { } a) { _hole.Rect = Rect.Empty; return; }
        var r = new Rect(a.X / Kx, a.Y / Ky, a.W / Kx, a.H / Ky);
        _hole.Rect = r;
        _box.Margin = new Thickness(r.X, r.Y, 0, 0);
        _box.Width = r.Width;
        _box.Height = r.Height;
        if (!size) return;
        _sizeText.Text = $"{a.W:0} × {a.H:0}";
        _size.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double below = r.Bottom + 8, height = _size.DesiredSize.Height - _size.Margin.Top;
        _size.Margin = new Thickness(Math.Clamp(r.X, 4, Math.Max(4, ActualWidth - 110)), below + height > ActualHeight - 4 ? Math.Max(4, r.Bottom - height - 8) : below, 0, 0);
    }

    private void Finish(Point to)
    {
        if (_from is not { } from) return;
        _from = null;
        ReleaseMouseCapture();
        var part = _dragging ? Dragged(from, to) : Under(to);
        _dragging = false;
        if (part.W < 4 || part.H < 4) { Point(to); return; }
        Take(part);
    }

    private async void Take(Area part)
    {
        BitmapSource picture;
        var screen = _screen;
        double scale = Win32.GetScaleForScreen(screen);
        using (var piece = _shot.Clone(new System.Drawing.Rectangle((int)part.X, (int)part.Y, (int)part.W, (int)part.H), System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            picture = ShotStore.FromGdi(piece);
        Cancel();
        var png = ShotStore.PngAsync(picture);   // once, for the file and the clipboard
        var saving = ShotStore.SaveAsync(picture, null, png);
        ShotPreview.Show(picture, saving, screen, scale);
        bool copied = await ShotStore.CopyAsync(picture, png);
        try { await saving; }
        catch (Exception ex) { ShortcutToast.Show(Loc.T("Screenshot"), Loc.F("It could not be saved: {0}", ex.Message)); return; }
        if (!copied) ShortcutToast.Show(Loc.T("Screenshot"), Loc.T("Saved, but another app is using the clipboard."));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr h, string name, IntPtr value);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
}
