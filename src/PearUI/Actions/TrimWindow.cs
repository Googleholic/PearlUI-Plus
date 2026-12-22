using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>"Trim…": a picture of the video and two handles for where it starts and ends. The video itself is only read.</summary>
internal sealed class TrimWindow : OverlayWindow
{
    private const double PictureWide = 520, PictureHigh = 320, BarHigh = 34, Grip = 14;

    public static void Open(string video) => ActionUi.ShowCentered(new TrimWindow(video));

    private readonly string _video;
    private readonly CancellationTokenSource _stop = new();
    private readonly Image _picture = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _note = new() { Foreground = Brushes.White, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(30) };
    private readonly Canvas _bar = new() { Height = BarHigh, Background = Brushes.Transparent, Margin = new Thickness(0, 14, 0, 0), IsEnabled = false };
    private readonly Border _track = new() { Height = 8, CornerRadius = new CornerRadius(4) }, _kept = new() { Height = 8 };
    private readonly Border _start, _end;
    private readonly TextBlock _from = Time(HorizontalAlignment.Left), _length = Time(HorizontalAlignment.Center), _to = Time(HorizontalAlignment.Right);
    private readonly Button _trim;
    private ReelViewDetails _details;
    private ReelTrim _part;
    private bool _onStart = true;      // the handle that was moved last: the arrow keys go on with it
    private bool _held, _loading;
    private int _wanted;               // the frame to show

    private TrimWindow(string video) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
    {
        _video = video;
        Title = "PearUI Trim";
        SizeToContent = SizeToContent.WidthAndHeight;
        FallbackCornerRadius = 22;

        _note.Text = Loc.T("Loading…");
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        var stage = new Grid { Width = PictureWide, Height = PictureHigh, Clip = new RectangleGeometry(new Rect(0, 0, PictureWide, PictureHigh), 12, 12) };
        stage.Children.Add(new Border { Background = Brushes.Black });
        stage.Children.Add(_picture);
        stage.Children.Add(_note);

        _track.SetResourceReference(Border.BackgroundProperty, "Brush.Track");
        _kept.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
        _start = Handle("Start");
        _end = Handle("End");
        foreach (var part in new UIElement[] { _track, _kept, _start, _end }) _bar.Children.Add(part);
        Canvas.SetTop(_track, (BarHigh - 8) / 2);
        Canvas.SetTop(_kept, (BarHigh - 8) / 2);
        _bar.SizeChanged += (_, _) => Place();
        _bar.MouseLeftButtonDown += (_, e) =>
        {
            if (_part == null) return;
            double x = e.GetPosition(_bar).X;
            _onStart = _part.NearerFirst(FrameAt(x, true));
            _held = _bar.CaptureMouse();
            Drag(x);
        };
        _bar.MouseMove += (_, e) => { if (_held) Drag(e.GetPosition(_bar).X); };
        _bar.MouseLeftButtonUp += (_, _) => _bar.ReleaseMouseCapture();
        _bar.LostMouseCapture += (_, _) => _held = false;

        var times = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var t in new[] { _from, _length, _to }) times.Children.Add(t);
        var name = new TextBlock { Text = Path.GetFileName(video), FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = PictureWide, Margin = new Thickness(0, 0, 0, 12) };
        var hint = new TextBlock { Text = Loc.T("Drag the two ends. The arrow keys move the last one by a frame, with Shift by ten."), FontSize = 12, Opacity = 0.55, TextWrapping = TextWrapping.Wrap, MaxWidth = PictureWide, Margin = new Thickness(0, 10, 0, 0) };

