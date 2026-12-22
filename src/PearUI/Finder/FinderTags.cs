using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>The tags of this PC (see <see cref="TagBook"/>). For the UI thread.</summary>
internal static class FinderTags
{
    private static TagBook _book;
    public static TagBook Book => _book ??= new TagBook(Path.Combine(SettingsStore.Folder, "finder-tags.json"));

    /// <summary>The "folder" that lists the files with a tag.</summary>
    public const string Prefix = "::tag:";
    /// <summary>The tag a path stands for, or -1.</summary>
    public static int TagOf(string path) => path != null && path.StartsWith(Prefix) && int.TryParse(path[Prefix.Length..], out int t) && t >= 0 && t < TagBook.Colours.Length ? t : -1;

    /// <summary>The files with a tag, asked for from a worker thread.</summary>
    public static List<string> With(int tag) => System.Windows.Application.Current.Dispatcher.Invoke(() => Book.With(tag));

    public static void Save() { try { Book.Save(); } catch { } }   // a full or locked disk: the tags stay as they are until the next change
}

/// <summary>The coloured dots.</summary>
internal static class TagArt
{
    private static readonly Color[] Colours =
    {
        Color.FromRgb(0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xFF, 0xD0, 0x0A), Color.FromRgb(0x30, 0xD1, 0x58),
        Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0xBF, 0x5A, 0xF2), Color.FromRgb(0x98, 0x98, 0x9D),
    };
    private static readonly ConcurrentDictionary<int, ImageSource> Drawn = new();

    public static Brush Fill(int tag) { var b = new SolidColorBrush(Colours[tag]); b.Freeze(); return b; }

    /// <summary>The dots of a file, overlapping as on a Mac; null when it has none, so nothing takes up room.</summary>
    public static ImageSource Dots(int mask) => mask == 0 ? null : Drawn.GetOrAdd(mask, m =>
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var edge = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 0.75);
            double x = 0;
            for (int t = 0; t < Colours.Length; t++)
            {
                if ((m & 1 << t) == 0) continue;
                dc.DrawEllipse(Fill(t), edge, new Point(5 + x, 5), 4.5, 4.5);
                x += 5;
            }
        }
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    });
}

internal sealed partial class FinderWindow
{
    /// <summary>These files, as far as they are there.</summary>
    private static List<FinderItem> ReadFiles(IEnumerable<string> paths)
    {
        var found = new List<FinderItem>();
        foreach (string p in paths)
        {
            // Gone, or on a drive that is not there now: not shown, but the tag is kept.
            try
            {
                FileSystemInfo fi = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
                if (fi.Exists) found.Add(ItemOf(fi));
            }
            catch { }
        }
        return found;
    }

    /// <summary>Puts a tag on the selected files, or takes it off when all of them have it.</summary>
    private void ToggleTag(int tag, List<FinderItem> items)
    {
        bool on = !items.All(i => (FinderTags.Book.Of(i.Path) & 1 << tag) != 0);
        foreach (var it in items)
        {
            int mask = FinderTags.Book.Of(it.Path);
            FinderTags.Book.Set(it.Path, on ? mask | 1 << tag : mask & ~(1 << tag));
        }
        TagsChanged();
    }

    private void TagsChanged()
    {
        FinderTags.Save();
        foreach (var it in _items) it.TagsChanged();
        foreach (var c in _cols) foreach (var it in c.Items) it.TagsChanged();
        if (SidebarTags() != _sidebarTags) BuildSidebarRows(ask: false);
        UpdatePreview();
        if (FinderTags.TagOf(_path) >= 0) Reload();
    }

    private string _sidebarTags;
    private static string SidebarTags() => string.Join("|", Enumerable.Range(0, TagBook.Colours.Length).Where(FinderTags.Book.IsUsed).Select(t => t + FinderTags.Book.NameOf(t)));

