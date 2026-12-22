using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Dock;

/// <summary>What is in the Dock: which items there are, and the picture and the mouse handling of each.</summary>
public partial class DockWindow
{
    public void RebuildItems()
    {
        var apps = WindowTracker.Instance.Apps;
        var used = new HashSet<RunningApp>();
        var list = new List<Item>();

        foreach (var pin in Workspaces.DockPins.Current.DistinctBy(p => p.Target))   // the same pin twice would be one picture in two places
        {
            var run = apps.FirstOrDefault(a => !used.Contains(a) && WindowTracker.Matches(pin, a));
            if (run != null) used.Add(run);
            list.Add(new Item { Kind = Kind.App, Key = "pin:" + pin.Target, Name = DisplayName(pin), Pin = pin, Running = run, IconSource = pin.Target });
        }
        if (S.DockShowAllApps)
            list.Insert(Math.Min(1, list.Count), new Item { Kind = Kind.AllApps, Key = "allapps", Name = "All Apps" });
        if (S.DockShowMissionControl)
            list.Insert(Math.Min(S.DockShowAllApps ? 2 : 1, list.Count), new Item { Kind = Kind.MissionControl, Key = "missioncontrol", Name = "Mission Control" });

        if (S.DockShowRunningApps)
        {
            var extras = apps.Where(a => !used.Contains(a)).ToList();
            if (extras.Count > 0)
            {
                list.Add(new Item { Kind = Kind.Separator, Key = "sep:running" });
                foreach (var a in extras)
                    list.Add(new Item { Kind = Kind.App, Key = "run:" + a.Key, Name = a.Name, Running = a, IconSource = a.IconSource });
            }
        }

        list.Add(new Item { Kind = Kind.Separator, Key = "sep:system" });
        list.AddRange(FolderItems().DistinctBy(i => i.Key));
        list.Add(new Item { Kind = Kind.Downloads, Key = "downloads", Name = "Downloads", IconSource = DownloadsPath });
        list.AddRange(MinimisedItems());
        list.Add(new Item { Kind = Kind.Trash, Key = "trash", Name = "Recycle Bin", IconSource = TrashParsingName });

        UpdateFit(list);
        var old = _items.ToDictionary(i => i.Key, i => i);
        var shown = new List<UIElement>();
        foreach (var it in list)
        {
            it.Size = old.TryGetValue(it.Key, out var o) ? o.Size : IconSize;
            it.View = GetView(it);
            if (it.View.Line != null) shown.Add(it.View.Line);
            else
            {
                shown.Add(it.View.Root);
                shown.Add(it.View.Dot);
                // The dot means "open on this desktop right now": the app has a window here. A program that only runs in the
                // background (closed to the tray) or has its windows on another desktop gets no dot.
                it.View.Dot.Visibility = it.Running != null && it.Running.Windows.Count > 0 ? Visibility.Visible : Visibility.Hidden;
            }
        }

        ShowIcons(shown);

        // Forget views of items that disappeared.
        foreach (var k in _views.Keys.Except(list.Select(i => i.Key)).ToList()) _views.Remove(k);
        foreach (var i in _items) if (i.Kind == Kind.Window && !_views.ContainsKey(i.Key)) Pictures.Remove(i.Window);

        _items = list;
        UpdateBadges();
        Layout(false);

        // A window that was just minimised grows into its place.
        var grown = list.Where(i => i.Kind == Kind.Window && !old.ContainsKey(i.Key)).ToList();
        if (grown.Count == 0 || old.Count == 0) return;
        foreach (var it in grown) it.Size = 4;
        Layout(true);
        StartRendering(0.6);
    }

    /// <summary>Puts these in the Dock, in this order, and leaves the ones that are there already alone: this runs each time any window opens or closes.</summary>
    private void ShowIcons(List<UIElement> shown)
    {
        var layer = IconLayer.Children;
        var keep = new HashSet<UIElement>(shown);
        for (int i = layer.Count - 1; i >= 0; i--) if (!keep.Contains(layer[i])) layer.RemoveAt(i);
        for (int i = 0; i < shown.Count; i++)
        {
            if (i < layer.Count && ReferenceEquals(layer[i], shown[i])) continue;
            layer.Remove(shown[i]);   // it moved
            layer.Insert(i, shown[i]);
        }
    }

    /// <summary>Moves a pinned app to where the pointer is while dragging it along the Dock.</summary>
    private void ReorderPinned(string key, double x)
    {
        var cur = _items.FirstOrDefault(i => i.Key == key);
        var target = ItemAtX(x);
        if (cur == null || target == null || target == cur || target.Kind != Kind.App || target.Pin == null) return;
        int from = _items.IndexOf(cur), to = _items.IndexOf(target);
        _items.RemoveAt(from);
        _items.Insert(to, cur);
        Workspaces.DockPins.Current = _items.Where(i => i.Kind == Kind.App && i.Pin != null).Select(i => i.Pin).ToList();
        StartRendering(0.8);   // the render loop slides the others into their new places
    }

