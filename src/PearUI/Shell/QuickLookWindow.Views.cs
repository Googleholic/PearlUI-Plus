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

/// <summary>What is shown for each kind of file.</summary>
internal sealed partial class QuickLookWindow
{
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
        if (look.InCloud)
        {
            if (first) Resize(560, 480);
            return CloudView(path, first, stop);
        }
        if (look.Document != null)
        {
            if (first) Resize(look.Document.Sheets != null ? 1000 : 820, 640);
            return DocumentView(look.Document);
        }
        if (look.Zip != null)
        {
            if (first) Resize(640, 520);
            return ZipView(look.Zip);
        }
        if (look.Lut != null)
        {
            if (first) Resize(720, 700);
            return LutView(look.Lut);
        }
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
