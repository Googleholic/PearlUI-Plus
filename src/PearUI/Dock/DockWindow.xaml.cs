using System.IO;
using System.Runtime.InteropServices;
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
using Forms = System.Windows.Forms;

namespace PearUI.Dock;

/// <summary>The dock: pinned + running apps, Downloads and Recycle Bin, with magnification and bounce.</summary>
public partial class DockWindow : OverlayWindow
{
    private enum Kind { App, Separator, Downloads, Trash, AllApps, MissionControl, Folder, Window }

    private sealed class Item
    {
        public Kind Kind;
        public string Key;
        public string Name;
        public PinnedApp Pin;
        public RunningApp Running;
        public DockFolder Folder;
        public IntPtr Window;     // a minimised window
        public string IconSource;
        public ItemView View;
        public double Size;
        public double Velocity; // for the spring that drives Size
        public double X;          // the slot this item belongs in
        public double ShownX = double.NaN;   // where it is drawn: slides to the slot, or follows the pointer while dragged
        public double SlideV;     // speed of that slide
        public double Top;
    }

    private sealed class ItemView
    {
        public Grid Root;
        public Image Image;
        public TranslateTransform Bounce;
        public Ellipse Dot;
        public Rectangle Line; // separators only
        public FrameworkElement Badge;   // apps only
        public Border BadgePlate;
        public TextBlock BadgeText;
    }

    // Dragging an icon to rearrange: it follows the pointer while the others slide out of its way (like macOS).
    private string _dragKey;
    private double _dragGrab, _dragPointerX;
    private DateTime _slideUntil = DateTime.MinValue;

    private const double Pad = 6;
    private const double BottomMargin = 6;
    private const double DotSpace = 5;
    private const double TipRoom = 44;
    private const string TrashParsingName = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    private static string DownloadsPath => DownloadsFolder.Path;

    private readonly Forms.Screen _screen;
    private static double ConfiguredRadius => SettingsStore.Current.DockCornerRadius;
    // Windows rounds the blur by a fixed 8 DIP and cannot clip it to another shape, so the blur only fits the default plate. Any radius
    // the user picks gets the same look at every value: the clean tinted plate, drawn by PearUI, without the blur.
    private static bool BlurFitsRadius => ConfiguredRadius < 0;
    private readonly DockBackdropWindow _backdrop = !LiquidGlass.Available && Backdrop.BlurAvailable && BlurFitsRadius ? new DockBackdropWindow() : null;
    private readonly Dictionary<string, ItemView> _views = new();
    private List<Item> _items = new();
    private AppBar _appBar;

    private bool _mouseInside;
    private double _mouseX;
    private DateTime _lastInside = DateTime.MinValue;
    private bool _menuOpen;
    private Item _hovered;
    private WindowPreviewPopup _preview;
    private Item _previewFor;
    private DateTime _hoverSince = DateTime.MinValue, _previewLeftAt = DateTime.MinValue;
    private bool _rendering;
    private DateTime _animateUntil;
    private bool _concealed;
    private bool _fullScreenHidden;
    private const double RevealBandDip = 8;
    private double _scale = 1;
    private int _winLeftPx, _winTopPx;

    private static AppSettings S => SettingsStore.Current;
    // The sizes from Settings, and the ones this Dock draws: smaller where they would not fit on its monitor (see UpdateFit). Its window
    // and the space it reserves keep the size from Settings, so a window opening never moves everything else.
    private static double WantedSize => Math.Clamp(S.DockIconSize, 24, 128);
    private static double WantedMagSize => S.DockMagnification ? Math.Clamp(Math.Max(S.DockMagnifiedSize, WantedSize), 24, 160) : WantedSize;
    private static double FullPlateHeight => WantedSize + Pad * 2 + DotSpace;
    private static double WindowHeightDip => WantedMagSize + Pad * 2 + DotSpace + BottomMargin + TipRoom;
    private static double ConcealOffset => FullPlateHeight + BottomMargin + 12;
    private double IconSize => WantedSize * _fit;
    private double MagSize => WantedMagSize * _fit;
    private double Gap => DockFit.Gap(IconSize);
    private double PlateHeight => IconSize + Pad * 2 + DotSpace;

