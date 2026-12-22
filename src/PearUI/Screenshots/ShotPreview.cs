using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Screenshots;

/// <summary>The small picture that sits in the corner after a screenshot: click it to mark it up, drag it into another app, or leave it and it goes away.</summary>
internal sealed class ShotPreview : OverlayWindow
{
    private const double MaxWide = 240, MaxHigh = 170;
    private static readonly List<ShotPreview> Live = new();

    /// <summary>True when there was one to close.</summary>
    public static bool CloseAll()
    {
        var all = Live.ToList();
        foreach (var p in all) p.Close();
        return all.Count > 0;
    }

    public static void Show(BitmapSource picture, Task<string> saving, Forms.Screen screen, double scale)
    {
        CloseAll();
        var p = new ShotPreview(picture, saving, screen, scale);
        Live.Add(p);
        p.Show();
    }

    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly TranslateTransform _slide = new();
    private Point? _pressed;
    private bool _busy;

    private ShotPreview(BitmapSource picture, Task<string> saving, Forms.Screen screen, double scale) : base(SurfaceKind.Transparent, noActivate: true)
    {
        Title = "PearUI Screenshot Preview";
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        double fit = Math.Min(1 / scale, Math.Min(MaxWide / picture.PixelWidth, MaxHigh / picture.PixelHeight));
        double w = Math.Max(90, picture.PixelWidth * fit), h = Math.Max(56, picture.PixelHeight * fit);
        var image = new Image { Source = picture, Width = w, Height = h, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        // A round button in a corner of the picture, there while the pointer is.
        Border Dot(string glyph, string tip, HorizontalAlignment side, Action click)
        {
            var b = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(5), Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x20, 0x20, 0x24)),
                HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden, ToolTip = Loc.T(tip), Cursor = Cursors.Hand,
                Child = new TextBlock { Text = glyph, FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ((TextBlock)b.Child).SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.T(tip));
            b.MouseLeftButtonDown += (_, e) => e.Handled = true;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            return b;
        }
        var close = Dot("\uE8BB", "Close", HorizontalAlignment.Left, Leave);
        var text = Dot("\uE8D2", "Copy the text in it", HorizontalAlignment.Right, () => { Leave(); _ = TextGrab.CopyTextAsync(ShotStore.ToGdi(picture)); });

        var pin = Dot("\uE718", "Pin on top of other windows", HorizontalAlignment.Right, () => { Leave(); ShotPin.Pin(picture, screen); });
        pin.Margin = new Thickness(5, 5, 31, 5);   // beside the other one

        var inside = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, w, h), 9, 9) };
        inside.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2E)) });
        inside.Children.Add(image);
        inside.Children.Add(close);
        inside.Children.Add(text);
        inside.Children.Add(pin);
        var card = new Border
        {
            Margin = new Thickness(22), CornerRadius = new CornerRadius(12), Padding = new Thickness(3), Background = Brushes.White, Cursor = Cursors.Hand, Child = inside, RenderTransform = _slide,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 3, Direction = 270, Opacity = 0.45 },
            ToolTip = Loc.T("Click to mark it up, or drag it into another app"),
        };
        System.Windows.Automation.AutomationProperties.SetName(card, Loc.T("Click to mark it up, or drag it into another app"));
        Content = card;

        card.MouseEnter += (_, _) => { _leave.Stop(); close.Visibility = text.Visibility = pin.Visibility = Visibility.Visible; };
        card.MouseLeave += (_, _) => { if (!_busy) _leave.Start(); close.Visibility = text.Visibility = pin.Visibility = Visibility.Hidden; };
        card.MouseLeftButtonDown += (_, e) => { _pressed = e.GetPosition(this); card.CaptureMouse(); };
        card.MouseMove += async (_, e) =>
        {
            if (_pressed is not { } from || e.LeftButton != MouseButtonState.Pressed || _busy) return;
            if ((e.GetPosition(this) - from).Length < 6) return;
            _pressed = null;
            _busy = true;
            try
            {
                card.ReleaseMouseCapture();
                string file = await saving;   // nearly always there already
                if (Mouse.LeftButton != MouseButtonState.Pressed) return;
                var data = new DataObject(DataFormats.FileDrop, new[] { file });
                // Copy only: dropping it in a folder must not take it out of Screenshots.
                if (DragDrop.DoDragDrop(card, data, DragDropEffects.Copy) != DragDropEffects.None) Leave();
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            finally { _busy = false; if (!card.IsMouseOver) _leave.Start(); }
        };
        card.MouseLeftButtonUp += async (_, _) =>
        {
            card.ReleaseMouseCapture();
            if (_pressed == null || _busy) return;
            _pressed = null;
            _busy = true;
            string file = null;
            try { file = await saving; } catch (Exception quiet) { ErrorLog.Note(quiet); }   // the editor can still save it somewhere else
            Close();
            ShotEditor.Open(picture, file, scale);
        };

        _leave.Tick += (_, _) => { if (!_busy && !card.IsMouseOver) Leave(); };
        Loaded += (_, _) =>
        {
            int pw = (int)Math.Ceiling(ActualWidth * DpiScale), ph = (int)Math.Ceiling(ActualHeight * DpiScale);
            var area = screen.WorkingArea;
            void Place() => PlacePx(area.Right - pw, area.Bottom - ph, pw, ph);
            Place();
            // On a screen with another scale the window has just changed size: measure and place it again.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { pw = (int)Math.Ceiling(ActualWidth * DpiScale); ph = (int)Math.Ceiling(ActualHeight * DpiScale); Place(); });
            _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(60, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            _leave.Start();
        };
        Closed += (_, _) => { _leave.Stop(); Live.Remove(this); };
    }

    private void Leave()
    {
        _leave.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(60, TimeSpan.FromMilliseconds(180)));
    }
}
