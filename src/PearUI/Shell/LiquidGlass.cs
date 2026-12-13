using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PearUI.Native;
using PearUI.Themes;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using ContainerVisual = Windows.UI.Composition.ContainerVisual;
using Visual = Windows.UI.Composition.Visual;

namespace PearUI.Shell;

/// <summary>
/// The glass look of this fork's menus and popups: live blur of whatever is behind, cut to any rounded shape, with a soft shadow.
///
/// Windows' acrylic (<see cref="Backdrop"/>) can only round a window's corners by 8 DIP and always fills the whole window, so cards that
/// float on their own, or rounder menus, could not have real blur. Here a second, click-through window sits directly under the popup and
/// draws one piece of blurred glass per <see cref="FrameworkElement"/> that has <see cref="RadiusProperty"/> set. The popup itself is an
/// ordinary transparent window; WPF only paints what stands on the glass.
///
/// The glass itself is <see cref="LiquidLens"/>, which bends what is behind it at the edges; where that is not possible it is plain blur.
///
/// When blur is not available (turned off, or an older Windows) nothing is drawn here, and "Brush.LiquidFill" and "Brush.LiquidRim" (otherwise invisible) are a nearly solid surface.
/// </summary>
public static class LiquidGlass
{
    /// <summary>Corner radius (DIPs) of the glass behind an element. Setting it is all an element needs to become glass.</summary>
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius", typeof(double), typeof(LiquidGlass), new PropertyMetadata(0.0, OnRadiusChanged));
    public static void SetRadius(DependencyObject o, double value) => o.SetValue(RadiusProperty, value);
    public static double GetRadius(DependencyObject o) => (double)o.GetValue(RadiusProperty);

    /// <summary>0: clear, for large controls. 1 (the default): what is behind can't be read, for lists of text.</summary>
    public static readonly DependencyProperty FrostProperty = DependencyProperty.RegisterAttached(
        "Frost", typeof(double), typeof(LiquidGlass), new PropertyMetadata(1.0));
    public static void SetFrost(DependencyObject o, double value) => o.SetValue(FrostProperty, value);
    public static double GetFrost(DependencyObject o) => (double)o.GetValue(FrostProperty);

    private static bool _failed;