    public DockWindow(Forms.Screen screen)
    {
        _screen = screen;
        InitializeComponent();
        Action reloadIcons = () => Dispatcher.BeginInvoke(() =>
        {
            foreach (var i in _items)
            {
                if (i.Kind == Kind.AllApps && i.View?.Image != null) i.View.Image.Source = AllAppsPicture();
                else if (i.Kind == Kind.Trash && i.View?.Image != null) LoadIconAsync(i.View.Image, TrashParsingName, useCache: false);
            }
            foreach (var i in _items)
                if (i.View?.Image != null && i.IconSource != null && i.Kind is Kind.App or Kind.Downloads)
                    LoadIconAsync(i.View.Image, AppCatalog.Instance.IconFor(i.IconSource));
        });
        MacIcons.IconsChanged += reloadIcons;
        Closed += (_, _) => MacIcons.IconsChanged -= reloadIcons;

        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        // Files dragged from File Explorer (or the Downloads stack) can be dropped on Dock items.
        AllowDrop = true;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
        Drop += OnDrop;
        Loaded += OnLoaded;
        Closed += OnClosed;
        ThemeManager.ThemeChanged += OnThemeChanged;
        if (LiquidGlass.Available)
        {
            // The same glass as the menus, in any shape (see LiquidGlass): it has its own rim and shadow.
            Plate.Effect = null;
            Plate.SetResourceReference(Border.BackgroundProperty, "Brush.LiquidFill");
            LiquidGlass.SetFrost(Plate, 0.45);
            LiquidGlass.SetRadius(Plate, 18);
            NameTip.Effect = null;
            NameTip.BorderThickness = new Thickness(0);
            NameTip.CornerRadius = new CornerRadius(10);
            NameTip.SetResourceReference(Border.BackgroundProperty, "Brush.LiquidFill");
            LiquidGlass.SetRadius(NameTip, 10);
        }
        else if (_backdrop == null && Backdrop.BlurAvailable)
        {
            // A chosen corner radius: no blur window behind the plate, so the plate is the glass itself (see ThemeManager).
            Plate.SetResourceReference(Border.BackgroundProperty, "Brush.DockPlateGlass");
        }
    }

    /// <summary>Shows the blurred backdrop and the dock above it.</summary>
    public void ShowDock()
    {
        if (_backdrop != null)
        {
            _backdrop.Show();
            Owner = _backdrop; // owned windows always stay above their owner
        }
        Show();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _concealed = S.DockAutoHide;   // before it gets its place: an auto-hiding Dock starts out of sight
        _appBar = new AppBar(this, Win32.ABE_BOTTOM,
            () => new Win32.RECT(_screen.Bounds.Left, _screen.Bounds.Top, _screen.Bounds.Right, _screen.Bounds.Bottom),
            () => (int)Math.Ceiling((FullPlateHeight + BottomMargin) * Win32.GetScaleForScreen(_screen)))
        {
            ReserveSpace = !S.DockAutoHide,
            PositionWindow = PositionFromReservedRect,
        };
        _appBar.FullScreenChanged += _ => SlowTick();
        _appBar.Attach();

        WindowTracker.Instance.AppsChanged += RebuildItems;
        DockBadges.Instance.Start();
        DockBadges.Instance.Changed += UpdateBadges;
        RebuildItems();
        StartTimers();
        SlowTick();
        _trashFull = null;   // the icon a new Dock starts with does not know yet whether the bin is full
        CheckTrash();
    }

    private void OnClosed(object sender, EventArgs e)
    {
        WindowTracker.Instance.AppsChanged -= RebuildItems;
        DockBadges.Instance.Changed -= UpdateBadges;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        StopRendering();
        Leave();
        ClosePreview();
        _appBar?.Dispose();
        _backdrop?.Close();
    }

    private bool _tilesDark = ThemeManager.IsDark;   // the theme the icon tiles were last drawn for

