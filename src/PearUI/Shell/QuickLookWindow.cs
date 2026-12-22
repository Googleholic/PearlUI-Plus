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
internal sealed class QuickLookWindow : OverlayWindow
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

    // ---------- what the drive is asked (never on the UI thread) ----------
    private sealed record Entry(string Path, string Name, bool IsDir, long Bytes);

    /// <summary>All there is to read of a file or folder, apart from pictures.</summary>
    private sealed record Contents(bool IsDir, string Info)
    {
        public List<Entry> Entries { get; init; }                    // of a folder; null when it can't be read
        public string Text { get; init; }                            // null when it isn't text
        public (int W, int H, double DpiX, double DpiY)? Picture { get; init; }
    }

    private static Contents Look(string path)
    {
        bool dir = Directory.Exists(path);
        var look = new Contents(dir, Describe(path, dir));
        string ext = Path.GetExtension(path);
        try
        {
            if (dir) return look with { Entries = ReadFolder(path) };
            if (ImageExts.Contains(ext)) return look with { Picture = ReadSize(path) };
            if (TextExts.Contains(ext) || ext.Length == 0) return look with { Text = ReadText(path) };
        }
        catch { }   // the thumbnail is shown instead
        return look;
    }

    private static string Describe(string path, bool isDir)
    {
        try
        {
            if (isDir)
            {
                int items = Directory.EnumerateFileSystemEntries(path).Take(10_000).Count();
                return items == 1 ? Loc.T("Folder · 1 item") : Loc.F("Folder · {0} items", items);
            }
            var fi = new FileInfo(path);
            string kind = fi.Extension.Length > 1 ? fi.Extension[1..].ToUpperInvariant() + " file" : "File";
            return $"{kind} · {Size(fi.Length)} · modified {fi.LastWriteTime:d MMM yyyy, HH:mm}";
        }
        catch { return ""; }
    }

    private static List<Entry> ReadFolder(string path) => new DirectoryInfo(path).EnumerateFileSystemInfos()
        .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden) && !f.Attributes.HasFlag(FileAttributes.System))
        .OrderByDescending(f => f is DirectoryInfo).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
        .Take(500).Select(f => new Entry(f.FullName, f.Name, f is DirectoryInfo, f is FileInfo file ? file.Length : 0)).ToList();

    private static string ReadText(string path)
    {
        byte[] buffer = new byte[200 * 1024];
        int read;
        using (var fs = OpenShared(path))
            read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (Array.IndexOf(buffer, (byte)0, 0, Math.Min(read, 4096)) >= 0) return null; // binary
        using var reader = new StreamReader(new MemoryStream(buffer, 0, read), Encoding.UTF8, true);
        string text = reader.ReadToEnd();
        return read == buffer.Length ? text + "\n\n… (preview shows the first 200 KB)" : text;
    }

    private static (int, int, double, double)? ReadSize(string path) => OnPictureThread(path, () =>
    {
        using var fs = OpenShared(path);
        var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];   // only the start of the file is read
        return (frame.PixelWidth, frame.PixelHeight, frame.DpiX, frame.DpiY);
    }, CancellationToken.None).GetAwaiter().GetResult();

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} bytes" : $"{v:0.#} {units[u]}";
    }

    // ---------- body ----------
    /// <param name="first">The first thing shown gives the window its size; what is opened from there fits in.</param>
    private async Task<UIElement> BuildBody(string path, Contents look, Task<ReelViewAnswer> details, bool first, CancellationToken stop)
    {
        string ext = Path.GetExtension(path);
        if (look.IsDir)
        {
            if (first) Resize(560, 480);
            return FolderView(look.Entries);
        }
        if (look.Picture is { } p && await ImageView(path, p, first, stop) is { } image) return image;
        if (stop.IsCancellationRequested) return null;
        if (details != null) return await VideoView(path, details, first, stop);
        if (MediaExts.Contains(ext)) return MediaView(path, stop);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return new PdfPages(path, stop).View;
        if (look.Text != null)
        {
            if (first) Resize(820, 560);
            return TextView(look.Text);
        }
        if (first) Resize(560, 480);
        return ThumbnailView(path, stop);
    }

    private async Task<UIElement> ImageView(string path, (int W, int H, double DpiX, double DpiY) p, bool first, CancellationToken stop)
    {
        var room = Room();
        if (first)
        {
            // Every picture is shown as if it was 2600 pixels wide, so a small one fills the window as well.
            double w = 2600 * 96 / (p.DpiX > 0 ? p.DpiX : 96), h = 2600.0 * p.H / p.W * 96 / (p.DpiY > 0 ? p.DpiY : 96);
            double scale = Math.Min(1, Math.Min(room.W / w, (room.H - 58) / h));
            Resize(Math.Max(420, w * scale), Math.Max(240, h * scale));
        }
        try
        {
            // No more pixels than the largest window has, however long or large the picture is.
            double fit = Math.Min(room.W * room.Scale / p.W, room.H * room.Scale / p.H);
            var bmp = await OnPictureThread(path, () =>
            {
                using var fs = OpenShared(path);
                return Decode(fs, fit < 1 ? Math.Max(1, (int)Math.Round(p.W * fit)) : 0);
            }, stop);
            var image = new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(14, 0, 14, 14) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }
        catch { return null; }
    }

    /// <param name="width">In pixels; 0 for its own.</param>
    private static BitmapImage Decode(Stream from, int width)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = from;
        bmp.DecodePixelWidth = width;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private static UIElement TextView(string text)
    {
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, Padding = new Thickness(18, 6, 18, 14),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            TextWrapping = TextWrapping.NoWrap, AcceptsReturn = true, IsTabStop = false, Focusable = false,
        };
        box.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        return box;
    }

    /// <summary>
    /// The pages of a PDF one under the other, rendered by Windows' own PDF engine. Each has its place from the start, but only the ones
    /// near what is on screen have a picture: 80 of them at once would take a gigabyte.
    /// </summary>
    private sealed class PdfPages
    {
        private const int Most = 80;
        private const double Gap = 14;

        private sealed class Sheet { public Border Paper; public Image Picture; public double Aspect; public bool Tried; }

        private readonly string _path;
        private readonly CancellationToken _stop;
        private readonly StackPanel _pages = new() { Margin = new Thickness(22, 0, 22, 18) };
        private readonly TextBlock _note = Note("Loading…");
        private readonly List<Sheet> _sheets = new();
        private Windows.Data.Pdf.PdfDocument _doc;
        private bool _working;

        public ScrollViewer View { get; }

        public PdfPages(string path, CancellationToken stop)
        {
            (_path, _stop) = (path, stop);
            _pages.Children.Add(_note);
            View = new ScrollViewer { Content = _pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _pages.SizeChanged += (_, e) => { if (e.WidthChanged) SetHeights(); };
            View.ScrollChanged += (_, _) => _ = Render();   // also when the layout changed
            _ = Open();
        }

        private async Task Open()
        {
            try
            {
                uint total = 0;
                var aspects = await OnPictureThread(_path, () =>
                {
                    var file = Windows.Storage.StorageFile.GetFileFromPathAsync(_path).AsTask().GetAwaiter().GetResult();
                    var doc = Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file).AsTask().GetAwaiter().GetResult();
                    if (doc.IsPasswordProtected) return null;
                    _doc = doc;
                    total = doc.PageCount;
                    var list = new List<double>();
                    for (uint i = 0; i < Math.Min(total, Most) && !_stop.IsCancellationRequested; i++)
                    {
                        using var page = doc.GetPage(i);
                        list.Add(page.Size.Width > 0 && page.Size.Height > 0 ? page.Size.Height / page.Size.Width : 1.414);
                    }
                    return list;
                }, _stop);
                if (_stop.IsCancellationRequested) return;
                if (aspects == null) { _note.Text = Loc.T("This PDF is password protected. Press Enter to open it."); return; }

                _pages.Children.Remove(_note);
                foreach (double aspect in aspects)
                {
                    var image = new Image { Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                    var paper = new Border
                    {
                        Child = image, Background = Brushes.White, Margin = new Thickness(0, 0, 0, Gap),
                        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.25 },
                    };
                    _sheets.Add(new Sheet { Paper = paper, Picture = image, Aspect = aspect });
                    _pages.Children.Add(paper);
                }
                if (total > aspects.Count)
                    _pages.Children.Add(new TextBlock { Text = Loc.F("Showing the first {0} of {1} pages", aspects.Count, total), Opacity = 0.5, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center });
                SetHeights();
            }
            catch { if (!_stop.IsCancellationRequested) _note.Text = Loc.T("Can't preview this PDF. Press Enter to open it."); }
        }

        private void SetHeights()
        {
            if (_pages.ActualWidth > 0) foreach (var s in _sheets) s.Paper.Height = _pages.ActualWidth * s.Aspect;
        }

        /// <summary>Renders the pages in sight and just outside it, one at a time, and lets go of the ones far away.</summary>
        private async Task Render()
        {
            if (_working || _sheets.Count == 0) return;
            _working = true;
            try
            {
                while (!_stop.IsCancellationRequested && Next() is var i and >= 0)
                {
                    var s = _sheets[i];
                    s.Tried = true;
                    double w = _pages.ActualWidth * VisualTreeHelper.GetDpi(View).DpiScaleX, h = w * s.Aspect;
                    double less = Math.Min(1, Math.Sqrt(16e6 / (w * h)));   // a page can be a whole wall chart
                    try
                    {
                        var picture = await OnPictureThread(_path, () => Picture((uint)i, w * less, h * less), _stop);
                        if (!_stop.IsCancellationRequested) s.Picture.Source = picture;
                    }
                    catch { }   // that page stays white
                }
            }
            finally { _working = false; }
        }

        /// <summary>The first page in sight without a picture, then those within one screen of it; -1 when there is none.</summary>
        private int Next()
        {
            double top = View.VerticalOffset, screen = Math.Max(1, View.ViewportHeight), y = 0;
            int near = -1, seen = -1;
            for (int i = 0; i < _sheets.Count; i++)
            {
                var s = _sheets[i];
                double from = y - top, to = from + s.Paper.Height;
                y += s.Paper.Height + Gap;
                if (double.IsNaN(s.Paper.Height)) return -1;   // not laid out yet
                if (to < -3 * screen || from > 4 * screen) { s.Picture.Source = null; s.Tried = false; }
                if (s.Tried) continue;
                if (seen < 0 && to > 0 && from < screen) seen = i;
                if (near < 0 && to > -screen && from < 2 * screen) near = i;
            }
            return seen >= 0 ? seen : near;
        }

        private BitmapImage Picture(uint index, double w, double h)
        {
            using var page = _doc.GetPage(index);
            var options = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, Math.Ceiling(w)), DestinationHeight = (uint)Math.Max(1, Math.Ceiling(h)) };
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            page.RenderToStreamAsync(stream, options).AsTask().GetAwaiter().GetResult();
            stream.Seek(0);
            return Decode(System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream), 0);
        }
    }

    /// <summary>A video, with its details beside it.</summary>
    private async Task<UIElement> VideoView(string path, Task<ReelViewAnswer> details, bool first, CancellationToken stop)
    {
        // The details are nearly always there by now, so that the window has the right size before the video starts. A busy PC is later.
        bool known = await Disk.Within(details, 400);
        if (stop.IsCancellationRequested) return null;
        FitVideo(known ? details.Result : null, first);
        if (!known) _ = FitLater();
        var room = Room();
        return _reel = new ReelView(path, details, new Size(room.W * room.Scale, room.H * room.Scale), () => ThumbnailView(path, stop), stop, _open.Token);

        async Task FitLater()
        {
            var answer = await details;
            if (!stop.IsCancellationRequested) FitVideo(answer, first);
        }
    }

    /// <summary>An upright video gets a tall window: at the usual height there would be little to see of a reel.</summary>
    private void FitVideo(ReelViewAnswer answer, bool first)
    {
        double w = 860, h = 520;
        if (answer?.Details is { Aspect: < 1 } d)
        {
            h = Math.Min(900, Room().H - 58);
            w = (h - 14) * d.Aspect + 28;
        }
        w += ReelView.PanelSpace;
        // Opened from a folder in here, it can make the window larger: beside the details there would be little left of the picture.
        if (first) Resize(w, h); else Resize(Math.Max(w, _w), Math.Max(h, _h - 58));
    }

    private UIElement MediaView(string path, CancellationToken stop)
    {
        var host = new Grid { Margin = new Thickness(14, 0, 14, 14), Background = Brushes.Transparent };
        var media = _media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = Stretch.Uniform, Volume = 0.8 };
        var note = new TextBlock { Text = Loc.T("Click to pause or play"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0.45, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) };
        media.MediaOpened += (_, _) => { media.Play(); };
        media.MediaFailed += (_, _) =>
        {
            // Formats WPF can't play (mkv, flac...): show the thumbnail instead.
            host.Children.Clear();
            host.Children.Add(ThumbnailView(path, stop));
        };
        bool playing = true;
        host.MouseLeftButtonUp += (_, _) => { if (playing) media.Pause(); else media.Play(); playing = !playing; };
        media.Source = new Uri(path);
        host.Children.Add(media);
        host.Children.Add(note);
        media.Play();
        return host;
    }

    private UIElement FolderView(List<Entry> entries)
    {
        var list = new StackPanel { Margin = new Thickness(10, 0, 10, 12) };
        if (entries == null) list.Children.Add(new TextBlock { Text = Loc.T("Can't read this folder"), Opacity = 0.5, Margin = new Thickness(10, 8, 0, 0) });
        else if (entries.Count == 0) list.Children.Add(new TextBlock { Text = Loc.T("This folder is empty"), Opacity = 0.5, FontSize = 13, Margin = new Thickness(10, 8, 0, 0) });
        else foreach (var e in entries) list.Children.Add(FolderRow(e));
        return new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private Border FolderRow(Entry e)
    {
        bool dir = e.IsDir;
        var icon = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        ShellIcons.LoadInto(icon, e.Path, 48);
        var name = new TextBlock { Text = e.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        string detail = dir ? "" : Size(e.Bytes);
        var meta = new TextBlock { Text = detail, FontSize = 11.5, Opacity = 0.6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var chevron = new TextBlock { Text = dir ? "\uE76C" : "", FontSize = 11, Width = 22, TextAlignment = TextAlignment.Right, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(name, 1);
        Grid.SetColumn(meta, 2);
        Grid.SetColumn(chevron, 3);
        grid.Children.Add(icon);
        grid.Children.Add(name);
        grid.Children.Add(meta);
        grid.Children.Add(chevron);

        var row = new Border { Child = grid, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 8, 4), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text");
        string path = e.Path;
        _rows.Add((row, path));
        row.MouseLeftButtonUp += (_, ev) =>
        {
            int index = _rows.FindIndex(x => x.Row == row);
            if (ev.ClickCount >= 2 || (_sel == index && index >= 0)) NavigateTo(path, true); // second click goes in
            else Select(index);
        };
        return row;
    }

    private static UIElement ThumbnailView(string path, CancellationToken stop)
    {
        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(30, 6, 30, 30), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        _ = Fill();
        return image;

        async Task Fill()
        {
            try { image.Source = await OnPictureThread(path, () => ShellIcons.GetThumbnail(path, 512), stop); } catch { }
        }
    }
}