    /// <summary>The tags in use, at the bottom of the sidebar.</summary>
    private void AddSidebarTags()
    {
        _sidebarTags = SidebarTags();
        var used = Enumerable.Range(0, TagBook.Colours.Length).Where(FinderTags.Book.IsUsed).ToList();
        if (used.Count == 0) return;
        Section("Tags");
        foreach (int tag in used)
        {
            Row(Loc.T(FinderTags.Book.NameOf(tag)), FinderTags.Prefix + tag, "");
            var row = _sidebarRows[^1].Row;
            var line = (StackPanel)row.Child;
            line.Children.RemoveAt(0);
            line.Children.Insert(0, new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(5.5), Background = TagArt.Fill(tag), Margin = new Thickness(5, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            row.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu();
                var rename = new MenuItem { Header = Loc.T("Rename Tag…") };
                rename.Click += (_, _) => RenameTag(tag);
                menu.Items.Add(rename);
                menu.PlacementTarget = row;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                menu.IsOpen = true;
            };
        }
    }

    // ---- the tags follow what Finder does with the files
    private async void AfterTrash(IEnumerable<string> paths)
    {
        _undo.Clear();
        bool any = false;
        foreach (var files in paths.Where(FinderTags.Book.HasAny).GroupBy(Disk.PlaceOf, StringComparer.OrdinalIgnoreCase).ToList())
            foreach (string p in await Disk.Ask(files.First(), () => files.Where(p => !Exists(p)).ToList())) any |= FinderTags.Book.Trash(p);
        if (any) TagsChanged();
    }

    private void AfterPutBack(List<(string From, string To)> items)
    {
        bool any = false;
        foreach (var (from, to) in items) any |= FinderTags.Book.PutBack(from, to);
        if (any) TagsChanged();
    }

    private void RenameTag(int tag)
    {
        string now = FinderTags.Book.NameOf(tag);
        string name = Ask(Loc.T("Rename Tag"), now, now.Length);
        if (string.IsNullOrWhiteSpace(name) || name == now) return;
        FinderTags.Book.Rename(tag, name);
        TagsChanged();
        if (FinderTags.TagOf(_path) == tag) ShowPlace();
    }

    /// <summary>The row of seven dots in the right-click menu: a click puts that tag on or takes it off; the name of the one pointed at is under them.</summary>
    private MenuItem TagMenuItem(ContextMenu menu, List<FinderItem> items)
    {
        var name = new TextBlock { FontSize = 11, Opacity = 0.6, Margin = new Thickness(0, 5, 0, 0), Text = Loc.T("Tags") };
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-4, 0, 0, 0) };
        for (int t = 0; t < TagBook.Colours.Length; t++)
        {
            int tag = t;
            bool all = items.All(i => (FinderTags.Book.Of(i.Path) & 1 << tag) != 0);
            var tick = new TextBlock { Text = "\uE73E", FontSize = 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = all ? Visibility.Visible : Visibility.Collapsed };
            tick.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            var dot = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(7.5), Background = TagArt.Fill(tag), Child = tick };
            var ring = new Border { Child = dot, Padding = new Thickness(2.5), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0) };
            ring.MouseEnter += (_, _) =>
            {
                ring.BorderBrush = TagArt.Fill(tag);
                name.Text = Loc.F(all ? "Remove “{0}”" : "Add “{0}”", Loc.T(FinderTags.Book.NameOf(tag)));
            };
            ring.MouseLeave += (_, _) => { ring.BorderBrush = Brushes.Transparent; name.Text = Loc.T("Tags"); };
            ring.MouseLeftButtonUp += (_, e) => { e.Handled = true; menu.IsOpen = false; ToggleTag(tag, items); };
            ring.MouseRightButtonUp += (_, e) => { e.Handled = true; menu.IsOpen = false; RenameTag(tag); };
            dots.Children.Add(ring);
        }
        var body = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        body.Children.Add(dots);
        body.Children.Add(name);
        return new MenuItem { Header = body, Style = PlainMenuItem, StaysOpenOnClick = true };
    }
}
