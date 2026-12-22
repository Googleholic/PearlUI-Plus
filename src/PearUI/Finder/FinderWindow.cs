using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>One file, folder or drive in the Finder window.</summary>
internal sealed partial class FinderItem : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsDir { get; init; }
    public bool IsDrive { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public string Kind { get; init; } = "";
    public string DateText { get; init; } = "";
    public string SizeText { get; init; } = "";
    /// <summary>Only for things in the Recycle Bin: where the item came from, and the bin's record of it (the $I file).</summary>
    public string OriginalPath { get; init; }
    public string MetaPath { get; init; }

    // Drives (in This PC): how full the drive is, as in Windows: a bar of the used part (red when nearly full) and "x free of y".
    public string UsageText { get; init; } = "";
    public double UsedFraction { get; init; }
    public double UsedWidthWide => 206 * Math.Clamp(UsedFraction, 0, 1);   // the bar in a drive's card
    public Visibility NonDriveVisibility => IsDrive ? Visibility.Collapsed : Visibility.Visible;
    public Brush UsedBrush => UsedFraction >= 0.9 ? RedBar : AccentBar;
    private static readonly Brush RedBar = Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)));
    private static SolidColorBrush _accentBar;
    private static Brush AccentBar => _accentBar?.Color == ThemeManager.Accent ? _accentBar : _accentBar = (SolidColorBrush)Freeze(new SolidColorBrush(ThemeManager.Accent));
    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    // What shows in the icon slot: the file's own icon, the blue folder, or a drive.
    public Visibility FileIconVisibility => !IsDir && !IsDrive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FolderVisibility => IsDir && !IsDrive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DriveVisibility => IsDrive ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler PropertyChanged;
}

/// <summary>
/// Finder: PearUI's own file browser, styled after the Mac one and opened with Win+E in place of File Explorer (Settings → General).
/// A sidebar with Favorites and your drives, back and forward, icon and list views, a path bar at the bottom, search, Quick Look on
/// Space, and the usual file actions: open, rename, copy, paste, new folder, move to the Recycle Bin, drag and drop.
/// </summary>
internal sealed partial class FinderWindow : Window
{
    private static FinderWindow _instance;

    /// <summary>Opens Finder, or brings the open one to the front. <paramref name="path"/> is the folder to show (the last one by default).</summary>
    public static void ShowOrActivate(string path = null)
    {
        if (_instance == null) _instance = new FinderWindow(path);
        else if (!string.IsNullOrEmpty(path)) _instance.NavigateTo(path);
        if (!_instance.IsVisible) _instance.Show();
        if (_instance.WindowState == WindowState.Minimized)
        {
            // Out of the Dock with the genie; the animation brings the window to the front when it ends.
            PearUI.WindowControls.WindowAnimator.Restore(_instance.Handle, activate: true);
            return;
        }
        Win32.ActivateWindow(_instance.Handle);
        _instance.Activate();
        _instance.FocusFiles();
    }

    /// <summary>
    /// Shows a folder that was opened somewhere else (the desktop, a browser, PearUI's own menus), with these files selected. A Finder that
    /// is open keeps what it shows: the folder gets a tab of its own, or the tab it already has. Gives Finder's window.
    /// </summary>
    public static IntPtr ShowFolder(string path, IReadOnlyList<string> select = null)
    {
        if (_instance is not { IsVisible: true } f) ShowOrActivate(path);
        else
        {
            if (!Same(f._path, path) || IsSpecial(f._path))
            {
                int open = f._tabs.FindIndex(t => t != f._tabs[f._tab] && !IsSpecial(t.Path) && Same(t.Path, path));
                if (open >= 0) f.ShowTab(open); else f.OpenTab(path, true);
            }
            ShowOrActivate();
        }
        if (select is { Count: > 0 })
        {
            if (select.Count == 1) _instance._selectAfter = select[0]; else _instance._selectMany = select.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _instance.Reload();   // the files are selected once the folder has been read
        }
        return _instance.Handle;
    }