        var buttons = ActionUi.Buttons();
        _trim = ActionUi.Add(buttons, Loc.T("Trim"), "AccentButton", System.Windows.Controls.Dock.Right, Go);
        _trim.IsEnabled = false;
        ActionUi.Add(buttons, Loc.T("Cancel"), "FlatButton", System.Windows.Controls.Dock.Right, Close);

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 18), Width = PictureWide };
        foreach (var part in new UIElement[] { name, stage, _bar, times, hint, buttons }) panel.Children.Add(part);
        Content = panel;

        PreviewKeyDown += OnKey;
        Loaded += (_, _) => _ = LoadAsync();
        Closed += (_, _) => _stop.Cancel();
    }

    private static TextBlock Time(HorizontalAlignment side) => new() { HorizontalAlignment = side, FontSize = 12.5 };

    private static Border Handle(string name)
    {
        var b = new Border { Width = Grip, Height = 26, CornerRadius = new CornerRadius(Grip / 2), Background = Brushes.White, BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), Cursor = Cursors.SizeWE, ToolTip = Loc.T(name), Visibility = Visibility.Hidden };
        AutomationProperties.SetName(b, Loc.T(name));
        Canvas.SetTop(b, (BarHigh - 26) / 2);
        return b;
    }

    private async Task LoadAsync()
    {
        var answer = await ReelViewTool.Probe(_video, _stop.Token);
        if (_stop.IsCancellationRequested) return;
        if (answer.Details is not { CanStep: true } d) { _note.Text = answer.Why ?? Loc.T("Couldn't read the details of this video."); return; }
        _details = d;
        _part = new ReelTrim(d.Frames, d.Fps, d.Offset);
        _bar.IsEnabled = true;
        _start.Visibility = _end.Visibility = Visibility.Visible;
        Place();
        await ShowFrames();
    }

    // ---------------------------------------------------------------- the two ends

    // The handles stand outside the part that is kept, so that at its shortest they are still beside each other.
    private double Room => Math.Max(1, _bar.ActualWidth - 2 * Grip);
    private int FrameAt(double x, bool first) => _part.FrameAt((x - Grip) / Room, first);

    private void Drag(double x) => MoveTo(FrameAt(x + (_onStart ? Grip / 2 : -Grip / 2), _onStart));

    private void MoveTo(int frame)
    {
        _wanted = _part.Move(_onStart, frame);
        Place();
        _ = ShowFrames();
    }

    private void Place()
    {
        _track.Width = Math.Max(0, _bar.ActualWidth);
        if (_part == null) return;
        double a = Grip + _part.FirstPlace * Room, b = Grip + _part.LastPlace * Room;
        Canvas.SetLeft(_start, a - Grip);
        Canvas.SetLeft(_end, b);
        Canvas.SetLeft(_kept, a);
        _kept.Width = Math.Max(0, b - a);
        string Clock(double seconds) => ReelViewDetails.Clock(seconds, 2, CultureInfo.CurrentCulture);
        double start = _part.From - _details.Offset;
        _from.Text = Clock(start);
        _length.Text = Loc.F("Keeps {0}", Clock(_part.Length));
        _to.Text = Clock(start + _part.Length);
        _trim.IsEnabled = !_part.Whole;
    }

    /// <summary>Shows the frame that is wanted. One at a time: those passed meanwhile are left out.</summary>
    private async Task ShowFrames()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            for (int shown = -1; shown != _wanted && !_stop.IsCancellationRequested;)
            {
                shown = _wanted;
                try
                {
                    var bytes = await ReelViewTool.Still(_video, _details, shown, (int)(PictureWide * dpi.DpiScaleX), (int)(PictureHigh * dpi.DpiScaleY), _stop.Token);
                    var picture = await WpfThread.Run(() =>
                    {
                        var f = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        f.Freeze();
                        return f;
                    });
                    if (_stop.IsCancellationRequested) return;
                    _picture.Source = picture;
                    _note.Text = "";
                }
                catch (OperationCanceledException) { return; }
                catch (Exception quiet) { ErrorLog.Note(quiet); if (_picture.Source == null) _note.Text = Loc.T("ffmpeg found no picture there."); }   // it can still be cut there
            }
        }
        finally { _loading = false; }
    }

    // ---------------------------------------------------------------- keys and the end

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.Enter && !(Keyboard.FocusedElement is Button)) { e.Handled = true; Go(); }
        else if (e.Key is Key.Left or Key.Right && _part != null && !_held)
        {
            e.Handled = true;
            int by = (e.Key == Key.Left ? -1 : 1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
            MoveTo((_onStart ? _part.First : _part.Last) + by);
        }
    }

    private void Go()
    {
        if (_part == null || _part.Whole) return;
        double from = _part.From, length = _part.Length;
        Close();
        _ = ReelExports.Trim(_video, from, length);
    }
}
