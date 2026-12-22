using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Screenshots;

/// <summary>Marks up a screenshot: arrows, boxes, text, numbered steps, blur and crop. Done saves over the file and copies the result.</summary>
internal sealed partial class ShotEditor : Window
{
    private static readonly uint[] Colors = { 0xFFFF3B30, 0xFFFF9500, 0xFFFFCC00, 0xFF34C759, 0xFF0A84FF, 0xFFAF52DE, 0xFF111113, 0xFFFFFFFF };

    private static readonly (ShotTool Tool, Key Key, string Name, string Icon)[] Tools =
    {
        (ShotTool.Select, Key.V, "Move", "M5,2.5 L5,16 L8.4,12.8 L10.7,18 L13,17 L10.7,11.9 L15.2,11.6 Z"),
        (ShotTool.Arrow, Key.A, "Arrow", "M4,16 L15.5,4.5 M8.5,4 L16,4 L16,11.5"),
        (ShotTool.Box, Key.B, "Box", "M5.5,4 L14.5,4 A1.5,1.5 0 0 1 16,5.5 L16,14.5 A1.5,1.5 0 0 1 14.5,16 L5.5,16 A1.5,1.5 0 0 1 4,14.5 L4,5.5 A1.5,1.5 0 0 1 5.5,4 Z"),
        (ShotTool.Pen, Key.P, "Pen", "M3,14 C5,5 8,5 8.5,9 C9,14 11,15 12.5,10 C13.5,6.5 15.5,6 17,8"),
        (ShotTool.Highlight, Key.H, "Highlighter", "M12,3.5 L16.5,8 L9.5,14.5 L5.5,10.5 Z M5.5,10.5 L4.5,15.5 L9.5,14.5 M3.5,17.5 L16.5,17.5"),
        (ShotTool.Text, Key.T, "Text", "M4.5,6.5 L4.5,4 L15.5,4 L15.5,6.5 M10,4 L10,16.5 M7.5,16.5 L12.5,16.5"),
        (ShotTool.Step, Key.N, "Numbered step", "M10,3 A7,7 0 1 1 9.99,3 Z M8.5,8 L10.4,6.6 L10.4,13.4"),
        (ShotTool.Blur, Key.U, "Blur", "M4,4 L4.1,4 M8,4 L8.1,4 M12,4 L12.1,4 M16,4 L16.1,4 M4,8 L4.1,8 M8,8 L8.1,8 M12,8 L12.1,8 M16,8 L16.1,8 M4,12 L4.1,12 M8,12 L8.1,12 M12,12 L12.1,12 M16,12 L16.1,12 M4,16 L4.1,16 M8,16 L8.1,16 M12,16 L12.1,16 M16,16 L16.1,16"),
        (ShotTool.Crop, Key.C, "Crop", "M6,2.5 L6,14 L17.5,14 M2.5,6 L14,6 L14,17.5"),
    };