    /// <summary>Opens a folder in Finder, or in File Explorer when Settings → General says Win+E is File Explorer's.</summary>
    public static void OpenFolder(string path)
    {
        if (SettingsStore.Current.FinderOnWinE || SettingsStore.Current.FoldersInFinder) ShowOrActivate(path); else Launch.Open(path);
    }

    /// <summary>The Recycle Bin: Finder's own view of it, or Windows' when Finder is turned off.</summary>
    public static void OpenTrash()
    {
        if (SettingsStore.Current.FinderOnWinE) ShowOrActivate(TrashPath); else Launch.Open("shell:RecycleBinFolder");
    }

    /// <summary>What Finder's menus in the menu bar do. Runs on the window that is open (nothing when there is none).</summary>
    public static void Do(string command)
    {
        var f = _instance;
        if (f == null) return;
        switch (command)
        {
            case "newfolder": f.NewFolder(); break;
            case "open": f.OpenSelected(); break;
            case "info": f.GetInfo(); break;
            case "compress": f.CompressSelected(); break;
            case "newtab": f.OpenTab(f.NewTabPath, true); break;
            case "close": f.CloseTab(f._tab); break;
            case "undo": f.Undo(); break;
            case "copy": f.CopySelected(); break;
            case "copypath": f.CopyAsPath(); break;
            case "paste": f.Paste(); break;
            case "selectall": f.FilesList.Focus(); f.FilesList.SelectAll(); break;
            case "rename": f.RenameSelected(); break;
            case "trash": if (f.InTrash) f.DeleteNowSelected(); else f.TrashSelected(); break;
            case "find": f._search.Focus(); f._search.SelectAll(); break;
            case "quicklook": f.QuickLookSelected(); break;
            case "icons": f.ChooseView(View.Icons); break;
            case "list": f.ChooseView(View.List); break;
            case "columns": f.ChooseView(View.Columns); break;
            case "preview": f.TogglePreview(); break;
            case "hidden": f._showHidden = !f._showHidden; f.Reload(); break;
            case "refresh": f.Refresh(); break;
            case "back": f.GoBack(); break;
            case "forward": f.GoForward(); break;
            case "up": f.GoUp(); break;
            case "sort:Name": case "sort:Modified": case "sort:Size": case "sort:Kind":
                string key = command.Substring(5);
                if (f._sortKey == key) f._sortAsc = !f._sortAsc; else { f._sortKey = key; f._sortAsc = true; }
                f.ApplySort(); f.UpdateHeader();
                break;
            case "trashbin": f.NavigateTo(TrashPath); break;
            case "thispc": f.NavigateTo(ThisPc); break;
            default:
                if (command.StartsWith("go:")) f.NavigateTo(command.Substring(3));
                break;
        }
    }

    /// <summary>A click on Finder's Dock icon: opens or shows it; when it is already the window in front, it goes into the Dock.</summary>
    public static void DockClick()
    {
        var f = _instance;
        if (f == null) _instance = f = new FinderWindow(null);
        if (!f.IsVisible) f.OpenWithGenie();
        else if (f.WindowState != WindowState.Minimized && (f.IsActive || Win32.GetForegroundWindow() == f.Handle))
            PearUI.WindowControls.WindowAnimator.Minimize(f.Handle);
        else ShowOrActivate();
    }

