using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Native;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>
/// Copies text out of anything on the screen (a picture, a video, an error box): the screen freezes, you drag a box, and the words in it are
/// on the clipboard. Windows' own text recognition does the reading, on this PC; nothing is sent anywhere.
/// </summary>
internal sealed class TextGrab : Window
{
    private static readonly List<TextGrab> Open = new();

    public static void Start()
    {
        if (Open.Count > 0) { Cancel(); return; }
        try
        {
            // Every screen is photographed before the first window covers one.
            var shots = Forms.Screen.AllScreens.Select(s => (Screen: s, Shot: Photograph(s.Bounds))).ToList();
            foreach (var (screen, shot) in shots) Open.Add(new TextGrab(screen, shot));
            foreach (var w in Open) w.Show();
            var here = Open.FirstOrDefault(w => w._screen.Bounds.Contains(Forms.Cursor.Position)) ?? Open[0];
            here.Activate();
            Win32.ActivateWindow(here.Handle);
        }
        catch { Cancel(); }
    }

    private static void Cancel()
    {
        var all = Open.ToList();
        Open.Clear();
        foreach (var w in all) w.Close();
    }

    internal static System.Drawing.Bitmap Photograph(System.Drawing.Rectangle area)
    {
        var bmp = new System.Drawing.Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
        return bmp;
    }

    private readonly Forms.Screen _screen;
    private readonly System.Drawing.Bitmap _shot;
    private readonly RectangleGeometry _all = new(), _hole = new();
    private readonly Border _box = new() { BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    private readonly Border _hint;
    private Point? _from;

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private TextGrab(Forms.Screen screen, System.Drawing.Bitmap shot)
    {
        _screen = screen;
        _shot = shot;
        Title = "PearUI Copy Text";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SetResourceReference(FontFamilyProperty, "Font.UI");

        IntPtr h = shot.GetHbitmap();
        BitmapSource picture;
        try { picture = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
        finally { DeleteObject(h); }
        picture.Freeze();

        _hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x20, 0x20, 0x24)), CornerRadius = new CornerRadius(17), Padding = new Thickness(18, 8, 18, 9), Margin = new Thickness(0, 70, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            Child = new TextBlock { Text = Loc.T("Drag over the text to copy  ·  Esc to cancel"), Foreground = Brushes.White, FontSize = 14 },
        };
        var root = new Grid();
        root.Children.Add(new Image { Source = picture, Stretch = Stretch.Fill });
        root.Children.Add(new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), Data = new CombinedGeometry(GeometryCombineMode.Exclude, _all, _hole) });
        root.Children.Add(_box);
        root.Children.Add(_hint);
        Content = root;

        SizeChanged += (_, _) => _all.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
        SourceInitialized += (_, _) =>
        {
            Win32.AddExStyle(Handle, Win32.WS_EX_TOOLWINDOW);
            SetProp(Handle, "NonRudeHWND", new IntPtr(1));   // not a full-screen app: the menu bar and the Dock stay as they are
            var b = _screen.Bounds;
            // Twice: the first move can change the window's scale, and WPF then resizes it.
            for (int i = 0; i < 2; i++) Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, Win32.SWP_NOACTIVATE);
        };
        ContentRendered += (_, _) =>
        {
            var b = _screen.Bounds;
            Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, Win32.SWP_NOACTIVATE);
        };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => { if (Open.Contains(this) && !Open.Any(w => w.IsActive)) Cancel(); });
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Cancel(); } };
        MouseRightButtonUp += (_, _) => Cancel();
        MouseLeftButtonDown += (_, e) => { _from = e.GetPosition(this); _hint.Visibility = Visibility.Collapsed; CaptureMouse(); };
        MouseMove += (_, e) => { if (_from is { } a) Draw(new Rect(a, e.GetPosition(this))); };
        MouseLeftButtonUp += (_, e) => Finish(e.GetPosition(this));
        Closed += (_, _) => _shot.Dispose();
    }

    private void Draw(Rect r)
    {
        r.Intersect(new Rect(0, 0, ActualWidth, ActualHeight));
        _hole.Rect = r;
        _hole.RadiusX = _hole.RadiusY = 6;
        _box.Margin = new Thickness(r.X, r.Y, 0, 0);
        _box.Width = r.Width;
        _box.Height = r.Height;
        _box.Visibility = Visibility.Visible;
    }

    private async void Finish(Point to)
    {
        if (_from is not { } from) return;
        _from = null;
        ReleaseMouseCapture();
        var r = new Rect(from, to);
        double kx = _shot.Width / ActualWidth, ky = _shot.Height / ActualHeight;
        var px = System.Drawing.Rectangle.Intersect(new System.Drawing.Rectangle(0, 0, _shot.Width, _shot.Height),
            new System.Drawing.Rectangle((int)(r.X * kx), (int)(r.Y * ky), (int)Math.Ceiling(r.Width * kx), (int)Math.Ceiling(r.Height * ky)));
        if (px.Width < 6 || px.Height < 6) { _box.Visibility = Visibility.Collapsed; _hole.Rect = Rect.Empty; return; }   // a click: try again
        var piece = _shot.Clone(px, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        Cancel();
        await CopyTextAsync(piece);
    }

    /// <summary>Reads the words in a picture, puts them on the clipboard and says what happened. The picture is used up.</summary>
    internal static async Task CopyTextAsync(System.Drawing.Bitmap piece)
    {
        string text = null, problem = null;
        try { text = await Task.Run(() => ReadAsync(piece)); }
        catch (Exception ex) { problem = ex.Message; }
        finally { piece.Dispose(); }

        if (problem != null) ShortcutToast.Show(Loc.T("Copy Text"), problem);
        else if (string.IsNullOrWhiteSpace(text)) ShortcutToast.Show(Loc.T("Copy Text"), Loc.T("No text found there"));
        else if (await CopyAsync(text)) ShortcutToast.Show(Loc.T("Copied"), Shorten(text));
        else ShortcutToast.Show(Loc.T("Copy Text"), Loc.T("Another app is using the clipboard. Try again."));
    }

    /// <summary>Another program can hold the clipboard for a moment.</summary>
    private static async Task<bool> CopyAsync(string text)
    {
        for (int i = 0; i < 6; i++)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch { await Task.Delay(80); }
        }
        return false;
    }

    private static string Shorten(string text)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length > 60 ? text[..57].TrimEnd() + "…" : text;
    }

    internal static async Task<string> ReadAsync(System.Drawing.Bitmap piece)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ?? throw new InvalidOperationException(Loc.T("Windows has no text recognition for your language"));
        // Small letters are read far better enlarged; a margin helps when the box cuts close to the words.
        double k = Math.Min(piece.Height < 1200 && piece.Width < 2400 ? 2 : 1, (OcrEngine.MaxImageDimension - 40.0) / Math.Max(piece.Width, piece.Height));
        int w = Math.Max(1, (int)(piece.Width * k)), h = Math.Max(1, (int)(piece.Height * k));
        using var big = new System.Drawing.Bitmap(w + 32, h + 32);
        using (var g = System.Drawing.Graphics.FromImage(big))
        {
            g.Clear(piece.GetPixel(0, 0));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(piece, new System.Drawing.Rectangle(16, 16, w, h));
        }
        using var stream = new MemoryStream();
        big.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);
        stream.Position = 0;
        var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
        using var picture = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(picture);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
    }

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr h, string name, IntPtr value);
}
