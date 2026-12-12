using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>What is selected, large, with what there is to know about it. Everything that asks the disk is done off the UI thread, and only for where the selection comes to rest.</summary>
internal sealed class PreviewCard : Border
{
    // One thread of its own (the shell's thumbnail handlers want STA): a large RAW photo must not hold up the thumbnails in the list.
    private static readonly BlockingCollection<Action> Queue = new();
    private static int _started;

    private static void Run(Action job)
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            var t = new Thread(() => { foreach (var j in Queue.GetConsumingEnumerable()) try { j(); } catch { } }) { IsBackground = true, Name = "PearUI.Finder.Preview" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        Queue.Add(job);
    }

    private readonly Image _picture = new() { Stretch = Stretch.Uniform };
    private readonly Border _plate;
    private readonly ContentControl _folder = new() { Focusable = false, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxHeight = 62, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _line = new() { FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
    private readonly WrapPanel _tags = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Grid _facts = new() { Margin = new Thickness(0, 16, 0, 0) };
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private FinderItem _item;
    private int _shown;

    public PreviewCard()
    {
        Padding = new Thickness(18, 10, 18, 14);
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        _picture.SizeChanged += (_, _) => _picture.Clip = new RectangleGeometry(new Rect(_picture.RenderSize), 8, 8);
        var top = new Grid();
        top.Children.Add(_picture);
        top.Children.Add(_folder);
        _plate = new Border { Child = top, Margin = new Thickness(0, 0, 0, 14) };
        _facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var body = new StackPanel();
        foreach (var e in new UIElement[] { _plate, _name, _line, _tags, _facts }) body.Children.Add(e);
        Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        // The picture may use the whole width, but leaves half the height for the rest.
        SizeChanged += (_, _) => _plate.Height = Math.Max(90, Math.Min((ActualWidth - 36) * 0.75, ActualHeight * 0.6));
        _rest.Tick += (_, _) => { _rest.Stop(); Load(); };
        Unloaded += (_, _) => _rest.Stop();
        Clear();
    }

    public void Clear() => Show(Array.Empty<FinderItem>());

    /// <summary>Shows one item, or how many are selected and their size together.</summary>
    public void Show(IReadOnlyList<FinderItem> items)
    {
        _rest.Stop();
        _shown++;
        Visibility = items.Count == 0 ? Visibility.Hidden : Visibility.Visible;
        var one = items.Count == 1 ? items[0] : null;
        bool same = one != null && one.Path == _item?.Path && one.Modified == _item.Modified && one.Size == _item.Size;
        _item = one;
        ShowTags();
        if (same) { _rest.Start(); return; }   // read again behind it: nothing blinks

        _facts.Children.Clear();
        _facts.RowDefinitions.Clear();
        (_folder.Content, _folder.ContentTemplate) = (null, null);   // the template alone would still draw a folder
        _picture.Source = null;
        if (one == null)
        {
            _plate.Visibility = Visibility.Collapsed;
            _name.Text = Loc.F("{0} items", items.Count);
            long size = items.Where(i => !i.IsDir).Sum(i => i.Size);
            _line.Text = size > 0 ? FinderWindow.Bytes(size) : "";
            return;
        }
        _plate.Visibility = Visibility.Visible;
        _name.Text = one.Name;
        _line.Text = one.IsDrive ? one.UsageText : one.IsDir ? one.Kind : one.Kind + "  ·  " + one.SizeText;
        if (one.IsDir) { _folder.ContentTemplate = FinderWindow.FolderTemplate; _folder.Content = one; }
        // The small picture of the list stands in until the large one is there.
        else
        {
            _picture.StretchDirection = StretchDirection.Both;
            _picture.Source = FinderThumbs.TryGet(one, 192) ?? FinderThumbs.TryGet(one, 64);
        }
        if (!one.IsDrive) Fact("Modified", one.Modified.ToString("g", CultureInfo.CurrentCulture));
        _rest.Start();
    }

    private void ShowTags()
    {
        _tags.Children.Clear();
        int mask = _item == null ? 0 : FinderTags.Book.Of(_item.OriginalPath ?? _item.Path);
        for (int t = 0; t < TagBook.Colours.Length; t++)
        {
            if ((mask & 1 << t) == 0) continue;
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = TagArt.Fill(t), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(new TextBlock { Text = Loc.T(FinderTags.Book.NameOf(t)), FontSize = 11.5 });
            var pill = new Border { Child = line, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 9, 3), Margin = new Thickness(2) };
            pill.SetResourceReference(BackgroundProperty, "Brush.Hover");
            _tags.Children.Add(pill);
        }
        _tags.Visibility = mask == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Fact(string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        int row = _facts.RowDefinitions.Count;
        _facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = Loc.T(label), FontSize = 12, Opacity = 0.55, Margin = new Thickness(0, 4, 14, 4) };
        var v = new TextBlock { Text = value, FontSize = 12, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        _facts.Children.Add(l);
        _facts.Children.Add(v);
    }

    // ---------------------------------------------------------------- what takes time
    private void Load()
    {
        if (_item is not { IsDrive: false } it) return;
        int id = _shown;
        if (!it.IsDir)
            Run(() =>
            {
                if (Volatile.Read(ref _shown) != id) return;   // the selection moved on
                var img = FinderThumbs.Load(it.Path, 1024);
                if (img != null) Dispatcher.BeginInvoke(() => 
                {
                    if (_shown != id) return;
                    _picture.StretchDirection = StretchDirection.DownOnly;   // a small picture stays small
                    _picture.Source = img;
                });
            });
        _ = LoadFacts(it, id);
    }

    private async Task LoadFacts(FinderItem it, int id)
    {
        List<(string, string)> facts;
        try { facts = await Task.Run(() => Facts(it)); } catch { return; }
        if (_shown != id) return;
        _facts.Children.Clear();
        _facts.RowDefinitions.Clear();
        foreach (var (label, value) in facts) Fact(label, value);
    }

    private static async Task<List<(string, string)>> Facts(FinderItem it)
    {
        var culture = CultureInfo.CurrentCulture;
        var facts = new List<(string, string)>();
        FileSystemInfo fi = it.IsDir ? new DirectoryInfo(it.Path) : new FileInfo(it.Path);
        if (it.IsDir)
        {
            int count = 0;
            try { count = ((DirectoryInfo)fi).EnumerateFileSystemInfos().Count(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !f.Name.StartsWith('.')); } catch { }
            facts.Add(("Items", count.ToString("N0", culture)));
        }
        bool cloud = !it.IsDir && CloudFiles.Is(it.Path);
        if (!it.IsDir && !cloud) try { await AddMedia(facts, it.Path, culture); } catch { }   // not every kind of file has properties
        facts.Add(("Created", fi.CreationTime.ToString("g", culture)));
        facts.Add(("Modified", fi.LastWriteTime.ToString("g", culture)));
        if (cloud) facts.Add(("Preview", Loc.T("Not shown: the file is in the cloud")));
        return facts;
    }

    /// <summary>What Windows knows about photos, videos and sound, RAW files included.</summary>
    private static async Task AddMedia(List<(string, string)> facts, string path, CultureInfo culture)
    {
        const string Width = "System.Image.HorizontalSize", Height = "System.Image.VerticalSize", VideoWidth = "System.Video.FrameWidth", VideoHeight = "System.Video.FrameHeight",
            Rate = "System.Video.FrameRate", Duration = "System.Media.Duration", Camera = "System.Photo.CameraModel", Lens = "System.Photo.LensModel",
            Time = "System.Photo.ExposureTime", Aperture = "System.Photo.FNumber", Iso = "System.Photo.ISOSpeed", Taken = "System.Photo.DateTaken";
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        var p = await file.Properties.RetrievePropertiesAsync(new[] { Width, Height, VideoWidth, VideoHeight, Rate, Duration, Camera, Lens, Time, Aperture, Iso, Taken });
        T Get<T>(string key) => p.TryGetValue(key, out object v) && v is T t ? t : default;

        uint w = Get<uint>(Width), h = Get<uint>(Height);
        if (w == 0) { w = Get<uint>(VideoWidth); h = Get<uint>(VideoHeight); }
        if (w > 0 && h > 0) facts.Add(("Dimensions", $"{w} × {h}"));
        if (Get<ulong>(Duration) is > 0 and var ticks)
        {
            var t = TimeSpan.FromTicks((long)ticks);
            facts.Add(("Duration", t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss")));
        }
        if (Get<uint>(Rate) is > 0 and var rate) facts.Add(("Frame rate", Loc.F("{0} fps", (rate / 1000.0).ToString("0.##", culture))));
        facts.Add(("Camera", Get<string>(Camera)?.Trim('\0', ' ')));
        facts.Add(("Lens", Get<string>(Lens)?.Trim('\0', ' ')));
        var exposure = new List<string>();
        if (Get<double>(Time) is > 0 and var time) exposure.Add(time < 0.4 ? $"1/{Math.Round(1 / time)} s" : time.ToString("0.#", culture) + " s");
        if (Get<double>(Aperture) is > 0 and var f) exposure.Add("f/" + f.ToString("0.#", culture));
        if (Get<ushort>(Iso) is > 0 and var iso) exposure.Add("ISO " + iso);
        facts.Add(("Exposure", string.Join("  ", exposure)));
        if (Get<DateTimeOffset>(Taken) is var taken && taken.Year > 1800) facts.Add(("Taken", taken.LocalDateTime.ToString("g", culture)));
    }
}