    /// <summary>
    /// Opens the window out of its Dock icon: it is shown out of sight, photographed, and moved to its place as the genie ends.
    /// </summary>
    private void OpenWithGenie()
    {
        bool placed = !double.IsNaN(Left) && !double.IsNaN(Top) && Left > -10000;
        double l = Left, t = Top;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        Left = -20000; Top = 0;
        Show();
        var wait = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(120) };   // let it draw once
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            var h = Handle;
            if (h == IntPtr.Zero) return;
            Win32.GetWindowRect(h, out var wr);
            int tx, ty;
            if (placed) { double k = VisualTreeHelper.GetDpi(this).DpiScaleX; tx = (int)Math.Round(l * k); ty = (int)Math.Round(t * k); }
            else
            {
                var wa = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
                tx = wa.Left + (wa.Width - wr.Width) / 2; ty = wa.Top + (wa.Height - wr.Height) / 2;
            }
            void Place() => Win32.SetWindowPos(h, IntPtr.Zero, tx, ty, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            if (!IsVisible) { Place(); ShowActivated = true; return; }   // hidden again already: it must not come back off the screen
            PearUI.WindowControls.WindowAnimator.Open(h, tx, ty, () =>
            {
                Place();
                if (!IsVisible) { ShowActivated = true; return; }
                ShowActivated = true;
                Win32.ActivateWindow(h);
                Activate();
                FocusFiles();
            });
        };
        wait.Start();
    }

    /// <summary>The Win+E behaviour: opens Finder, or hides it again when it is the window in front. A hidden Finder keeps its place.</summary>
    public static void Toggle()
    {
        if (_instance != null && _instance.IsVisible && _instance.IsActive && _instance.WindowState != WindowState.Minimized) _instance.Hide();
        else ShowOrActivate();
    }

    // ---------------------------------------------------------------- state
    private const string ThisPc = "";   // the "folder" that lists the drives
    /// <summary>The "folder" that lists the Recycle Bin (Finder's own view of it, in place of the one Windows shows).</summary>
    internal const string TrashPath = "::trash";

    private readonly BulkItems _items = new();
    private ListCollectionView _view;
    private readonly FinderList _list = new();
    private readonly TextBox _search = new();
    private readonly StackPanel _sidebar = new();
    private readonly StackPanel _pathBar = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _countText = new() { FontSize = 11.5, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _titleText = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _header = new() { Height = 26 };
    private readonly List<(Border Row, string Path, TextBlock Glyph)> _sidebarRows = new();
    private readonly List<string> _history = new();
    private int _at = -1;
    private string _path = ThisPc;
    private bool _icons = true, _showHidden;
    private string _sortKey = "Name";
    private bool _sortAsc = true;
    private Border _backBtn, _forwardBtn, _iconsBtn, _listBtn, _emptyBtn;
    private FolderWatch _watch;
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private int _loadId;
    private string _selectAfter;   // a folder just made or renamed: selected once the list has been read again
    private Point _dragStart;
    private readonly Border _mainSurface = new();
    private IntPtr _registered;   // the window's handle as given to WindowTracker
    private bool _maximized;
    private Rect _normalBounds;
    private readonly bool _lightsRight = SettingsStore.Current.WindowControlsPosition != "Left";
    private readonly bool _rightToLeft = Loc.Current == "he";

    private bool InTrash => _path == TrashPath;
    private bool IsVirtual => IsSpecial(_path);   // not a real folder: no new folders, no paste, no watching

    private static bool Dark => ThemeManager.IsDark;
    private IntPtr Handle => new WindowInteropHelper(this).Handle;
    private static Color Ink(double alpha) => Dark ? Color.FromArgb((byte)(alpha * 255), 255, 255, 255) : Color.FromArgb((byte)(alpha * 255), 0, 0, 0);
    private static Brush InkBrush(double alpha) => new SolidColorBrush(Ink(alpha));
    private static Brush TextBrush => new SolidColorBrush(Dark ? Color.FromRgb(0xF2, 0xF2, 0xF2) : Color.FromRgb(0x1D, 0x1D, 0x1F));

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string a, string b);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // ---------------------------------------------------------------- the window
    private FinderWindow(string path)
    {
        Title = "Finder";
        Width = 980;
        Height = 620;
        MinWidth = 640;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = true;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0),
        });
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(FontFamilyProperty, "Font.UI");
        FontSize = 13;
        PearLogo.ApplyWindowIcon(this);

        var root = new Grid();
        int sidebarColumn = _rightToLeft ? 1 : 0;
        var sidebarWidth = new GridLength(SidebarWidth);
        var contentWidth = new GridLength(1, GridUnitType.Star);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = _rightToLeft ? contentWidth : sidebarWidth });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = _rightToLeft ? sidebarWidth : contentWidth });

        // As in macOS 26: one solid window, with the sidebar a pane of glass let into it. The surface has a hole there, through which the
        // window's own blur shows.
        Grid.SetColumnSpan(_surface, 2);
        root.Children.Add(_surface);
        var sidebarHost = _sidebarPane;
        sidebarHost.Child = BuildSidebar();
        Grid.SetColumn(sidebarHost, sidebarColumn);
        root.Children.Add(sidebarHost);

        // The empty strip above the sidebar moves the window too (the toolbar is not the only place to grab it).
        var sidebarTop = new Border { Height = SidebarTop, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent };
        Grid.SetColumn(sidebarTop, sidebarColumn);
        root.Children.Add(sidebarTop);
        AttachDrag(sidebarTop);

        _mainSurface.Child = BuildMain();
        Grid.SetColumn(_mainSurface, 1 - sidebarColumn);
        root.Children.Add(_mainSurface);

        // The red, yellow and green buttons, over the top of the window on whichever side Settings → General says.
        var lights = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        GlassChrome.AddCaptionButtons(lights, this, ToggleMaximize);
        Grid.SetColumnSpan(lights, 2);
        root.Children.Add(lights);
        Content = root;

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
        _view.Filter = Matches;
        ApplySort();
        _list.ItemsSource = _view;

        // Finder counts as an app: it shows as running on the Dock's File Explorer icon, in Alt+Tab and in Mission Control, so it can be
        // found again after switching to another app.
        string explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        SourceInitialized += (_, _) => { ApplyLook(); _registered = Handle; WindowTracker.Instance.RegisterOwnWindow(_registered, explorer); };
        Loaded += (_, _) => FocusFiles();
        PreviewKeyDown += OnKey;
        Activated += (_, _) => WindowTracker.Instance.NotifyOwnActivated(Handle);   // the menu bar follows: "Finder" and its menus
        // The first Activated comes before the window has registered itself (see SourceInitialized): say it again once it is drawn.
        ContentRendered += (_, _) => { if (IsActive) WindowTracker.Instance.NotifyOwnActivated(Handle); };
        // Windows' own maximize (dragging the window to the top edge, or a snap) draws it under the menu bar, with the toolbar and the
        // buttons out of reach: Finder zooms itself into the usable part of the screen instead, which is what the green button does.
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Maximized) return;
            WindowState = WindowState.Normal;
            if (!_maximized) ToggleMaximize();
        };
        // The toolbar must never end up above the usable area, under the menu bar.
        LocationChanged += (_, _) =>
        {
            if (_maximized || _clampingTop || WindowState != WindowState.Normal || Handle == IntPtr.Zero) return;
            double top = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea.Top / Win32.GetScaleForWindow(Handle);
            if (Top >= top) return;
            _clampingTop = true;
            Top = top;
            _clampingTop = false;
        };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            if (IsVisible) Reload(); else _missedChange = true;   // hidden (Win+E): read the folder once, when it is shown again
        };
        IsVisibleChanged += (_, _) => { if (IsVisible && _missedChange) Reload(); else { ShowSizes(); ShowGit(); } };
        Closed += (_, _) =>
        {
            WindowTracker.Instance.UnregisterOwnWindow(_registered);   // the handle is gone by now: the one noted when the window was made
            ThemeManager.ThemeChanged -= OnLookChanged;
            Drives.Changed -= OnAnswers;
            Places.Changed -= OnAnswers;
            _loadId++; _visit++;   // nothing that is still being read is wanted any more
            SettingsStore.Changed -= OnLookChanged;
            _reloadTimer.Stop();
            StopWatching();
            StopSizes();
            CloseColumns(0);
            _instance = null;
            LeaveGit();
        };
        ThemeManager.ThemeChanged += OnLookChanged;
        Drives.Changed += OnAnswers;
        Places.Changed += OnAnswers;
        SettingsStore.Changed += OnLookChanged;

        SetViewMode(true);
        NavigateTo(string.IsNullOrEmpty(path) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : path);
    }

    private bool _clampingTop, _missedChange, _lookQueued;

    /// <summary>Lets the window be dragged by the empty parts of <paramref name="area"/>; a double-click zooms it. A zoomed window is first
    /// given back its old size, under the pointer, so dragging it works as it does everywhere else.</summary>
    private void AttachDrag(FrameworkElement area)
    {
        area.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.OriginalSource is not DependencyObject src || IsInteractiveForDrag(src)) return;
            if (e.ClickCount == 2) { ToggleMaximize(); return; }
            if (_maximized)
            {
                var pos = e.GetPosition(this);
                double fx = ActualWidth > 0 ? pos.X / ActualWidth : 0.5;
                var screen = PointToScreen(pos);
                double s = Win32.GetScaleForWindow(Handle);
                _maximized = false;
                Width = _normalBounds.Width; Height = _normalBounds.Height;
                Left = screen.X / s - fx * Width;
                Top = screen.Y / s - Math.Min(pos.Y, 24);
            }
            try { DragMove(); } catch { }
        };
    }

    private static bool IsInteractiveForDrag(DependencyObject d)
    {
        while (d != null)
        {
            if (d is ListBoxItem || d is System.Windows.Controls.Primitives.ButtonBase || d is TextBox || (d is FrameworkElement fe && fe.Tag as string == "nodrag")) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void ToggleMaximize()
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        if (!_maximized)
        {
            _normalBounds = new Rect(Left, Top, Width, Height);
            var wa = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;
            double s = Win32.GetScaleForWindow(Handle);
            Left = wa.Left / s; Top = wa.Top / s; Width = wa.Width / s; Height = wa.Height / s;
            _maximized = true;
        }
        else
        {
            Left = _normalBounds.Left; Top = _normalBounds.Top; Width = _normalBounds.Width; Height = _normalBounds.Height;
            _maximized = false;
        }
    }

    // ---------------------------------------------------------------- the main area
    private UIElement BuildMain()
    {
        var main = new Grid();
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(BarHeight) });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

        var top = BuildToolbar();
        Grid.SetRow(top, 0);
        main.Children.Add(top);

        BuildHeader();
        ConfigureList();
        var body = BuildBody();
        Grid.SetRow(body, 2);
        main.Children.Add(body);

        var bottom = new Grid { Margin = new Thickness(12, 0, 12, 0) };
        if (_rightToLeft) bottom.FlowDirection = FlowDirection.RightToLeft;
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pathScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _pathBar, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(pathScroll, 0);
        var git = BuildGitChip();
        Grid.SetColumn(git, 1);
        Grid.SetColumn(_countText, 2);
        bottom.Children.Add(pathScroll);
        bottom.Children.Add(git);
        bottom.Children.Add(_countText);
        Grid.SetRow(bottom, 3);
        main.Children.Add(bottom);
        return main;
    }

    private UIElement BuildToolbar()
    {
        var top = new Grid { Background = Brushes.Transparent };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // back, forward
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });   // title
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // view, sort
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });   // search
        // Only reserve space in the toolbar when the caption buttons sit over the file area.
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_lightsRight && !_rightToLeft ? 92 : 8) });

        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(_rightToLeft && !_lightsRight ? 92 : 12, 0, 6, 0) };
        _backBtn = ToolButton("", "Back (Alt+Left)", GoBack);
        _forwardBtn = ToolButton("", "Forward (Alt+Right)", GoForward);
        nav.Children.Add(Capsule(_backBtn, _forwardBtn));
        Grid.SetColumn(nav, 0);

        Grid.SetColumn(_titleText, 1);
        _titleText.Margin = new Thickness(6, 0, 6, 0);

        var views = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _iconsBtn = ToolButton("", "as Icons (Ctrl+1)", () => ChooseView(View.Icons));
        _listBtn = ToolButton("", "as List (Ctrl+2)", () => ChooseView(View.List));
        var sortBtn = ToolButton("", "Sort By", null);
        sortBtn.MouseLeftButtonUp += (_, _) => ShowMenu(sortBtn, BuildSortMenu());
        var emptyText = new TextBlock { Text = Loc.T("Empty"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _emptyBtn = new Border
        {
            Child = emptyText, Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand, Tag = "nodrag", Visibility = Visibility.Collapsed, ToolTip = "Empty Recycle Bin",
        };
        _emptyBtn.MouseLeftButtonUp += (_, _) => EmptyBin();
        views.Children.Add(_emptyBtn);
        _capsules.Add(_emptyBtn);
        views.Children.Add(Capsule(_iconsBtn, _listBtn, ColumnsButton()));
        views.Children.Add(Capsule(sortBtn, PreviewButton()));
        Grid.SetColumn(views, 2);

        _search.Height = 30;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        var searchInset = new Thickness(30, 0, 10, 0);
        _search.Padding = searchInset;
        _search.BorderThickness = new Thickness(0);
        _search.Background = Brushes.Transparent;
        _search.ToolTip = "Search (Ctrl+F)";
        _search.TextChanged += (_, _) => { if (_columns) FilterColumn(); else _view?.Refresh(); UpdateCount(); };
        var placeholder = new TextBlock { Text = "Search", FontSize = 12, Opacity = 0.5, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = searchInset };
        _search.TextChanged += (_, _) => placeholder.Visibility = string.IsNullOrEmpty(_search.Text) ? Visibility.Visible : Visibility.Collapsed;
        var searchGrid = new Grid();
        if (_rightToLeft) searchGrid.FlowDirection = FlowDirection.RightToLeft;
        searchGrid.Children.Add(_search);
        searchGrid.Children.Add(placeholder);
        var lens = new TextBlock { Text = "\uE721", FontSize = 12, Opacity = 0.6, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
        lens.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        searchGrid.Children.Add(lens);
        var searchBox = new Border { Height = 32, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Child = searchGrid, Tag = "search" };
        _capsules.Add(searchBox);
        Grid.SetColumn(searchBox, 3);

        top.Children.Add(nav); top.Children.Add(_titleText); top.Children.Add(views); top.Children.Add(searchBox);
        AttachDrag(top);
        return top;
    }

    private Border ToolButton(string glyph, string tip, Action click)
    {
        var icon = new TextBlock { Text = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        var b = new Border { Width = 34, Height = 26, CornerRadius = new CornerRadius(13), Child = icon, ToolTip = tip, Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "nodrag" };
        b.MouseEnter += (_, _) => { if (b.Opacity > 0.5) b.Background = InkBrush(0.12); };
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        if (click != null) b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private void BuildHeader()
    {
        _header.Visibility = Visibility.Collapsed;
        _header.Margin = new Thickness(12, 0, 22, 0);
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        string[] keys = { "Name", "Modified", "Size", "Kind" };
        string[] labels = { "Name", "Date Modified", "Size", "Kind" };
        for (int i = 0; i < 4; i++)
        {
            string key = keys[i];
            var t = new TextBlock { Text = labels[i], FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(i == 0 ? 30 : 0, 0, 0, 0), HorizontalAlignment = i == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left, Tag = "hdr" };
            if (i == 2) t.Margin = new Thickness(0, 0, 14, 0);
            var cell = new Border { Child = t, Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = "nodrag" };
            cell.MouseLeftButtonUp += (_, _) => { if (_sortKey == key) _sortAsc = !_sortAsc; else { _sortKey = key; _sortAsc = true; } ApplySort(); UpdateHeader(); };
            Grid.SetColumn(cell, i);
            _header.Children.Add(cell);
        }
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        string[] keys = { "Name", "Modified", "Size", "Kind" };
        string[] labels = { "Name", InTrash ? "Date Deleted" : "Date Modified", "Size", "Kind" };
        for (int i = 0; i < _header.Children.Count; i++)
        {
            var t = (TextBlock)((Border)_header.Children[i]).Child;
            t.Text = Loc.T(labels[i]) + (keys[i] == _sortKey ? (_sortAsc ? "  ▲" : "  ▼") : "");
        }
    }

    // ---------------------------------------------------------------- the path bar
    private void BuildPathBar(bool ask = true)
    {
        _rootName = null;
        _pathBar.Children.Clear();
        void Crumb(string text, string target, string glyph)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var g = new TextBlock { Text = glyph, FontSize = 12, FlowDirection = FlowDirection.LeftToRight, Foreground = AccentInk, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            g.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
            line.Children.Add(g);
            line.Children.Add(new TextBlock { Text = Loc.T(text), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 });
            var b = new Border { Child = line, Padding = new Thickness(4, 2, 4, 2), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            b.MouseEnter += (_, _) => b.Background = InkBrush(0.1);
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (_, _) => NavigateTo(target);
            if (_pathBar.Children.Count > 0)
                _pathBar.Children.Add(new TextBlock { Text = _rightToLeft ? "‹" : "›", FlowDirection = FlowDirection.LeftToRight, Opacity = 0.45, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            _pathBar.Children.Add(b);
        }
        if (_path == ThisPc) { Crumb("This PC", ThisPc, ""); return; }
        if (_path == TrashPath) { Crumb("Recycle Bin", TrashPath, ""); return; }
        if (FinderTags.TagOf(_path) >= 0) { Crumb(PlaceName(_path), _path, "\uE8EC"); return; }

        string root = Path.GetPathRoot(_path) ?? "";
        _rootName = Drives.NameOf(root, ask);   // its letter, until the drive has said what it is called
        Crumb("This PC", ThisPc, "");
        Crumb(_rootName, root, "");
        string acc = root;
        foreach (var part in _path.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            acc = Path.Combine(acc, part);
            Crumb(part, acc, "");
        }
    }

    // ---------------------------------------------------------------- the look
    /// <summary>A theme change and the saved setting behind it both come here: once is enough, because the sidebar asks every drive again.</summary>
    private void OnLookChanged()
    {
        if (_lookQueued) return;
        _lookQueued = true;
        Dispatcher.BeginInvoke(() => { _lookQueued = false; ApplyLook(); BuildSidebarRows(); BuildPathBar(); BuildTabs(); ShowSizes(); ShowGit(); KeepTidy(); });
    }

    private void ApplyLook()
    {
        var h = Handle;
        if (h == IntPtr.Zero) return;
        Backdrop.SetDarkFrame(h, Dark);
        if (Backdrop.BlurAvailable)
        {
            // Frosted glass: the wallpaper blurred behind the window, tinted to the theme (a little more solid than Terminal so lists stay readable).
            Win32.RemoveExStyle(h, Win32.WS_EX_LAYERED);
            var src = HwndSource.FromHwnd(h);
            if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var m = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32.DwmExtendFrameIntoClientArea(h, ref m);
            // A light tint: this is what shows through the sidebar (the file area has its own surface on top).
            var tint = Dark ? Color.FromArgb(0x5A, 0x1C, 0x1C, 0x20) : Color.FromArgb(0x8A, 0xF7, 0xF7, 0xF9);
            if (Environment.OSVersion.Version.Build >= 22621)
            {
                int acrylic = 3; // DWMSBT_TRANSIENTWINDOW
                DwmSetWindowAttribute(h, 38 /*DWMWA_SYSTEMBACKDROP_TYPE*/, ref acrylic, 4);
                Background = new SolidColorBrush(tint);
            }
            else
            {
                Background = Brushes.Transparent;
                Backdrop.EnableBlur(h, tint);
            }
        }
        else
        {
            if (!Dark)
            {
                int none = 1; // DWMSBT_NONE
                DwmSetWindowAttribute(h, 38, ref none, 4);
                var m = new Win32.MARGINS();
                Win32.DwmExtendFrameIntoClientArea(h, ref m);
            }
            Background = new SolidColorBrush(Dark ? Color.FromRgb(0x1C, 0x1C, 0x20) : Color.FromRgb(0xF7, 0xF7, 0xF8));
        }
        Backdrop.SetCorners(h, true, ThemeManager.PopupBorderColor);
        Foreground = TextBrush;
        _search.Foreground = TextBrush;
        _search.CaretBrush = TextBrush;
        PaintViewButtons();
        PaintGlass();
    }
}
