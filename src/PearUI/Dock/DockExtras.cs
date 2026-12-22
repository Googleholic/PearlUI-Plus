using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Native;
using PearUI.WindowControls;

namespace PearUI.Dock;

/// <summary>A folder in the Dock, next to Downloads.</summary>
public class DockFolder
{
    public string Path { get; set; } = "";
    /// <summary>In order of name instead of newest first.</summary>
    public bool ByName { get; set; }
}

/// <summary>What this fork adds to the Dock: badges, folders, and minimised windows as small pictures.</summary>
public partial class DockWindow
{
    // ===================== badges =====================
    /// <summary>A red badge in the top right corner of an icon. It is part of the icon's grid, so it grows and bounces with it.</summary>
    private static FrameworkElement MakeBadge(ItemView view)
    {
        view.BadgeText = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 1),
        };
        view.BadgePlate = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)), Child = view.BadgeText };
        var grid = new Grid { IsHitTestVisible = false, RenderTransform = view.Bounce, Visibility = Visibility.Collapsed };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(60, GridUnitType.Star) });
        grid.Children.Add(new Viewbox { Child = view.BadgePlate, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top });
        return grid;
    }

    private void UpdateBadges()
    {
        foreach (var it in _items)
        {
            if (it.Kind != Kind.App || it.View?.Badge == null) continue;
            string text = S.DockBadges ? DockBadges.Instance.For(it.Pin, it.Running) : null;
            it.View.Badge.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            if (text == null) continue;
            // A number sits on a plate 20 high. A plain dot is smaller, with room around it, so it is not blown up to the same size.
            bool dot = text == "";
            it.View.BadgeText.Text = text;
            it.View.BadgeText.Visibility = dot ? Visibility.Collapsed : Visibility.Visible;
            it.View.BadgePlate.Width = dot ? 13 : double.NaN;
            it.View.BadgePlate.Height = dot ? 13 : 20;
            it.View.BadgePlate.MinWidth = dot ? 0 : 20;
            it.View.BadgePlate.Margin = dot ? new Thickness(0, 3, 3, 4) : default;
        }
    }

    // ===================== folders =====================
    /// <summary>The blue folder, as Finder draws it.</summary>
    internal static readonly ImageSource FolderPicture = DrawFolder();

    private static ImageSource DrawFolder()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(-5, -11, 74, 74))));   // square, with the room other icons have
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x3B, 0x93, 0xDC)), null, Geometry.Parse("M4,2 H22 L29,9 H60 A4,4 0 0 1 64,13 V46 A4,4 0 0 1 60,50 H4 A4,4 0 0 1 0,46 V6 A4,4 0 0 1 4,2 Z")));
        group.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0x7C, 0xCB, 0xFF), Color.FromRgb(0x43, 0xA6, 0xF5), 90), null, Geometry.Parse("M0,17 A4,4 0 0 1 4,13 H60 A4,4 0 0 1 64,17 V46 A4,4 0 0 1 60,50 H4 A4,4 0 0 1 0,46 Z")));
        var picture = new DrawingImage(group);
        picture.Freeze();
        return picture;
    }

    private static string FolderName(string path)
    {
        string name = System.IO.Path.GetFileName(path.TrimEnd('\\', '/'));
        return name.Length > 0 ? name : path;
    }

    private static IEnumerable<Item> FolderItems() => (S.DockFolders ?? new()).Where(f => !string.IsNullOrWhiteSpace(f.Path))
        .Select(f => new Item { Kind = Kind.Folder, Key = "folder:" + f.Path.ToLowerInvariant(), Name = FolderName(f.Path), Folder = f, IconSource = f.Path });

    private void AddFolder()
    {
        var pick = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Choose a folder for the Dock") };
        _menuOpen = true;   // an auto-hiding Dock waits
        try { if (pick.ShowDialog() != true) return; }
        finally { _menuOpen = false; _lastInside = DateTime.UtcNow; }
        S.DockFolders ??= new();
        if (S.DockFolders.Any(f => string.Equals(f.Path, pick.FolderName, StringComparison.OrdinalIgnoreCase))) return;
        S.DockFolders.Add(new DockFolder { Path = pick.FolderName });
        SettingsStore.Save(raiseEvent: false);
        RefreshAll();
    }

    private void AddFolderMenu(Item it, ContextMenu menu)
    {
        void Add(string header, Action run, bool isChecked = false)
        {
            var mi = new MenuItem { Header = header, IsChecked = isChecked };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        void Sort(bool byName) { it.Folder.ByName = byName; SettingsStore.Save(raiseEvent: false); }

        Add("Open", () => PearUI.Finder.FinderWindow.OpenFolder(it.Folder.Path));
        menu.Items.Add(new Separator());
        Add("Newest First", () => Sort(false), !it.Folder.ByName);
        Add("Sort by Name", () => Sort(true), it.Folder.ByName);
        menu.Items.Add(new Separator());
        Add("Add Folder to Dock…", () => Dispatcher.BeginInvoke(() => AddFolder()));   // after the menu has gone
        Add("Remove from Dock", () => { S.DockFolders.Remove(it.Folder); SettingsStore.Save(raiseEvent: false); RefreshAll(); });
    }

    /// <summary>The same drive: move, like File Explorer. Another drive: copy, so nothing leaves the place it was dragged from.</summary>
    private static async Task DropInto(string folder, string[] files)
    {
        static bool Same(string a, string b) => string.Equals(a?.TrimEnd('\\'), b?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        var from = files.Where(f => !Same(System.IO.Path.GetDirectoryName(f), folder) && !Same(f, folder))
            .ToLookup(f => Same(System.IO.Path.GetPathRoot(f), System.IO.Path.GetPathRoot(folder)));
        if (from[true].Any()) await FileOps.MoveAsync(from[true].ToArray(), folder);
        if (from[false].Any()) await FileOps.CopyAsync(from[false].ToArray(), folder);
    }

    // ===================== minimised windows =====================
    private const int MaxMinimised = 10;
    private static readonly List<IntPtr> _minimised = new();   // in the order they were minimised, the same in every Dock

    // Stage Manager minimises windows itself, and has its own strip for them.
    private static bool ShowsMinimised => S.DockMinimizedWindows && !StageManager.StageManager.Instance.Enabled;

    private List<Item> MinimisedItems()
    {
        var list = new List<Item>();
        if (!ShowsMinimised) { _minimised.Clear(); return list; }
        var now = new Dictionary<IntPtr, (RunningApp App, AppWindow Window)>();
        foreach (var app in WindowTracker.Instance.Apps)
            foreach (var w in app.Windows)
                if (w.Minimized) now[w.Hwnd] = (app, w);
        _minimised.RemoveAll(h => !now.ContainsKey(h));
        _minimised.AddRange(now.Keys.Where(h => !_minimised.Contains(h)));
        foreach (var h in _minimised.TakeLast(MaxMinimised))
        {
            var (app, w) = now[h];
            list.Add(new Item { Kind = Kind.Window, Key = "win:" + h, Name = string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title, Window = h, IconSource = app.IconSource });
        }
        return list;
    }

    private static async void LoadWindowPicture(Image img, IntPtr hwnd, string iconSource) => img.Source = await WindowPicture(hwnd, iconSource);

    /// <summary>The window's last picture with the app's icon on its corner; only the icon for a window there is no picture of.</summary>
    private static async Task<ImageSource> DrawWindowPicture(IntPtr hwnd, string iconSource)
    {
        try
        {
            var picture = WindowAnimator.PictureOf(hwnd);
            var icon = await ShellIcons.GetAsync(AppCatalog.Instance.IconFor(iconSource), 128);
            if (picture == null) return icon;

            const double side = 256, badge = 104;
            double k = Math.Min(side / picture.PixelWidth, side / picture.PixelHeight);
            double w = picture.PixelWidth * k, h = picture.PixelHeight * k;
            var area = new Rect((side - w) / 2, (side - h) / 2, w, h);
            var drawing = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
            using (var dc = drawing.RenderOpen())
            {
                dc.PushClip(new RectangleGeometry(area, 14, 14));
                dc.DrawImage(picture, area);
                dc.Pop();
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)), 2), area, 14, 14);
                if (icon != null) dc.DrawImage(icon, new Rect(side - badge, Math.Min(side, area.Bottom + badge * 0.3) - badge, badge, badge));
            }
            var done = new RenderTargetBitmap((int)side, (int)side, 96, 96, PixelFormats.Pbgra32);
            done.Render(drawing);
            done.Freeze();
            return done;
        }
        catch { return null; }
    }

    /// <summary>Where a window that is being minimised will appear (just left of the Recycle Bin), or where its picture is now.</summary>
    private bool TryGetWindowPlace(IntPtr hwnd, out Point center, out double widthPx)
    {
        center = default;
        widthPx = 0;
        if (!ShowsMinimised) return false;
        var tile = _items.FirstOrDefault(i => i.Kind == Kind.Window && i.Window == hwnd);
        var root = (tile ?? _items.FirstOrDefault(i => i.Kind == Kind.Trash))?.View?.Root;
        if (root == null || root.ActualWidth <= 0) return false;
        center = root.PointToScreen(new Point(tile != null ? root.ActualWidth / 2 : -Gap / 2, root.ActualHeight / 2));
        widthPx = Math.Max(20, IconSize * _scale * 0.9);
        return true;
    }
}
