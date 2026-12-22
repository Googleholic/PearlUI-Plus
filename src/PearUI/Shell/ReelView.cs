using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;

namespace PearUI.Shell;

/// <summary>
/// A video in Quick Look: the player with, beside it, what there is to know about the file, buttons to step through its frames, to save the
/// one on screen as a picture and to measure how loud it is, and for 9:16 the places Instagram covers. A format the player can't show
/// gets still frames from ffmpeg instead. Without ffmpeg only the player is left, and a line that says so.
/// </summary>
internal sealed class ReelView : Grid
{
    /// <summary>How much wider the window is for the details.</summary>
    public const double PanelSpace = 230;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mpg", ".mpeg", ".mkv", ".webm", ".mxf", ".mts", ".m2ts", ".3gp", ".flv", ".ogv" };

    public static bool Shows(string path) => Extensions.Contains(Path.GetExtension(path));

    private readonly string _path;
    private readonly Size _pixels;                          // of the largest still frame there is room for
    private readonly Func<UIElement> _thumbnail;
    private readonly CancellationToken _visit, _window;
    private readonly Grid _host = new() { Background = Brushes.Transparent };
    private readonly StackPanel _panel = new();
    private readonly ReelViewSafeLayer _safe = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _note = new() { Text = "Click to pause or play", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.45, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _at = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Task<ReelViewAnswer> _asked;
    private ReelViewDetails _details;
    private MediaElement _player;                           // null once it turned out that it can't show this file
    private Image _still;
    private CancellationTokenSource _stillStop;
    private bool _opened, _playing = true, _ended;
    private int _frame = -1;                                // the one that is shown while it stands still

    /// <param name="visit">Ends when Quick Look goes to another file.</param>
    /// <param name="window">Ends when it closes.</param>
    /// <param name="thumbnail">What to show when nothing else can.</param>
    public ReelView(string path, Task<ReelViewAnswer> asked, Size pixels, Func<UIElement> thumbnail, CancellationToken visit, CancellationToken window)
    {
        (_path, _asked, _pixels, _thumbnail, _visit, _window) = (path, asked, pixels, thumbnail, visit, window);
        Margin = new Thickness(14, 0, 14, 14);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _player = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = Stretch.Uniform, Volume = 0.8, ScrubbingEnabled = true };
        _player.MediaOpened += (_, _) => { if (_player?.HasVideo == false) _ = ShowStills(); else _opened = true; };   // only its sound can be played
        _player.MediaFailed += (_, _) => _ = ShowStills();
        _player.MediaEnded += (_, _) => { _player.Pause(); (_playing, _ended) = (false, true); };
        _host.MouseLeftButtonUp += (_, _) => { if (_playing) Pause(); else Play(); };
        _host.Children.Add(_player);
        _host.Children.Add(_safe);
        _host.Children.Add(_note);
        Children.Add(_host);

        var side = new ScrollViewer { Content = _panel, Width = PanelSpace - 16, Margin = new Thickness(16, 0, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        SetColumn(side, 1);
        Children.Add(side);

        _player.Source = new Uri(path);
        _player.Play();
        _ = ShowDetails();
    }

    public void Close()
    {
        _stillStop?.CancelAsync();
        try { _player?.Stop(); _player?.Close(); } catch { }
    }

    // ---------------------------------------------------------------- playing and stepping

    private void Play()
    {
        if (_player == null) return;
        if (_ended) _player.Position = TimeSpan.Zero;
        (_playing, _ended, _frame) = (true, false, -1);
        _player.Play();
        ShowPlace();
    }

    private void Pause()
    {
        if (_player == null) return;
        _player.Pause();
        _playing = false;
        if (_opened && _details is { CanStep: true }) GoTo(_details.FrameAt(_player.Position.TotalSeconds));   // exactly on a frame, so that the number is right
    }

    /// <summary>One frame back or on. The first press stops the video where it is.</summary>
    public void Step(int by)
    {
        if (_details is not { CanStep: true }) return;
        if (_player != null && !_opened) return;
        if (_playing && _player != null) Pause();
        int now = _frame >= 0 ? _frame : _player == null ? 0 : _details.FrameAt(_player.Position.TotalSeconds);
        GoTo(_details.Clamp(now + by));
    }

    private void GoTo(int frame)
    {
        (_frame, _ended) = (frame, false);
        if (_player != null) _player.Position = TimeSpan.FromSeconds(_details.MiddleOf(frame));
        else _ = LoadStill();
        ShowPlace();
    }

    private void ShowPlace() => _at.Text = _frame < 0 || _details == null ? "" : Loc.F("Frame {0} of {1}", _frame + 1, _details.Frames);

    // ---------------------------------------------------------------- still frames, for what the player can't show

    private async Task ShowStills()
    {
        if (_player == null) return;
        try { _player.Stop(); _player.Close(); } catch { }
        _host.Children.Remove(_player);
        (_player, _playing) = (null, false);
        _note.Text = "";
        var answer = await _asked;
        if (_visit.IsCancellationRequested) return;
        if (answer.Details != null)
        {
            _still = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_still, BitmapScalingMode.HighQuality);
            _host.Children.Insert(0, _still);
            _frame = 0;
            ShowPlace();
            _note.Text = Loc.T("This format doesn't play here: these are still pictures.");
            if (await LoadStill()) return;
            _note.Text = "";
        }
        _host.Children.Clear();
        _host.Children.Add(_thumbnail());
    }

    /// <summary>Only the last one asked for is shown: holding the key down doesn't start a queue. False when there is no such picture.</summary>
    private async Task<bool> LoadStill()
    {
        _stillStop?.CancelAsync();
        var mine = _stillStop = CancellationTokenSource.CreateLinkedTokenSource(_visit);
        try
        {
            var stop = mine.Token;
            var bytes = await ReelViewTool.Still(_path, _details, _frame, (int)_pixels.Width, (int)_pixels.Height, stop);
            var picture = await QuickLookWindow.OnPictureThread(_path, () =>
            {
                var f = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                f.Freeze();
                return f;
            }, stop);
            if (!stop.IsCancellationRequested) _still.Source = picture;
            return true;
        }
        catch { return mine.IsCancellationRequested; }   // another one took its place: that one will tell
    }

    // ---------------------------------------------------------------- the details beside it

    private async Task ShowDetails()
    {
        var answer = await _asked;
        if (_visit.IsCancellationRequested) return;
        if (answer.Details is not { } d)
        {
            _panel.Children.Add(new TextBlock { Text = answer.Why, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap });
            return;
        }
        _details = d;
        var culture = CultureInfo.CurrentCulture;
        Fact("Dimensions", $"{d.Width} × {d.Height}");
        Fact("Shape", d.ShapeText(culture));
        if (d.Fps > 0) Fact("Frame rate", Loc.F(d.Variable ? "about {0} fps" : "{0} fps", d.FpsText(culture)));
        Fact("Duration", d.Seconds > 0 ? d.LengthText(culture) : null);
        Fact("Video", d.Video);
        Fact("Sound", d.Audio ?? Loc.T("None"));
        Fact("Bit rate", d.BitRateText(culture));

        if (d.CanStep) AddSteps();
        if (d.IsReel) AddSafeArea(d);
        if (d.CanStep) AddSave();
        if (d.Audio != null) AddLoudness();
        // Paused before the details were there: there was no number to show yet.
        if (!_playing && _opened && !_ended && _frame < 0) Pause();
        ShowPlace();
    }

    private void Fact(string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = Loc.T(label), FontSize = 12, Opacity = 0.55, Margin = new Thickness(0, 4, 14, 4) };
        var v = new TextBlock { Text = value, FontSize = 12, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        SetColumn(v, 1);
        row.Children.Add(l);
        row.Children.Add(v);
        _panel.Children.Add(row);
    }

    private void AddSteps()
    {
        var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        Button Arrow(string glyph, string tip, int by)
        {
            var b = new Button { Content = new GlassIcon { Text = glyph, Size = 13 }, ToolTip = Loc.T(tip), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            b.SetResourceReference(StyleProperty, "RoundButton");
            b.SetResourceReference(Control.BackgroundProperty, "Brush.Track");
            AutomationProperties.SetName(b, Loc.T(tip));
            b.Click += (_, _) => Step(by);
            return b;
        }
        row.Children.Add(Arrow("\uE76B", "Back one frame (comma key)", -1));
        row.Children.Add(Arrow("\uE76C", "On one frame (full stop key)", 1));
        row.Children.Add(_at);
        _panel.Children.Add(row);
    }

    private void AddSafeArea(ReelViewDetails d)
    {
        _safe.Aspect = d.Aspect;
        Button b = null;
        b = Wide("Show Instagram's areas", () =>
        {
            bool show = _safe.Visibility != Visibility.Visible;
            _safe.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            b.Content = Loc.T(show ? "Hide Instagram's areas" : "Show Instagram's areas");
        });
        b.ToolTip = Loc.T("Shades where Instagram can put its own text and buttons. A guide only: it moves them now and then.");
    }

    private void AddSave()
    {
        Button b = null;
        b = Wide("Save this frame", async () =>
        {
            if (_player != null && !_opened) return;
            if (_playing) Pause();
            int frame = _frame >= 0 ? _frame : _player == null ? 0 : _details.FrameAt(_player.Position.TotalSeconds);
            b.IsEnabled = false;
            await ReelViewTool.SaveFrame(_path, _details, frame, _window);
            b.IsEnabled = true;
        });
        b.ToolTip = Loc.T("Saves a picture in full size beside the video.");
    }

    private void AddLoudness()
    {
        var result = new TextBlock { FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        Button b = null;
        b = Wide("Measure loudness", async () =>
        {
            b.IsEnabled = false;
            b.Content = Loc.T("Measuring…");
            string text;
            bool measured = false;
            try
            {
                var loud = await ReelViewTool.Loudness(_path, _visit);
                measured = loud != null;
                text = loud is not { } l ? Loc.T("Couldn't measure it.") : l.Silent ? Loc.T("It is silent.")
                    : Loc.F("{0} LUFS, true peak {1} dBTP", l.Lufs.ToString("0.0", CultureInfo.CurrentCulture), l.TruePeak.ToString("0.0", CultureInfo.CurrentCulture));
            }
            catch (TimeoutException e) { text = e.Message; }
            catch { text = Loc.T("Couldn't measure it."); }
            if (_visit.IsCancellationRequested) return;
            result.Text = text;
            result.Visibility = Visibility.Visible;
            b.Content = Loc.T("Measure loudness");
            b.IsEnabled = true;
            if (measured) b.Visibility = Visibility.Collapsed;   // it would only say the same again
        });
        _panel.Children.Add(result);
    }

    private Button Wide(string text, Action click)
    {
        var b = new Button { Content = Loc.T(text), Focusable = false, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        b.SetResourceReference(StyleProperty, "FlatButton");
        b.SetResourceReference(Control.BackgroundProperty, "Brush.Track");
        b.Click += (_, _) => click();
        _panel.Children.Add(b);
        return b;
    }
}

/// <summary>The places Instagram covers, shaded over the picture. Always the same colours: it lies on the video, not on the window.</summary>
internal sealed class ReelViewSafeLayer : FrameworkElement
{
    private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0x2D, 0x55)));
    private static readonly Pen Edge = Frozen(new Pen(Brushes.White, 1.5) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) });

    public double Aspect { get; set; } = 9.0 / 16;

    public ReelViewSafeLayer() => IsHitTestVisible = false;

    protected override void OnRender(DrawingContext dc)
    {
        var picture = ReelViewBox.Fit(Aspect, ActualWidth, ActualHeight);
        if (picture.Width <= 0) return;
        foreach (var b in ReelViewSafeArea.Covered(picture)) dc.DrawRectangle(Shade, null, new Rect(b.X, b.Y, b.Width, b.Height));
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            var corners = ReelViewSafeArea.Outline(picture).Select(c => new Point(c.X, c.Y)).ToList();
            g.BeginFigure(corners[0], false, true);
            g.PolyLineTo(corners.Skip(1).ToList(), true, false);
        }
        dc.DrawGeometry(null, Edge, line);
    }

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
}
