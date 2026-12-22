using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>The Shelf itself: the list of files and everything that can be done with them.</summary>
public static partial class ShelfWindow
{
    // ===================== the panel =====================
    private sealed class ShelfPanel : OverlayWindow
    {
        private readonly ListBox _list = new();
        private readonly TextBlock _count = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 1, 0, 0) };
        private readonly StackPanel _empty = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 20, 0), IsHitTestVisible = false };
        private readonly Border _dropHint = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly Border _dragAll = new() { CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(8, 4, 8, 8), Cursor = Cursors.SizeAll, Background = Brushes.Transparent };
        private readonly Grid _root = new();
        private readonly DispatcherTimer _transientCheck = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly bool _fromDrag;
        private readonly bool _hover;   // opened by the pointer resting on the edge tab: leaves again when the pointer goes away
        private DateTime _awaySince = DateTime.MaxValue;
        private bool _transient;      // opened by a passing drag (or a hover): leaves again if nothing is done with it
        private bool _closing;
        private bool _draggingOut;
        private Point? _pressAt;
        private ListBoxItem _pressItem;
        private bool _deferSelect;

        public ShelfPanel(bool fromDrag, bool hover = false) : base(SurfaceKind.Popup, noActivate: false, liquid: true)
        {
            _hover = hover;
            fromDrag |= hover;   // neither takes the focus from the app that is in front
            _fromDrag = fromDrag;
            _transient = fromDrag;
            ShowActivated = !fromDrag;
            Title = "PearUI Shelf";
            FallbackCornerRadius = 14;
            AllowDrop = true;

            // ---- header: title, count, Clear, close ----
            var header = new Grid { Margin = new Thickness(14, 10, 8, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock { Text = Loc.T("Shelf"), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            _count.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
            Grid.SetColumn(_count, 1);
            header.Children.Add(_count);

            var clear = new Button { Content = Loc.T("Clear"), Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 0, 12, 0), FontSize = 12, Height = 28, VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
            clear.ToolTip = Loc.T("Remove everything from the Shelf. The files themselves are kept.");
            AutomationProperties.SetHelpText(clear, Loc.T("Remove everything from the Shelf. The files themselves are kept."));
            clear.Click += (_, _) => ClearAll();
            Grid.SetColumn(clear, 2);
            header.Children.Add(clear);

            // A drawn chevron (points to the edge the Shelf slides back into) instead of a font glyph: the glyph was small and faint.
            var chevron = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 1,1 L 6,6.5 L 1,12"),
                StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 8, Height = 13, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            chevron.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Brush.Text");
            var close = new Button
            {
                Content = chevron, Style = (Style)FindResource("FlatButton"), Width = 28, Height = 28,
                Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("Hide Shelf (Esc)"),
            };
            AutomationProperties.SetName(close, Loc.T("Hide Shelf"));
            close.Click += (_, _) => CloseShelf();
            Grid.SetColumn(close, 3);
            header.Children.Add(close);

            // ---- the list ----
            _list.Background = Brushes.Transparent;
            _list.BorderThickness = new Thickness(0);
            _list.Padding = new Thickness(6, 0, 6, 0);
            _list.SelectionMode = SelectionMode.Extended;
            _list.SetResourceReference(ForegroundProperty, "Brush.Text");
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(_list, Loc.T("Files on the Shelf"));
            _list.ItemContainerStyle = (Style)XamlReader.Parse(
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>" +
                "<Setter Property='Padding' Value='8,5'/><Setter Property='Margin' Value='0,1'/><Setter Property='HorizontalContentAlignment' Value='Stretch'/>" +
                "<Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/><Setter Property='Background' Value='Transparent'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'>" +
                "<Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1.5' CornerRadius='7' Padding='{TemplateBinding Padding}'><ContentPresenter/></Border>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Brush.Hover}'/></Trigger>" +
                "<Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='{DynamicResource Brush.Pressed}'/>" +
                "<Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/></Trigger>" +
                "</ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");
            _list.PreviewMouseLeftButtonDown += OnListMouseDown;
            _list.PreviewMouseMove += OnListMouseMove;
            _list.PreviewMouseLeftButtonUp += OnListMouseUp;

            _empty.Children.Add(new TextBlock { Text = Loc.T("Drop files here"), FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            var emptyHint = new TextBlock
            {
                Text = Loc.T("The Shelf holds links to your files while you switch apps. Nothing is copied or moved."),
                FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
            };
            emptyHint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
            _empty.Children.Add(emptyHint);

            // ---- footer: the "drag all" handle ----
            var grip = new TextBlock { Text = Glyph(0xE76F), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            grip.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            var allText = new TextBlock { Text = Loc.T("Drag all"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var allRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            allRow.Children.Add(grip);
            allRow.Children.Add(allText);
            _dragAll.Child = allRow;
            _dragAll.SetResourceReference(Border.BorderBrushProperty, "Brush.Separator");
            _dragAll.BorderThickness = new Thickness(1);
            _dragAll.ToolTip = Loc.T("Drag every file on the Shelf to another place");
            AutomationProperties.SetName(_dragAll, Loc.T("Drag all"));
            _dragAll.MouseEnter += (_, _) => _dragAll.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
            _dragAll.MouseLeave += (_, _) => _dragAll.Background = Brushes.Transparent;
            _dragAll.MouseLeftButtonDown += (_, e) => { _pressAt = e.GetPosition(this); _pressItem = null; _dragAll.CaptureMouse(); e.Handled = true; };
            _dragAll.MouseMove += (_, e) =>
            {
                if (_pressAt == null || _pressItem != null || e.LeftButton != MouseButtonState.Pressed || !Moved(e)) return;
                _pressAt = null;
                _dragAll.ReleaseMouseCapture();
                DragOut(Store.Items.ToList(), _dragAll);
            };
            _dragAll.MouseLeftButtonUp += (_, _) => { _pressAt = null; _dragAll.ReleaseMouseCapture(); };

            // ---- layout ----
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.RowDefinitions.Add(new RowDefinition());
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.Children.Add(header);
            Grid.SetRow(_list, 1);
            _root.Children.Add(_list);
            Grid.SetRow(_empty, 1);
            _root.Children.Add(_empty);
            Grid.SetRow(_dragAll, 2);
            _root.Children.Add(_dragAll);
            _dropHint.SetResourceReference(Border.BorderBrushProperty, "Brush.Accent");
            Grid.SetRowSpan(_dropHint, 3);
            _root.Children.Add(_dropHint);
            _root.ClipToBounds = true;
            Content = _root;

            // ---- drop in ----
            DragEnter += OnDragOver;
            DragOver += OnDragOver;
            DragLeave += (_, _) => _dropHint.Visibility = Visibility.Collapsed;
            Drop += OnDrop;

            PreviewKeyDown += OnKey;
            Activated += (_, _) => _transient = false;   // clicked or focused: the user means to keep it
            _transientCheck.Tick += (_, _) =>
            {
                // A drag that opened the Shelf has ended (no mouse button down) without dropping anything here: tidy away.
                if (!_transient) { _transientCheck.Stop(); return; }
                if (_hover)
                {
                    // Opened by hovering: stays while the pointer is on the panel or the tab, goes half a second after it leaves.
                    if (PointerOnShelf()) _awaySince = DateTime.MaxValue;
                    else if (_awaySince == DateTime.MaxValue) _awaySince = DateTime.Now;
                    else if ((DateTime.Now - _awaySince).TotalMilliseconds > 500 && !AnyMouseButtonDown()) CloseShelf();
                    return;
                }
                // Asked of the hardware: the drag belongs to another app's thread, so this thread's own key state is stale.
                if (!AnyMouseButtonDown()) CloseShelf();
            };
            Closed += (_, _) => _transientCheck.Stop();

            Rebuild();
        }

        // ---------- show / hide ----------
        /// <summary>Right edge of the work area of the display under the pointer, centred top to bottom; slides in unless motion is reduced.</summary>
        public void ShowAtPointer()
        {
            Win32.GetCursorPos(out var pt);
            var screen = Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            var area = screen.WorkingArea;
            double s = Win32.GetScaleForScreen(screen);
            double hDip = Math.Max(160, Math.Min(PanelHeight, area.Height / s - 2 * EdgeMargin));
            int w = (int)Math.Ceiling(PanelWidth * s), h = (int)Math.Ceiling(hDip * s);
            int x = area.Right - w - (int)Math.Round(EdgeMargin * s), y = area.Top + (area.Height - h) / 2;

            // Put the window in its final place while it is still hidden, then show it (showing first makes it jump).
            var handle = new WindowInteropHelper(this).EnsureHandle();
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = PanelWidth;
            Height = hDip;
            Left = x / s;
            Top = y / s;
            Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE);

            TranslateTransform slide = null;
            if (!Motion.Reduced)
            {
                slide = new TranslateTransform(28, 0);
                _root.RenderTransform = slide;
            }

            Show();
            if (_fromDrag)
            {
                Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, x, y, w, h, Win32.SWP_NOACTIVATE);
                _transientCheck.Start();
            }
            else
            {
                Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, x, y, w, h, 0);
                ActivateAndFocus();
            }

            if (slide != null)
            {
                var spring = new Motion.Spring(v => slide.X = v);
                Motion.OnNextFrame(() => spring.Start(28, 0, omega: 20, done: () => _root.RenderTransform = null));
            }
        }

        /// <summary>Is the pointer over the panel (with a little margin) or over the edge tab?</summary>
        private bool PointerOnShelf()
        {
            Win32.GetCursorPos(out var pt);
            double s = DpiScale;
            int pad = (int)Math.Round(12 * s);
            if (Win32.GetWindowRect(Handle, out var r) && pt.X >= r.Left - pad && pt.X <= r.Right + pad && pt.Y >= r.Top - pad && pt.Y <= r.Bottom + pad) return true;
            return _tab != null && _tab.IsVisible && Win32.GetWindowRect(_tab.Handle, out var t)
                && pt.X >= t.Left - pad && pt.X <= t.Right + pad && pt.Y >= t.Top - pad && pt.Y <= t.Bottom + pad;
        }

        public void ActivateAndFocus()
        {
            _transient = false;
            Win32.ActivateWindow(Handle);
            Dispatcher.BeginInvoke(FocusList, DispatcherPriority.Input);
        }

        private void FocusList()
        {
            if (_list.Items.Count == 0) { _list.Focus(); return; }
            var item = (_list.SelectedItem ?? _list.Items[0]) as ListBoxItem;
            if (item == null) { _list.Focus(); return; }
            if (_list.SelectedItems.Count == 0) item.IsSelected = true;
            item.Focus();
        }

        /// <summary>Something was dropped (here or on the edge tab): the Shelf stays open after the drag ends.</summary>
        public void MarkDropped() => _transient = false;

        public void CloseShelf()
        {
            if (_closing) return;
            _closing = true;
            _transientCheck.Stop();
            Close();
        }

        // ---------- contents ----------
        /// <summary>Redraws the list from the store, keeping the selection (or selecting <paramref name="select"/>, e.g. files just dropped).</summary>
        public void Rebuild(IEnumerable<string> select = null)
        {
            if (_closing) return;
            var keep = new HashSet<string>(select ?? SelectedPaths(), StringComparer.OrdinalIgnoreCase);
            bool hadFocus = _list.IsKeyboardFocusWithin;
            _list.Items.Clear();
            ListBoxItem first = null;
            int existing = 0;
            foreach (var path in Store.Items)
            {
                bool exists = Store.Exists(path);
                if (exists) existing++;
                var item = MakeItem(path, exists);
                _list.Items.Add(item);
                if (keep.Contains(path))
                {
                    item.IsSelected = true;
                    first ??= item;
                }
            }
            int n = Store.Count;
            _count.Text = n == 0 ? "" : n == 1 ? Loc.T("1 item") : Loc.F("{0} items", n);
            _empty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
            _dragAll.Visibility = existing > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (first != null) _list.ScrollIntoView(first);
            // Rebuilding drops the focused row: put the keyboard back on the (new) selection.
            if (hadFocus || IsActive) Dispatcher.BeginInvoke(() => { if (first != null) first.Focus(); else FocusList(); }, DispatcherPriority.Input);
        }

        private List<string> SelectedPaths() =>
            _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag as string).Where(p => p != null).ToList();

        private ListBoxItem MakeItem(string path, bool exists)
        {
            string name = DisplayName(path);
            var img = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform, Opacity = exists ? 1 : 0.35, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if (exists) LoadIcon(img, path);

            var title = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            var sub = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
            if (exists)
            {
                sub.Text = Path.GetDirectoryName(path.TrimEnd('\\', '/')) ?? "";
            }
            else
            {
                // Greyed, and said in words too (not colour alone).
                title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
                sub.Text = Loc.T("Missing");
                sub.FontWeight = FontWeights.SemiBold;
            }
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            text.Children.Add(title);
            text.Children.Add(sub);

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(img);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var item = new ListBoxItem
            {
                Content = row, Tag = path,
                ToolTip = exists ? path : Loc.F("{0} (missing: it was moved, renamed or deleted)", path),
            };
            AutomationProperties.SetName(item, exists ? name : Loc.F("{0}, missing", name));
            AutomationProperties.SetHelpText(item, Loc.T("Enter opens it. Delete removes it from the Shelf; the file itself is kept."));
            item.ContextMenu = ItemMenu(item);
            return item;
        }

        private static readonly HashSet<string> PictureExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".ico",
            ".mp4", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".m4v",
        };

        /// <summary>
        /// Pictures and videos show a small preview; everything else shows its file icon. The preview of a document (a PDF) is a
        /// page drawn on a grey tile with the file-type badge on it, which looks like a smudge at this size.
        /// </summary>
        private static void LoadIcon(Image img, string path)
        {
            int px = ShellIcons.PixelsFor(32);
            bool preview = Directory.Exists(path) ? false : PictureExtensions.Contains(Path.GetExtension(path));
            Task.Run(() => preview ? ShellIcons.GetThumbnail(path, px) : (ShellIcons.Get(path, px) ?? ShellIcons.GetThumbnail(path, px))).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != null) img.Source = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private ContextMenu ItemMenu(ListBoxItem item)
        {
            var m = new ContextMenu();
            void Add(string header, Action a)
            {
                var mi = new MenuItem { Header = Loc.T(header) };
                mi.Click += (_, _) => a();
                m.Items.Add(mi);
            }
            // Acts on the selection when the clicked file is part of it, otherwise on that file alone.
            List<string> Targets() => item.IsSelected ? SelectedPaths() : new List<string> { (string)item.Tag };
            Add("Open", () => OpenFiles(Targets()));
            Add(Launch.RevealLabel, () => Launch.Reveal((string)item.Tag));
            Add("Copy", () => CopyFiles(Targets()));
            m.Items.Add(new Separator());
            Add("Remove from Shelf", () => RemoveFiles(Targets()));
            return m;
        }

        // ---------- keyboard ----------
        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            switch (e.Key)
            {
                case Key.Escape:
                    CloseShelf();
                    break;
                case Key.V when ctrl:
                    PasteFiles();
                    break;
                case Key.C when ctrl:
                    CopyFiles(SelectedPaths());
                    break;
                case Key.Enter when Keyboard.Modifiers == ModifierKeys.None:
                    OpenFiles(SelectedPaths());
                    break;
                case Key.Delete when Keyboard.Modifiers == ModifierKeys.None:
                    RemoveSelected();
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void RemoveSelected()
        {
            var paths = SelectedPaths();
            if (paths.Count == 0) return;
            // Keep the keyboard where it was: select the file that now takes the first removed one's place.
            int at = _list.Items.IndexOf(_list.SelectedItems.OfType<ListBoxItem>().OrderBy(i => _list.Items.IndexOf(i)).First());
            RemoveFiles(paths);
            if (_list.Items.Count == 0) { _list.Focus(); return; }
            var next = (ListBoxItem)_list.Items[Math.Min(at, _list.Items.Count - 1)];
            _list.SelectedItems.Clear();
            next.IsSelected = true;
            next.Focus();
        }

        private void PasteFiles()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return;
                var list = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (list.Count > 0) AddFiles(list);
            }
            catch { }   // the clipboard can be locked by another app for a moment
        }

        private static void CopyFiles(List<string> paths)
        {
            var sc = new StringCollection();
            foreach (var p in paths) if (Store.Exists(p)) sc.Add(p);
            if (sc.Count == 0) return;
            try { Clipboard.SetFileDropList(sc); }
            catch { }
        }

        private static void OpenFiles(List<string> paths)
        {
            foreach (var p in paths) if (Store.Exists(p)) Launch.Open(p);
        }

        // ---------- drop in ----------
        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            // Files dragged out of the Shelf and let go over it again change nothing.
            e.Effects = _draggingOut ? DragDropEffects.None : DropEffect(e);
            _dropHint.Visibility = e.Effects == DragDropEffects.None ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            _dropHint.Visibility = Visibility.Collapsed;
            if (_draggingOut) return;
            var files = DroppedFiles(e);
            if (files is not { Length: > 0 }) return;
            _transient = false;
            e.Effects = DropEffect(e);
            AddFiles(files);
        }

        // ---------- drag out ----------
        private static ListBoxItem ItemFrom(object source)
        {
            var d = source as DependencyObject;
            while (d != null && d is not ListBoxItem)
                d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            return d as ListBoxItem;
        }

        private bool Moved(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            return Math.Abs(p.X - _pressAt.Value.X) >= SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(p.Y - _pressAt.Value.Y) >= SystemParameters.MinimumVerticalDragDistance;
        }

        private void OnListMouseDown(object sender, MouseButtonEventArgs e)
        {
            _pressAt = null;
            _deferSelect = false;
            var item = ItemFrom(e.OriginalSource);
            _pressItem = item;
            if (item == null) return;
            _pressAt = e.GetPosition(this);
            if (e.ClickCount == 2)
            {
                _pressAt = null;
                OpenFiles(new List<string> { (string)item.Tag });
                e.Handled = true;
                return;
            }
            // Pressing on a file that is already part of a multiple selection must not shrink the selection to that one file
            // before a drag starts; a plain click (no drag) still selects just it, on release.
            if (item.IsSelected && _list.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
            {
                _deferSelect = true;
                item.Focus();
                e.Handled = true;
            }
        }

        private void OnListMouseMove(object sender, MouseEventArgs e)
        {
            if (_pressAt == null || _pressItem == null || e.LeftButton != MouseButtonState.Pressed || !Moved(e)) return;
            var item = _pressItem;
            _pressAt = null;
            _deferSelect = false;
            var paths = item.IsSelected ? SelectedPaths() : new List<string> { (string)item.Tag };
            DragOut(paths, item);
        }

        private void OnListMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_deferSelect && _pressItem != null)
            {
                _list.SelectedItems.Clear();
                _pressItem.IsSelected = true;
            }
            _deferSelect = false;
            _pressAt = null;
        }

        /// <summary>
        /// A standard Windows file drag, so Explorer, the desktop, mail and chat apps all accept it. Move is not offered, so dragging out
        /// never moves the real files: the target copies them or links to them.
        /// </summary>
        private void DragOut(List<string> paths, UIElement source)
        {
            var files = paths.Where(Store.Exists).ToArray();
            if (files.Length == 0) return;
            _draggingOut = true;
            source.Opacity = 0.5;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, files);
                DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Link);
            }
            catch { }
            finally
            {
                _draggingOut = false;
                source.Opacity = 1;
            }
        }
    }
}