    /// <summary>True when the glass can be shown: the user and Windows allow blur, and this Windows can draw it.</summary>
    public static bool Available => !_failed && Environment.OSVersion.Version.Build >= 22000 && Backdrop.BlurAvailable;

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el || (double)e.OldValue > 0) return;
        el.Loaded += (_, _) => Register(el);
        el.Unloaded += (_, _) => Unregister(el);
        if (el.IsLoaded) Register(el);
    }

    private static readonly Dictionary<IntPtr, Surface> Surfaces = new();

    private static void Register(FrameworkElement el)
    {
        if (!Available || PresentationSource.FromVisual(el) is not HwndSource src || src.Handle == IntPtr.Zero) return;
        // Only see-through (layered) windows: in a window with its own acrylic the glass behind it would never be seen.
        if (!src.UsesPerPixelOpacity) return;
        try
        {
            if (!Surfaces.TryGetValue(src.Handle, out var s)) Surfaces[src.Handle] = s = new Surface(src, () => Surfaces.Remove(src.Handle));
            s.Add(el);
        }
        catch (Exception ex)
        {
            // Composition is not usable here: fall back to the painted surfaces for good, rather than menus with nothing behind them.
            System.Diagnostics.Debug.WriteLine("LiquidGlass: " + ex);
            _failed = true;
            ThemeManager.Apply();
        }
    }

    private static void Unregister(FrameworkElement el)
    {
        foreach (var s in Surfaces.Values.ToList()) s.Remove(el);
    }

    /// <summary>
    /// For glass that stays on screen, such as the Dock: follows what WPF's layout does not report (a moving transform, its place in the
    /// stacking order), and starts again after Explorer or the graphics driver restarted. Costs next to nothing when all is well.
    /// </summary>
    public static void Refresh(IntPtr window) { if (Surfaces.TryGetValue(window, out var s)) s.Refresh(); }

    /// <summary>The window with the glass under this one, or zero while it shows none.</summary>
    public static IntPtr WindowUnder(IntPtr window) => Surfaces.TryGetValue(window, out var s) ? s.VisibleWindow : IntPtr.Zero;

    static LiquidGlass() => ThemeManager.ThemeChanged += () => { foreach (var s in Surfaces.Values.ToList()) s.Recolour(); };

    // ---------------------------------------------------------------- composition
    private static object _queue;
    private static Compositor _compositor;

    private static Compositor Compositor
    {
        get
        {
            if (_compositor != null) return _compositor;
            if (DispatcherQueue.GetForCurrentThread() == null)
            {
                var o = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2 /* current */, ApartmentType = 0 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(o, out IntPtr q));
                _queue = MarshalInspectable<DispatcherQueueController>.FromAbi(q);   // kept for as long as PearUI runs
            }
            return _compositor = LiquidLens.CreateCompositor() ?? new Compositor();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

    private static unsafe DesktopWindowTarget CreateTarget(Compositor c, IntPtr hwnd)
    {
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");   // ICompositorDesktopInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((IWinRTObject)c).NativeObject.ThisPtr, in iid, out IntPtr interop));
        try
        {
            IntPtr result;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(void***)interop)[3];   // CreateDesktopWindowTarget
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 0, &result));
            try { return DesktopWindowTarget.FromAbi(result); }
            finally { Marshal.Release(result); }
        }
        finally { Marshal.Release(interop); }
    }

    // ---------------------------------------------------------------- the window under a popup
    private const int ShadowRoom = 48;   // DIPs around the popup for the shadow

    private delegate IntPtr WindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    private static readonly WindowProc Proc = (h, m, w, l) => DefWindowProcW(h, m, w, l);
    private static bool _classReady;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int Size; public uint Style; public IntPtr Proc; public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background; public string Menu, ClassName; public IntPtr SmallIcon;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);

    private sealed class Piece
    {
        public FrameworkElement Element;
        public SpriteVisual Tint;   // on the plain blur
        public SpriteVisual Blur;   // plain blur: what is there before the first picture, and all there is where LiquidLens can't work
        public CompositionRoundedRectangleGeometry Clip;
        public LiquidLens.Card Card;
        public bool Visible;
        public Rect Last;
        public double LastRadius;
    }

    private sealed class Surface
    {
        private readonly HwndSource _src;
        private readonly Action _gone;
        private readonly IntPtr _hwnd;
        private readonly DesktopWindowTarget _target;
        private readonly ContainerVisual _root, _blurs;
        private readonly List<Piece> _pieces = new();
        private readonly LiquidLens.Glass _lens;
        private Window _window;
        private bool _shown, _disposed;

        public Surface(HwndSource src, Action gone)
        {
            _src = src;
            _gone = gone;
            var c = Compositor;
            if (!_classReady)
            {
                var wc = new WNDCLASSEX { Size = Marshal.SizeOf<WNDCLASSEX>(), Proc = Marshal.GetFunctionPointerForDelegate(Proc), Instance = GetModuleHandleW(null), ClassName = "PearUIGlass" };
                if (RegisterClassExW(ref wc) == 0) throw new Win32Exception();
                _classReady = true;
            }
            // NOREDIRECTIONBITMAP | NOACTIVATE | LAYERED | TOOLWINDOW | TRANSPARENT | TOPMOST: nothing but composition, and clicks go through.
            _hwnd = CreateWindowExW(0x00200000 | 0x08000000 | 0x00080000 | 0x00000080 | 0x00000020 | 0x00000008, "PearUIGlass", "PearUI Glass",
                0x80000000 /* WS_POPUP */, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new Win32Exception();
            SetLayeredWindowAttributes(_hwnd, 0, 255, 2);
            int on = 1;
            Win32.DwmSetWindowAttribute(_hwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, ref on, sizeof(int));

            _target = CreateTarget(c, _hwnd);
            _root = c.CreateContainerVisual();
            _blurs = c.CreateContainerVisual();
            _root.Children.InsertAtBottom(_blurs);
            _lens = LiquidLens.Glass.TryCreate(c);
            if (_lens != null) _root.Children.InsertAtTop(_lens.Root);

            // To Windows a menu or tooltip is part of the window it was opened from, so glass over that window showed the menu's own text in it.
            // Popups are topmost and WPF closes them itself: they can do without an owner.
            if (_src.RootVisual is not Window) Win32.SetWindowLongPtr(_src.Handle, -8 /* GWLP_HWNDPARENT */, IntPtr.Zero);

            _src.AddHook(Hook);
            if (_src.RootVisual is UIElement content) content.LayoutUpdated += OnLayout;
            _src.Disposed += OnDisposed;
            if (_src.RootVisual is Window w)
            {
                _window = w;
                DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(Window)).AddValueChanged(w, OnOpacity);
                OnOpacity(null, null);
            }
        }

        private void OnOpacity(object sender, EventArgs e) => _root.Opacity = (float)Math.Clamp(_window.Opacity, 0, 1);

        public void Add(FrameworkElement el)
        {
            if (_pieces.Any(p => p.Element == el)) return;
            var c = Compositor;
            var p = new Piece { Element = el, Blur = c.CreateSpriteVisual(), Clip = c.CreateRoundedRectangleGeometry() };
            p.Blur.Brush = c.CreateHostBackdropBrush();
            p.Blur.Clip = c.CreateGeometricClip(p.Clip);
            // The lens tints by itself, as far as it is needed; plain blur gets a fixed tint.
            p.Tint = c.CreateSpriteVisual();
            p.Tint.Brush = c.CreateColorBrush(PlainTint);
            p.Blur.Children.InsertAtTop(p.Tint);
            _blurs.Children.InsertAtTop(p.Blur);
            _pieces.Add(p);
            Update();
        }

        public void Remove(FrameworkElement el)
        {
            var p = _pieces.FirstOrDefault(x => x.Element == el);
            if (p == null) return;
            _pieces.Remove(p);
            _blurs.Children.Remove(p.Blur);
            p.Blur.Dispose();
            if (_pieces.Count > 0) LayoutLens();
            if (_pieces.Count == 0) Follow();
        }

        private static Windows.UI.Color PlainTint => ThemeManager.IsDark ? Windows.UI.Color.FromArgb(0x90, 0x1C, 0x1C, 0x22) : Windows.UI.Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF);

        public void Recolour()
        {
            foreach (var p in _pieces) ((CompositionColorBrush)p.Tint.Brush).Color = PlainTint;
            LayoutLens();
        }

        public IntPtr VisibleWindow => _shown ? _hwnd : IntPtr.Zero;

        public void Refresh()
        {
            if (_lens != null) _lens.StaysOpen = true;
            Update();
            if (_shown) ShowSource();
        }

        private void OnLayout(object sender, EventArgs e) { if (_shown || Win32.IsWindowVisible(_src.Handle)) Update(); }

        private void Update()
        {
            if (_disposed || _src.RootVisual is not System.Windows.Media.Visual root) return;
            double s = _src.CompositionTarget?.TransformToDevice.M11 ?? 1;
            bool changed = false;
            foreach (var p in _pieces)
            {
                var el = p.Element;
                Rect r = Rect.Empty;
                if (el.IsVisible && el.ActualWidth > 1 && el.ActualHeight > 1 && root.IsAncestorOf(el))
                    r = el.TransformToAncestor(root).TransformBounds(new Rect(el.RenderSize));
                double radius = Math.Min(GetRadius(el), r.IsEmpty ? 0 : Math.Min(r.Width, r.Height) / 2);
                if (r == p.Last && radius == p.LastRadius) continue;
                p.Last = r;
                p.LastRadius = radius;
                p.Blur.IsVisible = p.Visible = !r.IsEmpty;
                changed = true;
                if (r.IsEmpty) continue;

                // On whole pixels, and half a pixel inside the painted rim, so no fringe shows outside it.
                float room = (int)(ShadowRoom * s), inset = 0.5f;
                var from = new Vector2(MathF.Round((float)(r.X * s)), MathF.Round((float)(r.Y * s)));
                var to = new Vector2(MathF.Round((float)(r.Right * s)), MathF.Round((float)(r.Bottom * s)));
                var size = to - from - new Vector2(2 * inset);
                var at = from + new Vector2(room + inset);
                float corner = Math.Max((float)(radius * s) - inset, 0);
                p.Blur.Offset = new Vector3(at, 0);
                p.Blur.Size = p.Tint.Size = p.Clip.Size = size;
                p.Clip.CornerRadius = new Vector2(corner);
                p.Card = new LiquidLens.Card { X = at.X + size.X / 2, Y = at.Y + size.Y / 2, HalfWidth = size.X / 2, HalfHeight = size.Y / 2, Radius = corner, Frost = (float)GetFrost(el) };
            }
            Follow();
            if (changed) LayoutLens();
        }

        private void LayoutLens()
        {
            if (_lens == null || !_shown) return;
            _lens.Layout(_pieces.Where(p => p.Visible).Select(p => p.Card).ToArray(), (float)(_src.CompositionTarget?.TransformToDevice.M11 ?? 1), ThemeManager.IsDark);
        }

        private bool _following;

        /// <summary>Directly under the popup, as large as it plus the room for the shadow, and visible only while it is.</summary>
        private void Follow()
        {
            if (_disposed || _following) return;
            _following = true;
            try
            {
                bool show = _pieces.Any(p => p.Visible) && Win32.IsWindowVisible(_src.Handle);
                if (!show)
                {
                    if (_shown) Win32.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0080 | Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                    if (_shown) { _lens?.Hide(); _target.Root = null; _shown = false; RefreshSources(); }   // a hidden popup costs nothing
                    return;
                }
                if (!Win32.GetWindowRect(_src.Handle, out var r)) return;
                int room = (int)(ShadowRoom * (_src.CompositionTarget?.TransformToDevice.M11 ?? 1));
                uint flags = Win32.SWP_NOACTIVATE | (_shown ? 0u : 0x0040u /* SWP_SHOWWINDOW */);
                bool below = Win32.GetWindow(_src.Handle, 2 /* GW_HWNDNEXT */) == _hwnd;
                if (_shown && below && _placed.Left == r.Left && _placed.Top == r.Top && _placed.Right == r.Right && _placed.Bottom == r.Bottom) return;
                Win32.SetWindowPos(_hwnd, _src.Handle, r.Left - room, r.Top - room, r.Width + 2 * room, r.Height + 2 * room, flags);
                bool sameSize = _shown && _placed.Width == r.Width && _placed.Height == r.Height;
                _placed = r;
                if (!_shown) _target.Root = _root;
                _shown = true;
                RefreshSources();   // also when only moved: it may have come over, or left, other glass
                if (!sameSize) LayoutLens();   // the pieces have their place in the window, so a move changes nothing
            }
            finally { _following = false; }
        }

        private Win32.RECT _placed;

        /// <summary>
        /// Glass never shows itself, nor other glass that touches it: the two would show each other for ever. Only what touches counts, so
        /// that the Dock does not need a new picture each time a menu opens somewhere else.
        /// </summary>
        private static void RefreshSources() { foreach (var s in Surfaces.Values.ToList()) s.ShowSource(); }

        private void ShowSource()
        {
            if (_lens == null || !_shown) return;
            var without = new List<IntPtr>();
            int room = (int)(ShadowRoom * (_src.CompositionTarget?.TransformToDevice.M11 ?? 1));
            foreach (var s in Surfaces.Values)
                if (s._shown && s._placed.Left < _placed.Right + 2 * room && s._placed.Right > _placed.Left - 2 * room &&
                    s._placed.Top < _placed.Bottom + 2 * room && s._placed.Bottom > _placed.Top - 2 * room) { without.Add(s._hwnd); without.Add(s._src.Handle); }
            if (!without.Contains(_hwnd)) { without.Add(_hwnd); without.Add(_src.Handle); }
            without.AddRange(Core.ScreenBrightness.DimWindows);
            _lens.Show(new Win32.RECT { Left = _placed.Left - room, Top = _placed.Top - room, Right = _placed.Right + room, Bottom = _placed.Bottom + room }, without);
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0047 /* WM_WINDOWPOSCHANGED */) Follow();
            else if (msg == 0x0002 /* WM_DESTROY */) OnDisposed(null, null);
            return IntPtr.Zero;
        }

        private void OnDisposed(object sender, EventArgs e)
        {
            if (_disposed) return;
            _disposed = true;
            if (_src.RootVisual is UIElement root) root.LayoutUpdated -= OnLayout;
            if (_window != null) DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(Window)).RemoveValueChanged(_window, OnOpacity);
            _shown = false;
            _gone();
            RefreshSources();
            _lens?.Dispose();
            _target.Dispose();
            DestroyWindow(_hwnd);
        }
    }
}