    private ItemView GetView(Item it)
    {
        if (_views.TryGetValue(it.Key, out var v)) return v;

        if (it.Kind == Kind.Separator)
        {
            var line = new Rectangle { Width = 1, IsHitTestVisible = false };
            line.SetResourceReference(Shape.FillProperty, "Brush.Separator");
            v = new ItemView { Line = line };
        }
        else
        {
            var bounce = new TranslateTransform();
            var img = new Image { Stretch = Stretch.Uniform, RenderTransform = bounce };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var root = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Arrow };
            root.Children.Add(img);
            var dot = new Ellipse { Width = 3, Height = 3, IsHitTestVisible = false };
            dot.SetResourceReference(Shape.FillProperty, "Brush.DockIndicator");
            v = new ItemView { Root = root, Image = img, Bounce = bounce, Dot = dot };
            if (it.Kind == Kind.App) root.Children.Add(v.Badge = MakeBadge(v));

            string key = it.Key;
            Point? downAt = null;
            bool dragging = false;
            root.MouseLeftButtonDown += (_, e) => { img.Opacity = 0.65; downAt = e.GetPosition(Surface); e.Handled = true; };
            root.MouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || downAt == null) return;
                var pos = e.GetPosition(Surface);
                if (!dragging)
                {
                    if (Math.Abs(pos.X - downAt.Value.X) < 8) return;
                    var me = _items.FirstOrDefault(i => i.Key == key);
                    if (me?.Kind != Kind.App || me.Pin == null) { downAt = null; return; } // only pinned apps can be moved
                    dragging = true;
                    root.CaptureMouse();
                    img.Opacity = 0.92;
                    _dragKey = key;
                    _dragGrab = pos.X - (me.ShownX is var sx && !double.IsNaN(sx) ? sx : me.X);
                    ClosePreview();
                }
                _dragPointerX = pos.X;
                var dragged = _items.FirstOrDefault(i => i.Key == key);
                ReorderPinned(key, pos.X - _dragGrab + (dragged?.Size ?? IconSize) / 2);
                StartRendering(0.6);
            };
            root.MouseLeftButtonUp += (_, e) =>
            {
                img.Opacity = 1;
                downAt = null;
                e.Handled = true;
                if (dragging)
                {
                    dragging = false;
                    _dragKey = null;   // it settles into its slot
                    _slideUntil = DateTime.UtcNow.AddMilliseconds(450);
                    root.ReleaseMouseCapture();
                    SettingsStore.Save(raiseEvent: false);
                    RefreshOthers();
                    StartRendering(0.8);
                    return;
                }
                var cur = _items.FirstOrDefault(i => i.Key == key);
                if (cur != null) Activate(cur);
            };
            root.LostMouseCapture += (_, _) => { if (dragging) { dragging = false; _dragKey = null; _slideUntil = DateTime.UtcNow.AddMilliseconds(450); img.Opacity = 1; SettingsStore.Save(raiseEvent: false); RefreshOthers(); StartRendering(0.8); } };
            root.MouseLeave += (_, _) => { if (!dragging) img.Opacity = 1; };
            root.MouseRightButtonUp += (_, e) =>
            {
                var cur = _items.FirstOrDefault(i => i.Key == key);
                if (cur != null) ShowItemMenu(cur, root);
                e.Handled = true;
            };
            root.MouseDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Middle) return;
                var cur = _items.FirstOrDefault(i => i.Key == key);
                if (cur != null) LaunchNew(cur);
            };

            if (it.Kind == Kind.AllApps) img.Source = AllAppsPicture();
            else if (it.Kind == Kind.Folder) img.Source = FolderPicture;
            else if (it.Kind == Kind.Window) LoadWindowPicture(img, it.Window, it.IconSource);
            else if (it.Kind == Kind.MissionControl) img.Source = AllApps.MissionControlIcon.Create();
            else LoadIconAsync(img, AppCatalog.Instance.IconFor(it.IconSource)); // link-style apps (Steam games) have separate icon files
        }
        _views[it.Key] = v;
        return v;
    }

    /// <summary>The All Apps icon: the Dock's own drawing, or the WhiteSur picture when that style is chosen for it.</summary>
    private static ImageSource AllAppsPicture()
    {
        try
        {
            string picked = MacIcons.OverrideFor(IconStyles.AllAppsKey);
            string chosen = picked ?? (IconStyles.StyleFor(IconStyles.AllAppsKey) is IconStyles.WhiteSur or IconStyles.Mixed ? WhiteSurIcons.FileFor(IconStyles.AllAppsKey) : null);
            if (chosen != null)
            {
                string file = chosen;
                if (file != null)
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit(); bmp.UriSource = new Uri(file); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.EndInit(); bmp.Freeze();
                    return ShellIcons.Normalize(bmp);
                }
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        return AllApps.AllAppsIcon.Create();
    }

    private static void LoadIconAsync(Image img, string source, bool useCache = true)
    {
        ShellIcons.LoadInto(img, source, ShellIcons.PixelsFor(S.DockMagnifiedSize * 1.25), useCache);
    }
}