    /// <summary>Opens a picture file.</summary>
    public static void Open(string path)
    {
        if (ShotStore.Read(path) is { } picture) Open(picture, path, Win32.GetScaleForScreen(System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position)));
        else Launch.Open(path);
    }

    /// <param name="path">Where Done saves it; null when it has no file yet.</param>
    /// <param name="scale">The scale of the screen it came from, so that marks are as thick as on that screen.</param>
    public static void Open(BitmapSource picture, string path, double scale)
    {
        try
        {
            var w = new ShotEditor(picture, path, scale);
            w.Show();
            OwnAppWindow.BringForward(w);
        }
        catch (Exception ex) { ErrorLog.Note(ex); ShortcutToast.Show(Loc.T("Screenshot"), ex.Message); }
    }

    private readonly BitmapSource _picture;
    private readonly double _scale;
    private readonly ShotDraw _draw;
    private readonly ShotEdits _edits;
    private readonly Sheet _sheet;
    private readonly Canvas _over = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _view;
    private readonly Dictionary<ShotTool, Border> _toolButtons = new();
    private readonly List<(uint Color, Border Ring)> _swatches = new();
    private readonly List<Border> _sizeButtons = new();
    private readonly Border _undo, _redo;
    private readonly Button _done;
    private string _path;
    private ShotTool _tool = ShotTool.Arrow;
    private uint _color = Colors[0], _highlighter = Colors[2];
    private int _size = 1;         // small, medium, large
    private double _closer = 1;    // Ctrl and the wheel
    private double _zoom = 1;      // window units for one pixel of the picture
    private bool _saving;          // a file is being written
    private bool _closeAfter;      // the window was closed meanwhile: it goes once the file is there

    // what the mouse is in the middle of
    private Dot? _from;
    private ShotMark _draft, _picked, _moving;
    private List<Dot> _line;
    private TextBox _typing;
    private ShotMark _retyping;
    private Dot _typingAt;

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>The surface the picture is drawn on.</summary>
    private sealed class Sheet : FrameworkElement
    {
        private readonly ShotEditor _owner;
        public Sheet(ShotEditor owner) { _owner = owner; ClipToBounds = true; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); }
        protected override void OnRender(DrawingContext dc) => _owner.Paint(dc);
        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);
    }

    private ShotEditor(BitmapSource picture, string path, double scale)
    {
        _picture = picture;
        _path = path;
        _scale = Math.Max(1, scale);
        _draw = new ShotDraw(picture, _scale);
        _edits = new ShotEdits(picture.PixelWidth, picture.PixelHeight);

        Title = path == null ? Loc.T("Screenshot") : Path.GetFileNameWithoutExtension(path);
        Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        MinWidth = 860;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.Manual;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        SetResourceReference(FontFamilyProperty, "Font.UI");
        SetResourceReference(ForegroundProperty, "Brush.Text");
        FontSize = 13;
        PearLogo.ApplyWindowIcon(this);

        // ---- the bar at the top: tools, colours, sizes ----
        var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        foreach (var t in Tools)
        {
            var tool = t.Tool;
            var b = Tile(Loc.T(t.Name) + " (" + t.Key + ")", Drawing(t.Icon, t.Tool is ShotTool.Blur), () => Choose(tool));
            _toolButtons[tool] = b;
            bar.Children.Add(b);
        }
        bar.Children.Add(Divider());
        foreach (uint c in Colors)
        {
            var ring = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(2), Padding = new Thickness(2), Margin = new Thickness(1, 0, 1, 0), Tag = "nodrag", Cursor = Cursors.Hand, Background = Brushes.Transparent,
                Child = new Border { CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(ToColor(c)), BorderThickness = new Thickness(0.7), BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, 0x80, 0x80, 0x80)) },
            };
            ring.MouseLeftButtonUp += (_, _) => PickColor(c);
            _swatches.Add((c, ring));
            bar.Children.Add(ring);
        }
        bar.Children.Add(Divider());
        string[] sizes = { "Small", "Medium", "Large" };
        for (int i = 0; i < 3; i++)
        {
            int size = i;
            var dot = new System.Windows.Shapes.Ellipse { Width = 5 + i * 4, Height = 5 + i * 4 };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.Text");
            var b = Tile(Loc.T(sizes[i]), dot, () => PickSize(size));
            _sizeButtons.Add(b);
            bar.Children.Add(b);
        }
        var lights = new StackPanel { Orientation = Orientation.Horizontal };
        GlassChrome.AddCaptionButtons(lights, this, ToggleMaximize);
        if (SettingsStore.Current.WindowControlsPosition == "Left") bar.Margin = new Thickness(92, 0, 0, 0);
        var top = new Grid { Height = 52, Background = Brushes.Transparent };
        top.Children.Add(bar);
        top.Children.Add(lights);
        GlassChrome.EnableDrag(this, top, ToggleMaximize);

        // ---- the picture ----
        _sheet = new Sheet(this) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var stage = new Grid { Margin = new Thickness(16) };
        stage.Children.Add(_sheet);
        stage.Children.Add(_over);
        _view = new ScrollViewer { Content = stage, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        var well = new Border { Child = _view, BorderThickness = new Thickness(0, 1, 0, 1) };
        well.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
        well.SetResourceReference(Border.BackgroundProperty, "Brush.Field");

        // ---- the bar at the bottom ----
        _undo = Tile(Loc.T("Undo") + " (Ctrl+Z)", Drawing("M7,4 L3.5,7.5 L7,11 M3.5,7.5 L12,7.5 A4.2,4.2 0 0 1 12,16 L7,16", false), () => Step(false));
        _redo = Tile(Loc.T("Redo") + " (Ctrl+Y)", Drawing("M13,4 L16.5,7.5 L13,11 M16.5,7.5 L8,7.5 A4.2,4.2 0 0 0 8,16 L13,16", false), () => Step(true));
        var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _undo, _redo } };
        _done = Push("Done", "AccentButton", () => _ = DoneAsync());
        _done.ToolTip = Loc.T("Save over the original and copy it") + " (Ctrl+S)";
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { Push("Pin", "FlatButton", () => ShotPin.Pin(Finished(), System.Windows.Forms.Screen.FromHandle(Handle))), Push("Copy Text", "FlatButton", () => _ = TextGrab.CopyTextAsync(ShotStore.ToGdi(Finished()))), Push("Copy", "FlatButton", () => _ = CopyAsync()), Push("Save As…", "FlatButton", () => _ = SaveAsAsync()), _done },
        };
        var bottom = new Grid { Height = 50, Margin = new Thickness(12, 0, 12, 0) };
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Center;
        bottom.Children.Add(left);
        bottom.Children.Add(right);

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "Brush.Window");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(well, 1);
        Grid.SetRow(bottom, 2);
        root.Children.Add(top);
        root.Children.Add(well);
        root.Children.Add(bottom);
        Content = root;

        _sheet.MouseLeftButtonDown += Down;
        _sheet.MouseMove += (_, e) => Drag(At(e));
        _sheet.MouseLeftButtonUp += (_, e) => Up();
        _sheet.LostMouseCapture += (_, _) => { if (_from != null) { Forget(); Refresh(); } };
        _view.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            CommitText();
            _closer = Math.Clamp(_closer * (e.Delta > 0 ? 1.25 : 0.8), 1, 10);
            Fit();
        };
        _view.SizeChanged += (_, _) => { CommitText(); Fit(); };
        PreviewKeyDown += OnKey;
        Closing += OnClosing;
        KeepMarksWhenPearUIEnds();

        SourceInitialized += (_, _) => { ApplyLook(); Place(); };
        ThemeManager.ThemeChanged += ApplyLook;
        Closed += (_, _) => ThemeManager.ThemeChanged -= ApplyLook;
        StateChanged += (_, _) => { if (WindowState == WindowState.Maximized) { WindowState = WindowState.Normal; if (_before == null) ToggleMaximize(); } };
        OwnAppWindow.Track(this, "Screenshot", resizable: true);
        Choose(_tool);
    }

    // ---------------------------------------------------------------- the window
    private void ApplyLook()
    {
        if (Handle == IntPtr.Zero) return;
        Backdrop.SetDarkFrame(Handle, ThemeManager.IsDark);
        Backdrop.SetCorners(Handle, true, ThemeManager.PopupBorderColor);
    }

    /// <summary>As big as the picture needs, in the middle of the screen the pointer is on.</summary>
    private void Place()
    {
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        double k = Win32.GetScaleForScreen(screen);
        var a = screen.WorkingArea;
        int w = (int)Math.Min(a.Width * 0.9, Math.Max(MinWidth * k, _picture.PixelWidth + 48 * k));
        int h = (int)Math.Min(a.Height * 0.9, Math.Max(MinHeight * k, _picture.PixelHeight + (52 + 50 + 40) * k));
        for (int i = 0; i < 2; i++) Win32.SetWindowPos(Handle, IntPtr.Zero, a.Left + (a.Width - w) / 2, a.Top + (a.Height - h) / 2, w, h, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private Rect? _before;

    private void ToggleMaximize()
    {
        if (_before is { } old) { _before = null; Left = old.X; Top = old.Y; Width = old.Width; Height = old.Height; return; }
        _before = new Rect(Left, Top, ActualWidth, ActualHeight);
        var a = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;
        Win32.SetWindowPos(Handle, IntPtr.Zero, a.Left, a.Top, a.Width, a.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    private static Color ToColor(uint c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    private static Border Divider()
    {
        var d = new Border { Width = 1, Height = 20, Margin = new Thickness(9, 0, 9, 0) };
        d.SetResourceReference(Border.BackgroundProperty, "Brush.Separator");
        return d;
    }

    private static FrameworkElement Drawing(string shape, bool dots)
    {
        var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Width = 20, Height = 20, StrokeThickness = dots ? 2.2 : 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        p.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Text");
        return p;
    }

    private static Border Tile(string tip, FrameworkElement icon, Action click)
    {
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var b = new Border { Width = 32, Height = 30, CornerRadius = new CornerRadius(7), Margin = new Thickness(1, 0, 1, 0), Background = Brushes.Transparent, ToolTip = tip, Tag = "nodrag", Child = icon };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private static Button Push(string text, string style, Action click)
    {
        var b = new Button { Content = Loc.T(text), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 5, 14, 6), Focusable = false };
        b.SetResourceReference(StyleProperty, style);
        b.Click += (_, _) => click();
        return b;
    }

    private static void Mark(Border b, bool on)
    {
        if (on) b.SetResourceReference(Border.BackgroundProperty, "Brush.Pressed"); else b.Background = Brushes.Transparent;
    }

    // ---------------------------------------------------------------- choosing
    private void Choose(ShotTool tool)
    {
        CommitText();
        _tool = tool;
        if (tool != ShotTool.Select) _picked = null;
        _sheet.Cursor = tool switch { ShotTool.Select => Cursors.Arrow, ShotTool.Text => Cursors.IBeam, _ => Cursors.Cross };
        Refresh();
    }

    private bool Highlighting => _tool == ShotTool.Highlight || _picked?.Tool == ShotTool.Highlight;
    private uint ColorNow => _picked?.Color ?? (Highlighting ? _highlighter : _color);

    private void PickColor(uint c)
    {
        if (Highlighting) _highlighter = c; else _color = c;
        if (_picked is { } p) Swap(p, p with { Color = c });
        if (_typing != null) _typing.Foreground = new SolidColorBrush(ToColor(c));
        Refresh();
    }

    private void PickSize(int size)
    {
        _size = size;
        if (_picked is { } p) Swap(p, p with { Size = SizeFor(p.Tool) });
        if (_typing != null) _typing.FontSize = SizeFor(ShotTool.Text) * _zoom;
        Refresh();
    }

    private void Swap(ShotMark old, ShotMark now) { _edits.Replace(old, now); _picked = now; }

    private double SizeFor(ShotTool tool) => _scale * (tool switch
    {
        ShotTool.Text => new[] { 16.0, 24, 38 }[_size],
        ShotTool.Step => new[] { 11.0, 15, 22 }[_size],
        _ => new[] { 2.5, 4.5, 8 }[_size],
    });

    private void Step(bool forward)
    {
        CommitText();
        _picked = null;
        if (forward) _edits.Redo(); else _edits.Undo();
        Fit();
        Refresh();
    }

    // ---------------------------------------------------------------- drawing
    /// <summary>The whole (kept) picture in view, never larger than life, unless Ctrl and the wheel asked for closer.</summary>
    private void Fit()
    {
        if (_view.ActualWidth < 40 || _view.ActualHeight < 40) return;
        var c = _edits.Crop;
        double life = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double fit = Math.Min(life, Math.Min((_view.ActualWidth - 34) / c.W, (_view.ActualHeight - 34) / c.H));
        _zoom = Math.Max(0.02, fit) * _closer;
        _sheet.Width = _over.Width = c.W * _zoom;
        _sheet.Height = _over.Height = c.H * _zoom;
        _sheet.InvalidateVisual();
    }

    private void Paint(DrawingContext dc)
    {
        var c = _edits.Crop;
        dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, -c.X * _zoom, -c.Y * _zoom));
        var marks = _edits.Marks.Where(m => !ReferenceEquals(m, _retyping)).Select(m => _moving != null && ReferenceEquals(m, _picked) ? _moving : m);
        if (_draft is { Tool: not ShotTool.Crop }) marks = marks.Append(_draft);
        _draw.Draw(dc, marks, m => _edits.StepNumber(ReferenceEquals(m, _moving) ? _picked : m));

        double px = 1 / _zoom;
        if (_draft is { Tool: ShotTool.Crop } crop)
        {
            var part = crop.Between.Within(c);
            var kept = new Rect(part.X, part.Y, part.W, part.H);
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(c.X, c.Y, c.W, c.H)), new RectangleGeometry(kept)));
            dc.DrawRectangle(null, new Pen(Brushes.White, 1.5 * px), kept);
        }
        if ((_moving ?? _picked) is { } shown)
        {
            var b = shown.Bounds(ShotDraw.Measure).Grown(4 * px);
            var around = new Rect(b.X, b.Y, b.W, b.H);
            dc.DrawRectangle(null, new Pen(Brushes.White, 2.5 * px), around);
            dc.DrawRectangle(null, new Pen((Brush)FindResource("Brush.Accent"), 1.5 * px) { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) }, around);
        }
        dc.Pop();
    }

    /// <summary>Shows the state of everything again.</summary>
    private void Refresh()
    {
        foreach (var (tool, b) in _toolButtons) Mark(b, tool == _tool);
        foreach (var (c, ring) in _swatches)
            if (c == ColorNow) ring.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent"); else ring.BorderBrush = Brushes.Transparent;
        for (int i = 0; i < _sizeButtons.Count; i++) Mark(_sizeButtons[i], i == _size);
        _undo.Opacity = _edits.CanUndo ? 1 : 0.3;
        _redo.Opacity = _edits.CanRedo ? 1 : 0.3;
        _sheet.InvalidateVisual();
    }

    // ---------------------------------------------------------------- the mouse
    private Dot At(MouseEventArgs e)
    {
        var p = e.GetPosition(_sheet);
        var c = _edits.Crop;
        return new Dot(Math.Clamp(c.X + p.X / _zoom, c.X, c.Right), Math.Clamp(c.Y + p.Y / _zoom, c.Y, c.Bottom));
    }

    private void Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        bool wasTyping = _typing != null;
        CommitText();
        var p = At(e);
        if (_tool == ShotTool.Text)
        {
            if (!wasTyping) Type(p, null);   // a click outside the words being typed only ends them
            return;
        }
        if (_tool == ShotTool.Select)
        {
            _picked = _edits.At(p, 6 / _zoom, ShotDraw.Measure);
            if (_picked is { Tool: ShotTool.Text } words && e.ClickCount == 2) { _picked = null; Type(words.From, words); return; }
            Refresh();
            if (_picked == null) return;
        }
        else if (_tool == ShotTool.Step)
        {
            _edits.Add(new ShotMark(ShotTool.Step, new[] { p }, _color, SizeFor(ShotTool.Step)));
            Refresh();
            return;
        }
        _from = p;
        _line = new List<Dot> { p };
        _sheet.CaptureMouse();
    }

    private void Drag(Dot p)
    {
        if (_from is not { } from) return;
        if (_tool == ShotTool.Select)
        {
            double dx = p.X - from.X, dy = p.Y - from.Y;
            if (_moving == null && Math.Abs(dx) + Math.Abs(dy) < 3 / _zoom) return;
            _moving = _picked.Moved(dx, dy);
        }
        else if (_tool == ShotTool.Pen)
        {
            var last = _line[^1];
            if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 1.5 / _zoom) return;
            _line.Add(p);
            _draft = new ShotMark(ShotTool.Pen, _line.ToArray(), _color, SizeFor(ShotTool.Pen));
        }
        else
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) p = ShotMath.Straighten(_tool, from, p);
            _draft = new ShotMark(_tool, new[] { from, p }, ColorNow, SizeFor(_tool));
        }
        _sheet.InvalidateVisual();
    }

    private void Up()
    {
        if (_from == null) return;
        var (draft, moving, picked) = (_draft, _moving, _picked);
        Forget();
        _sheet.ReleaseMouseCapture();
        if (moving != null) Swap(picked, moving);
        else if (draft is { Tool: ShotTool.Crop }) { if (_edits.CropTo(draft.Between)) { _closer = 1; Fit(); } }
        else if (draft != null && (draft.Tool == ShotTool.Pen || draft.Between.W + draft.Between.H > 5 / _zoom)) _edits.Add(draft);
        Refresh();
    }

    private void Forget() { _from = null; _draft = null; _moving = null; _line = null; }

    // ---------------------------------------------------------------- typing
    private void Type(Dot at, ShotMark old)
    {
        _typingAt = at;
        _retyping = old;
        _typing = new TextBox
        {
            Text = old?.Text ?? "", AcceptsReturn = true, Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)), BorderThickness = new Thickness(0), Padding = new Thickness(0), MinWidth = 30,
            Foreground = new SolidColorBrush(ToColor(old?.Color ?? _color)), FontSize = (old?.Size ?? SizeFor(ShotTool.Text)) * _zoom,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontWeight = FontWeights.SemiBold,
        };
        Canvas.SetLeft(_typing, (at.X - _edits.Crop.X) * _zoom - 2);   // the box keeps two units to itself on the left
        Canvas.SetTop(_typing, (at.Y - _edits.Crop.Y) * _zoom);
        _over.Children.Add(_typing);
        var box = _typing;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => { box.Focus(); box.SelectAll(); });
        _sheet.InvalidateVisual();
    }

    /// <summary>Puts what was typed on the picture.</summary>
    private void CommitText(bool keep = true)
    {
        if (_typing == null) return;
        var (box, old) = (_typing, _retyping);
        _typing = null;
        _retyping = null;
        _over.Children.Remove(box);
        string text = box.Text.TrimEnd();
        if (keep)
        {
            var ink = ((SolidColorBrush)box.Foreground).Color;
            uint color = 0xFF000000u | (uint)ink.R << 16 | (uint)ink.G << 8 | ink.B;
            var now = new ShotMark(ShotTool.Text, new[] { _typingAt }, color, box.FontSize / _zoom, text);
            if (old == null) { if (text.Length > 0) _edits.Add(now); }
            else if (text.Length == 0) _edits.Remove(old);
            else if (old.Text != text || old.Color != color || Math.Abs(old.Size - now.Size) > 0.01) _edits.Replace(old, now);
        }
        Focus();
        Refresh();
    }

    // ---------------------------------------------------------------- the keyboard
    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (_typing != null)
        {
            if (e.Key == Key.Escape) { CommitText(keep: false); e.Handled = true; }
            else if (e.Key == Key.Enter && !shift) { CommitText(); e.Handled = true; }
            else if (e.Key == Key.S && ctrl) { _ = DoneAsync(); e.Handled = true; }
            return;   // everything else is typing
        }
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            if (_from != null) { Forget(); _sheet.ReleaseMouseCapture(); Refresh(); }
            else if (_picked != null) { _picked = null; Refresh(); }
            else Close();
        }
        else if (ctrl && e.Key == Key.Z) Step(shift);
        else if (ctrl && e.Key == Key.Y) Step(true);
        else if (ctrl && e.Key == Key.C) _ = CopyAsync();
        else if (ctrl && shift && e.Key == Key.S) _ = SaveAsAsync();
        else if (ctrl && e.Key == Key.S) _ = DoneAsync();
        else if (e.Key is Key.Delete or Key.Back && _picked != null) { _edits.Remove(_picked); _picked = null; Refresh(); }
        else if (Keyboard.Modifiers == ModifierKeys.None && Tools.FirstOrDefault(t => t.Key == e.Key) is { Name: not null } tool) Choose(tool.Tool);
        else e.Handled = false;
    }

    // ---------------------------------------------------------------- getting it out
    private BitmapSource Finished() { CommitText(); return _draw.Render(_edits); }

    private async Task CopyAsync()
    {
        bool ok = await ShotStore.CopyAsync(Finished());
        ShortcutToast.Show(Loc.T("Screenshot"), ok ? Loc.T("Copied") : Loc.T("Another app is using the clipboard. Try again."));
    }

    /// <summary>Writes the picture in the background. What is marked meanwhile stays unsaved. False (the reason was shown) when it didn't work.</summary>
    private async Task<bool> WriteAsync(BitmapSource picture, object moment, string path, Task<byte[]> png = null)
    {
        _saving = true;
        _done.IsEnabled = false;
        try
        {
            _writing = ShotStore.SaveAsync(picture, path, png);
            _writingMoment = moment;
            _path = await _writing;
            _edits.MarkSaved(moment);
            return true;
        }
        catch (Exception ex)
        {
            _closeAfter = false;   // the window stays, with everything in it
            if (IsLoaded) CouldNotSave(ex); else ErrorLog.Note(ex);
            return false;
        }
        finally { _saving = false; _writing = null; _done.IsEnabled = true; }
    }

    private async Task SaveAsAsync()
    {
        if (_saving) return;
        var picture = Finished();
        var moment = _edits.Moment;
        var ask = new Microsoft.Win32.SaveFileDialog
        {
            FileName = _path == null ? ShotTarget.FileName(DateTime.Now) : Path.GetFileNameWithoutExtension(_path), InitialDirectory = _path == null ? ShotStore.Folder : Path.GetDirectoryName(_path),
            Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg", DefaultExt = ".png", AddExtension = true,
        };
        if (ask.ShowDialog(this) != true) return;
        if (!await WriteAsync(picture, moment, ask.FileName)) return;
        Title = Path.GetFileNameWithoutExtension(_path);
        if (_closeAfter) { _closeAfter = false; Close(); }
    }

    private void CouldNotSave(Exception ex) => MessageBox.Show(this, Loc.F("It could not be saved: {0}", ex.Message), Loc.T("Screenshot"), MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>Saves over the file, copies the result and closes. The window stays when the saving fails, or when more was marked meanwhile.</summary>
    private async Task DoneAsync()
    {
        if (_saving) return;
        CommitText();
        if (!_edits.Unsaved && _path != null) { Close(); return; }
        var picture = Finished();
        var png = ShotStore.PngAsync(picture);   // once, for the file and the clipboard
        if (!await WriteAsync(picture, _edits.Moment, _path, png)) return;
        bool copied = await ShotStore.CopyAsync(picture, png);
        ShortcutToast.Show(Loc.T("Screenshot"), copied ? Loc.T("Saved and copied") : Loc.T("Saved, but another app is using the clipboard."));
        bool busy = _saving || _edits.Unsaved || _typing != null || _from != null;
        if (busy && !_closeAfter) return;
        _closeAfter = false;
        Close();
    }

    private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (PearUIIsEnding) { KeepAllMarks(); return; }   // this can't be stopped any more, and Windows does not wait for an answer
        if (_saving) { e.Cancel = true; _closeAfter = true; return; }
        CommitText();
        if (!_edits.Unsaved) return;
        var answer = MessageBox.Show(this, Loc.T("Save what you added to this screenshot?"), Loc.T("Screenshot"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.No) return;
        e.Cancel = true;
        if (answer == MessageBoxResult.Yes) Dispatcher.BeginInvoke(() => _ = DoneAsync());   // it closes the window itself once it is saved
    }
}
