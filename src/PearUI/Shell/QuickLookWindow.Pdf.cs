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

/// <summary>The pages of a PDF, drawn as they come into view.</summary>
internal sealed partial class QuickLookWindow
{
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
}