    private void OnThemeChanged() => Dispatcher.BeginInvoke(() =>
    {
        foreach (var v in _views.Values)
        {
            v.Dot?.SetResourceReference(Shape.FillProperty, "Brush.DockIndicator");
        }
        // Icon tiles are drawn dark in the dark theme (and light in the light one): redraw them.
        if (_tilesDark == ThemeManager.IsDark) return;
        _tilesDark = ThemeManager.IsDark;
        if (Docks.FirstOrDefault() == this) ShellIcons.InvalidateAll();   // once: the other Docks then share what the first one loads
        foreach (var i in _items)
        {
            if (i.View?.Image == null) continue;
            if (i.Kind == Kind.AllApps) i.View.Image.Source = AllAppsPicture();
            else if (i.Kind == Kind.Trash) LoadIconAsync(i.View.Image, TrashParsingName, useCache: false);
            else if (i.IconSource != null && i.Kind is Kind.App or Kind.Downloads)
                LoadIconAsync(i.View.Image, AppCatalog.Instance.IconFor(i.IconSource));
        }
    });

    // ===================== placement =====================
    private void PositionFromReservedRect(Win32.RECT rc)
    {
        _scale = Win32.GetScaleForScreen(_screen);
        int h = (int)Math.Ceiling(WindowHeightDip * _scale);
        int bottom = S.DockAutoHide ? _screen.Bounds.Bottom : rc.Bottom;
        _winLeftPx = _screen.Bounds.Left;
        _winTopPx = bottom - h;
        if (DpiScale != _scale) PlacePx(_winLeftPx, _winTopPx, 1, 1);   // land on the right monitor first: arriving at another scale resizes the window
        if (!_sliding) _slideY = _concealed ? ConcealOffset : 0;
        if (SlidesWindow) { HideOffset.BeginAnimation(TranslateTransform.YProperty, null); HideOffset.Y = 0; }
        else if (!_sliding) HideOffset.Y = _slideY;   // the displays were rearranged: one is below this one now
        PlacePx(_winLeftPx, SlideTopPx, _screen.Bounds.Width, h);
        Width = _screen.Bounds.Width / _scale;
        Height = WindowHeightDip;
        UpdateFit(_items);
        Layout(false);
    }

    // ===================== items =====================
    /// <summary>The Dock's lowest window, so other topmost windows (the close/minimise animation) can sit just below it. Zero when hidden.</summary>
    public IntPtr ZAnchor()
    {
        try
        {
            if (_backdrop != null && _backdrop.IsVisible && _backdrop.Handle != IntPtr.Zero) return _backdrop.Handle;
            if (IsVisible && Handle != IntPtr.Zero) return LiquidGlass.WindowUnder(Handle) is var glass && glass != IntPtr.Zero ? glass : Handle;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        return IntPtr.Zero;
    }

    /// <summary>Screen position and visible width (pixels) of a window's Dock icon, for a minimised window to fly into.</summary>
    public bool TryGetIconCenter(IntPtr hwnd, out System.Windows.Point center, out double iconWidthPx)
    {
        center = default;
        iconWidthPx = 0;
        try
        {
            if (!IsVisible) return false;
            if (TryGetWindowPlace(hwnd, out center, out iconWidthPx)) return true;
            foreach (var it in _items)
            {
                if (it.Running == null || it.View?.Root == null || !it.Running.Windows.Any(w => w.Hwnd == hwnd)) continue;
                var root = it.View.Root;
                if (root.ActualWidth <= 0) return false;
                center = root.PointToScreen(new System.Windows.Point(root.ActualWidth / 2, root.ActualHeight / 2));
                iconWidthPx = Math.Max(20, it.Size * _scale * 0.72);   // the icon itself, narrower than its slot
                return true;
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        return false;
    }

    // ===================== mouse =====================
    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_concealed) return;
        _mouseX = e.GetPosition(Surface).X;
        _lastInside = DateTime.UtcNow;
        if (!_mouseInside)
        {
            _mouseInside = true;
            HoverZone.Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        }
        StartRendering();
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (_menuOpen) return;
        _mouseInside = false;
        _lastInside = DateTime.UtcNow;
        HoverZone.Fill = null;
        StartRendering(0.5);
    }
}
