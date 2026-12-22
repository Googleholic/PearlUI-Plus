using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Finder;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>The Quick Look preview card: a frosted window showing an image, text, video, folder contents or a thumbnail.</summary>
internal sealed partial class QuickLookWindow : OverlayWindow
{
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".webp", ".heic", ".avif", ".dib", ".wdp", ".jxr" };
    private static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".avi", ".wmv", ".mpg", ".mpeg", ".mp3", ".wav", ".m4a", ".wma", ".aac" };
    private static readonly HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".json", ".jsonc", ".xml", ".csv", ".tsv", ".ini", ".cfg", ".conf", ".yaml", ".yml", ".toml",
        ".cs", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".py", ".java", ".kt", ".c", ".h", ".cpp", ".hpp", ".cc", ".rs", ".go", ".swift",
        ".php", ".rb", ".lua", ".sh", ".bash", ".zsh", ".bat", ".cmd", ".ps1", ".psm1", ".sql", ".css", ".scss", ".html", ".htm", ".xaml",
        ".svg", ".gitignore", ".env", ".properties", ".gradle", ".csproj", ".sln", ".reg", ".inf", ".tex", ".rtf", ".vue", ".dart",
    };

    // Its own threads: a large picture or PDF must not hold up the icons and thumbnails of the rest of PearUI.
    private static readonly DriveThreads Pictures = new("PearUI.QuickLook", 2);

    private string _path;
    private readonly IntPtr _returnTo;
    private bool _isDir;
    private readonly Stack<string> _history = new(); // folders and files visited before this one (for Back)
    private readonly List<(Border Row, string Path)> _rows = new();
    private int _sel = -1;
    private readonly Grid _layout;
    private readonly ContentControl _bodyHolder = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private TextBlock _info;
    private MediaElement _media;
    private ReelView _reel;
    private bool _closing;
    private bool _closeRequested;
    private double _w, _h;                                   // the size of the window
    private readonly CancellationTokenSource _open = new();  // ends when the window closes
    private CancellationTokenSource _visit;                  // ends when it goes to another file, or closes

    /// <summary>Closes once. Handing focus back to Explorer deactivates this window again, which must not close it a second time.</summary>
    private void CloseOnce()
    {
        if (_closeRequested) return;
        _closeRequested = true;
        Close();
    }

    /// <summary>Nothing is read here: the window shows at once and is filled in as the drive answers.</summary>
    public QuickLookWindow(string path, IntPtr returnTo) : base(SurfaceKind.Popup, noActivate: false)
    {
        _returnTo = returnTo;
        Title = "Quick Look";
        FallbackCornerRadius = 14;
        SizeToContent = SizeToContent.Manual;

        _layout = new Grid();
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Content = _layout;
        var (w, h) = LikelySize(path);
        Resize(w, h);

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => CloseOnce();
        Closing += (_, _) =>
        {
            if (_closing) return;
            _closing = true;
            _open.CancelAsync();
            LeaveBody();
        };
        Closed += (_, _) => { if (_returnTo != IntPtr.Zero && Win32.IsWindow(_returnTo)) Win32.ActivateWindow(_returnTo); };
        Go(path, first: true);
    }

    public void ShowPreview()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        var screen = Forms.Screen.FromHandle(_returnTo != IntPtr.Zero ? _returnTo : handle);
        double s = Win32.GetScaleForScreen(screen);
        int w = (int)Math.Ceiling(Width * s), h = (int)Math.Ceiling(Height * s);
        var wa = screen.WorkingArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = (wa.Left + (wa.Width - w) / 2) / s;
        Top = (wa.Top + (wa.Height - h) / 2) / s;
        Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        Show();
        Win32.ActivateWindow(handle);
        Focus();
    }

    // ---------- its size ----------
    /// <summary>The largest the window can be on the display it is for, and that display's scale.</summary>
    private (double W, double H, double Scale) Room()
    {
        var screen = Forms.Screen.FromHandle(_returnTo);
        double s = Win32.GetScaleForScreen(screen);
        return (screen.WorkingArea.Width / s * 0.78, screen.WorkingArea.Height / s * 0.82, s);
    }

    /// <summary>What it will most likely need, going by the name alone, so that the window seldom changes size once it is there.</summary>
    private static (double W, double H) LikelySize(string path)
    {
        string ext = Path.GetExtension(path);
        if (ReelView.Shows(path)) return (860 + ReelView.PanelSpace, 520);
        if (MediaExts.Contains(ext)) return (860, 520);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return (800, 1000);
        if (ext.ToLowerInvariant() is ".md" or ".markdown" or ".docx" or ".docm" or ".pptx" or ".pptm") return (820, 640);
        return TextExts.Contains(ext) ? (820, 560) : (560, 480);
    }

    /// <summary>Gives the window the size for its contents (the header comes on top of <paramref name="h"/>), in the middle of the display.</summary>
    private void Resize(double w, double h)
    {
        var room = Room();
        (w, h) = (Math.Clamp(w, 420, Math.Max(420, room.W)), Math.Clamp(h + 58, 300, Math.Max(300, room.H)));
        if (Math.Abs(w - _w) < 1 && Math.Abs(h - _h) < 1) return;
        (_w, _h) = (w, h);
        if (Handle == IntPtr.Zero) { Width = w; Height = h; return; }   // ShowPreview puts it in its place
        var wa = Forms.Screen.FromHandle(_returnTo != IntPtr.Zero ? _returnTo : Handle).WorkingArea;
        int pw = (int)Math.Ceiling(w * room.Scale), ph = (int)Math.Ceiling(h * room.Scale);
        PlacePx(wa.Left + (wa.Width - pw) / 2, wa.Top + (wa.Height - ph) / 2, pw, ph, raise: false);
    }

    // ---------- navigating (folders open inside the preview, like Finder's column browsing) ----------
    private void NavigateTo(string path, bool remember)
    {
        if (remember) _history.Push(_path);
        LeaveBody();
        Go(path, first: false);
    }

    /// <summary>Stops everything that plays or is still being read for the file that was shown.</summary>
    private void LeaveBody()
    {
        _visit?.CancelAsync();
        try { _media?.Stop(); _media?.Close(); } catch { }
        _reel?.Close();
        (_media, _reel) = (null, null);
    }

    /// <summary>Shows the name at once, and the rest when it has been read. An answer that comes after the next visit began is dropped.</summary>
    private async void Go(string path, bool first)
    {
        _visit = new CancellationTokenSource();
        var stop = _visit.Token;
        _path = path;
        _isDir = false;   // until the drive says so
        _rows.Clear();
        _sel = -1;
        _bodyHolder.Content = null;
        _layout.Children.Clear();
        _layout.Children.Add(BuildHeader());
        Grid.SetRow(_bodyHolder, 1);
        _layout.Children.Add(_bodyHolder);
        try
        {
            // Beside the question to the drive, not after it: ffprobe needs a moment to start.
            var details = ReelView.Shows(path) ? ReelViewTool.Probe(path, stop) : null;
            var question = Disk.Ask(path, () => Look(path), () => !stop.IsCancellationRequested);
            _ = ShowWaiting(question, stop);
            var look = await question;
            if (stop.IsCancellationRequested) return;
            _isDir = look.IsDir;
            _info.Text = look.Info;
            var body = await BuildBody(path, look, details, first, stop);
            if (stop.IsCancellationRequested) return;
            _bodyHolder.Content = body;
        }
        catch when (stop.IsCancellationRequested) { }
        catch (Exception quiet)
        {
            ErrorLog.Note(quiet);
            _bodyHolder.Content = ThumbnailView(path, stop);
        }
    }

    /// <summary>A quiet word when it takes more than a moment; most of the time it never shows.</summary>
    private async Task ShowWaiting(Task question, CancellationToken stop)
    {
        await Disk.Within(question, 250);
        if (stop.IsCancellationRequested || _bodyHolder.Content != null) return;
        var note = Note("Loading…");
        _bodyHolder.Content = note;
        if (!await Disk.Within(question) && !stop.IsCancellationRequested) note.Text = Disk.Waiting(Disk.PlaceOf(_path), late: true);
    }

    private static TextBlock Note(string text) => new() { Text = Loc.T(text), Opacity = 0.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };

    /// <summary>Runs something that makes or reads a picture on a thread for that. Cancelled when it is no longer wanted at its turn.</summary>
    internal static Task<T> OnPictureThread<T>(string path, Func<T> work, CancellationToken stop)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pictures.Run(path, () =>
        {
            if (stop.IsCancellationRequested) { done.TrySetCanceled(stop); return; }
            try { done.TrySetResult(work()); } catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    private void GoBack()
    {
        if (_history.Count > 0) NavigateTo(_history.Pop(), false);
    }

    private void EnterSelected()
    {
        if (_isDir && _sel >= 0 && _sel < _rows.Count) NavigateTo(_rows[_sel].Path, true);
        else OpenFile();
    }

    private void Select(int index)
    {
        if (_rows.Count == 0) return;
        index = Math.Clamp(index, 0, _rows.Count - 1);
        if (_sel >= 0 && _sel < _rows.Count) Paint(_rows[_sel].Row, false);
        _sel = index;
        Paint(_rows[_sel].Row, true);
        _rows[_sel].Row.BringIntoView();
    }

    private static void Paint(Border row, bool selected)
    {
        if (selected)
        {
            row.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
            row.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.AccentText");
        }
        else
        {
            row.Background = Brushes.Transparent;
            row.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text");
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space or Key.Escape: CloseOnce(); break;
            case Key.Down when _isDir: Select(_sel + 1); break;
            case Key.Up when _isDir: Select(_sel < 0 ? 0 : _sel - 1); break;
            case Key.Right or Key.Enter when _isDir && _sel >= 0: EnterSelected(); break;
            case Key.Enter: OpenFile(); break;
            case Key.Left or Key.Back: GoBack(); break;
            case Key.OemComma when _reel != null: _reel.Step(-1); break;
            case Key.OemPeriod when _reel != null: _reel.Step(1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void OpenFile()
    {
        string p = _path;
        CloseOnce();
        Launch.Open(p);
    }

    // ---------- header ----------
    private UIElement BuildHeader()
    {
        var icon = new Image { Width = 32, Height = 32, Margin = new Thickness(18, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        ShellIcons.LoadInto(icon, _path, 64);

        var name = new TextBlock { Text = Path.GetFileName(_path.TrimEnd('\\')) is { Length: > 0 } n ? n : _path, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _info = new TextBlock { FontSize = 11.5, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(_info);

        var open = Pill("Open", () => OpenFile());
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // back
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // icon
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // name
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // open
        if (_history.Count > 0)
        {
            var back = new TextBlock
            {
                Text = "\uE72B", FontSize = 15, Width = 34, Height = 34, TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 9, 0, 0),
                Cursor = Cursors.Hand, ToolTip = Loc.T("Back (Left arrow)"), Background = Brushes.Transparent, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            back.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            back.MouseLeftButtonUp += (_, _) => GoBack();
            grid.Children.Add(back);
            icon.Margin = new Thickness(6, 0, 12, 0);
        }
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(texts, 2);
        Grid.SetColumn(open, 3);
        grid.Children.Add(icon);
        grid.Children.Add(texts);
        grid.Children.Add(open);
        return grid;
    }

    private Border Pill(string text, Action click)
    {
        var tb = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(14, 5, 14, 6) };
        var b = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(10, 0, 18, 0), Child = tb, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "Brush.Track");
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }
}
