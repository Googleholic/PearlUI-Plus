using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Finder;
using PearUI.Shell.Look;

namespace PearUI.Shell;

/// <summary>Markdown, Office files, zip files and colour looks (.cube): how they are read, away from the UI thread, and what they look like.</summary>
internal sealed partial class QuickLookWindow
{
    private const long MostLutBytes = 80 * 1024 * 1024;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private sealed record LutPicture(string Title, int Size, BitmapSource Before, BitmapSource After);

    private static bool IsDocument(string ext) => OfficeText.Reads(ext) || ext.ToLowerInvariant() is ".zip" or ".cube";

    // ---------- reading (never on the UI thread) ----------
    /// <summary>Whatever can't be read comes back as it was: the thumbnail is shown then.</summary>
    private static Contents ReadDocument(string path, string ext, Contents look)
    {
        using var file = OpenShared(path);
        if (OfficeText.Reads(ext)) return look with { Document = OfficeText.Read(file, ext) };
        if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase)) return look with { Zip = ZipList.Read(file) };
        if (file.Length > MostLutBytes) return look;
        using var text = new StreamReader(file);
        if (CubeLut.Read(text) is not { } lut) return look;
        const int w = 960, h = 420;
        var (before, after) = lut.Picture(w, h);
        return look with { Lut = new(lut.Title, lut.Size, Bitmap(before), Bitmap(after)) };

        static BitmapSource Bitmap(byte[] pixels)
        {
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            b.Freeze();
            return b;
        }
    }

    private static LookDoc AsMarkdown(string text)
    {
        try { return Markdown.Read(text) is { Blocks.Count: > 0 } doc ? doc : null; }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return null; }   // as plain text then
    }

    // ---------- showing ----------
    private static UIElement DocumentView(LookDoc doc)
    {
        // A spreadsheet has the whole window; a flowing page would squeeze its columns.
        if (doc.Sheets != null)
        {
            var sheet = new DockPanel { Margin = new Thickness(14, 0, 14, 12) };
            string names = string.Join("  ·  ", doc.Sheets.Take(12)) + (doc.Cut ? "  ·  " + Loc.T("There is more in the file.") : "");
            var foot = Small(names);
            DockPanel.SetDock(foot, System.Windows.Controls.Dock.Bottom);
            sheet.Children.Add(foot);
            sheet.Children.Add(new ScrollViewer { Content = TableOf(doc.Blocks[0].Rows, 260), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            return sheet;
        }

        var page = new FlowDocument { PagePadding = new Thickness(26, 4, 26, 20), FontSize = 13.5, FontFamily = SystemFonts.MessageFontFamily, TextAlignment = TextAlignment.Left };
        page.SetResourceReference(FlowDocument.ForegroundProperty, "Brush.Text");
        foreach (var b in doc.Blocks) page.Blocks.Add(BlockOf(b));
        if (doc.Cut) page.Blocks.Add(new Paragraph(new Run(Loc.T("There is more in the file."))) { Foreground = Brushes.Gray });
        return new FlowDocumentScrollViewer { Document = page, Focusable = false, IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static Block BlockOf(LookBlock b)
    {
        switch (b.Kind)
        {
            case LookKind.Table:
                return new BlockUIContainer(new ScrollViewer { Content = TableOf(b.Rows, 320), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }) { Margin = new Thickness(0, 4, 0, 10) };
            case LookKind.Line:
                var line = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
                line.SetResourceReference(Border.BackgroundProperty, "Brush.Separator");
                return new BlockUIContainer(line);
        }
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 8), LineHeight = 20 };
        foreach (var r in b.Runs)
        {
            var run = new Run(r.Text);
            if (r.Bold) run.FontWeight = FontWeights.SemiBold;
            if (r.Italic) run.FontStyle = FontStyles.Italic;
            if (r.Code) { run.FontFamily = Mono; run.FontSize = 12.5; run.SetResourceReference(TextElement.BackgroundProperty, "Brush.Hover"); }
            if (r.Link) run.TextDecorations = TextDecorations.Underline;
            p.Inlines.Add(run);
        }
        switch (b.Kind)
        {
            case LookKind.Heading:
                p.FontSize = b.Level switch { 1 => 23, 2 => 19, 3 => 16, _ => 14 };
                p.LineHeight = p.FontSize * 1.35;
                p.FontWeight = FontWeights.SemiBold;
                p.Margin = new Thickness(0, 10, 0, 6);
                break;
            case LookKind.Bullet:
                var mark = new Run(b.Mark + "  ");
                if (p.Inlines.FirstInline is { } first) p.Inlines.InsertBefore(first, mark); else p.Inlines.Add(mark);
                p.Margin = new Thickness(20 * b.Level, 0, 0, 4);
                p.TextIndent = -14;
                break;
            case LookKind.Code:
                p.FontFamily = Mono;
                p.FontSize = 12.5;
                p.LineHeight = 17;
                p.Padding = new Thickness(12, 8, 12, 8);
                p.SetResourceReference(TextElement.BackgroundProperty, "Brush.Hover");
                break;
            case LookKind.Quote:
                p.BorderThickness = new Thickness(3, 0, 0, 0);
                p.Padding = new Thickness(12, 0, 0, 0);
                p.SetResourceReference(Block.BorderBrushProperty, "Brush.Accent");
                break;
        }
        return p;
    }

    private static Grid TableOf(List<string[]> rows, double widest)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (int c = rows.Max(r => r.Length); c > 0; c--) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 22 });
            for (int c = 0; c < rows[r].Length; c++)
            {
                var text = new TextBlock { Text = rows[r][c], FontSize = 12.5, MaxWidth = widest, MaxHeight = 120, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 3, 8, 3) };
                if (r == 0) text.FontWeight = FontWeights.SemiBold;
                var cell = new Border { Child = text, BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1) };
                cell.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
                cell.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text");
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }

    private static TextBlock Small(string text) => new() { Text = text, FontSize = 11.5, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 8, 0, 0) };

    private static UIElement ZipView(ZipList zip)
    {
        var list = new StackPanel();
        foreach (var (name, bytes) in zip.Files)
        {
            var row = new DockPanel { Margin = new Thickness(10, 3, 10, 3) };
            var size = new TextBlock { Text = Size(bytes), FontSize = 11.5, Opacity = 0.6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(size, System.Windows.Controls.Dock.Right);
            row.Children.Add(size);
            row.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(row);
        }
        string total = Loc.F("{0} files, {1} unpacked", zip.Count.ToString("N0"), Size(zip.Bytes));
        if (zip.Count > zip.Files.Count) total += "  ·  " + Loc.F("the first {0} are shown", zip.Files.Count);
        var foot = Small(total);
        foot.Margin = new Thickness(10, 8, 10, 12);
        var all = new DockPanel { Margin = new Thickness(10, 0, 10, 0) };
        DockPanel.SetDock(foot, System.Windows.Controls.Dock.Bottom);
        all.Children.Add(foot);
        all.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return all;
    }

    private static UIElement LutView(LutPicture lut)
    {
        var grid = new Grid { Margin = new Thickness(18, 0, 18, 14) };
        void Part(string name, BitmapSource picture)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition());
            var label = Small(name);
            var image = new Image { Source = picture, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 0) };
            Grid.SetRow(label, row);
            Grid.SetRow(image, row + 1);
            grid.Children.Add(label);
            grid.Children.Add(image);
        }
        Part(Loc.T("A test picture"), lut.Before);
        Part(Loc.T("With this look") + (string.IsNullOrWhiteSpace(lut.Title) ? "" : "  ·  " + lut.Title) + $"  ·  {lut.Size}", lut.After);
        return grid;
    }

    /// <summary>Nothing is fetched from the cloud only because someone pressed Space.</summary>
    private UIElement CloudView(string path, bool first, CancellationToken stop)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var note = new TextBlock { Text = Loc.T("This file is in the cloud."), FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
        Border get = null;
        get = Pill(Loc.T("Download and Show"), async () =>
        {
            get.IsEnabled = false;
            note.Text = Loc.T("Loading…");
            try
            {
                var look = await Disk.Ask(path, () => Look(path, download: true), () => !stop.IsCancellationRequested);
                if (stop.IsCancellationRequested) return;
                var body = await BuildBody(path, look, null, first, stop);
                if (!stop.IsCancellationRequested) _bodyHolder.Content = body;
            }
            catch when (stop.IsCancellationRequested) { }
            catch (Exception quiet)
            {
                ErrorLog.Note(quiet);
                note.Text = Loc.T("Can't be read at the moment");
                get.IsEnabled = true;
            }
        });
        get.HorizontalAlignment = HorizontalAlignment.Center;
        get.Margin = new Thickness(0);
        panel.Children.Add(note);
        panel.Children.Add(get);
        return panel;
    }
}
