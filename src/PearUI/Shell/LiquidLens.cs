using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PearUI.Native;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.UI.Composition;
using WinRT;

namespace PearUI.Shell;

/// <summary>
/// What makes <see cref="LiquidGlass"/> look like glass and not like frosted plastic: the light bends at the edge (Apple calls it lensing).
///
/// Windows' blur brushes can only show what is straight behind them. Here DWM makes a live picture of the windows under the popup, and
/// Windows.Graphics.Capture turns that into textures at the full refresh rate. PearGlass64.dll (native/PearGlass) draws the glass from them
/// in one shader pass. It all stays on the GPU, nothing is drawn while nothing changes, and screenshots still show the menus.
///
/// The DWM functions are not documented (VLC uses them too). If one is missing or fails, LiquidGlass uses plain blur instead.
/// </summary>
internal static unsafe class LiquidLens
{
    private static bool _broken;          // this Windows can't do it
    private static int _failures;         // of making a glass, which can also go wrong once: while a display or the graphics driver changes
    private static long _restUntil;
    private static IntPtr _device, _sourceWindow;
    private static IDirect3DDevice _drawDevice;

    /// <summary>A compositor that DWM's live pictures can be used with; null when this Windows has none.</summary>
    public static Compositor CreateCompositor()
    {
        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, raw = IntPtr.Zero;
        try
        {
            const string cls = "Windows.UI.Composition.Compositor";
            Check(WindowsCreateString(cls, cls.Length, out name));
            var iidFactory = new Guid("22118ADF-23F1-4801-BCFA-66CBF48CC51B");   // IInteropCompositorFactoryPartner
            Check(RoGetActivationFactory(name, in iidFactory, out factory));
            var iid = new Guid("B403CA50-7F8C-4E83-985F-CC45060036D8");         // ICompositor
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(void***)factory)[6])(factory, IntPtr.Zero, IntPtr.Zero, &iid, &raw));
            var iidDevice = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");   // IDCompositionDesktopDevice
            Check(Marshal.QueryInterface(raw, in iidDevice, out _device));
            CreateSourceWindow();
            return Compositor.FromAbi(raw);
        }
        catch (Exception ex)
        {
            Note(ex);
            _broken = true;
            return null;
        }
        finally
        {
            if (raw != IntPtr.Zero) Marshal.Release(raw);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    /// <summary>DWM only draws the picture for a window that is itself kept out of live previews. That would break the popups' own previews,
    /// so it is an invisible helper window.</summary>
    private static void CreateSourceWindow()
    {
        _sourceWindow = CreateWindowExW(0x08000080 /* TOOLWINDOW | NOACTIVATE */, "STATIC", "PearUI Glass Source", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_sourceWindow == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        int on = 1;
        Win32.DwmSetWindowAttribute(_sourceWindow, 13 /* DWMWA_CLOAK */, ref on, sizeof(int));
        var data = new CompositionAttribute { Attribute = 13 /* WCA_EXCLUDED_FROM_LIVEPREVIEW */, Data = (IntPtr)(&on), Size = sizeof(int) };
        SetWindowCompositionAttribute(_sourceWindow, ref data);
        ShowWindow(_sourceWindow, 4);
    }

    private static void Note(Exception ex, [CallerMemberName] string member = "", [CallerLineNumber] int line = 0) => PearUI.Core.ErrorLog.Note(ex, member: member, line: line);

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    /// <summary>Gets the slow part over with (graphics device, shaders), so the first menu opens as fast as the others. Any thread.</summary>
    public static void Warm()
    {
        try { if (PearGlassDevice(out IntPtr d) >= 0) Marshal.Release(d); }
        catch (Exception ex) { Note(ex); }
    }

    /// <summary>One rounded piece of glass, px from the top left of the window. The same layout as in PearGlass.cpp.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Card { public float X, Y, HalfWidth, HalfHeight, Radius, Frost; private float _a, _b; }

    // ---------------------------------------------------------------- the glass of one popup
    /// <summary>The live picture of everything under one popup, and the glass drawn from it.</summary>
    internal sealed class Glass : IDisposable
    {
        private readonly Compositor _compositor;
        private readonly ContainerVisual _holder, _desktopHolder, _wallpaperHolder;
        private readonly SpriteVisual _sprite;
        private readonly object _drawing = new();
        private Visual _picture, _wallpaper;
        private IntPtr _visual, _thumbnail, _wallpaperVisual, _wallpaperThumbnail;
        private Win32.RECT _desktop;
        private List<IntPtr> _without;
        private IntPtr _native;
        private GraphicsCaptureSession _session;
        private Direct3D11CaptureFramePool _frames;
        private int _width, _height;

        /// <summary>Goes into the popup's glass window. Empty until the first picture has arrived, a frame or two after <see cref="Show"/>.</summary>
        public ContainerVisual Root { get; }

        private Glass(Compositor c)
        {
            _compositor = c;
            Root = c.CreateContainerVisual();
            _sprite = c.CreateSpriteVisual();
            Root.Children.InsertAtTop(_sprite);

            // The picture has to be in the window to stay live, but it is never seen there: only the glass made from it is.
            _holder = c.CreateContainerVisual();
            _holder.Offset = new Vector3(30000, 0, 0);
            _holder.Clip = c.CreateInsetClip();
            _desktopHolder = c.CreateContainerVisual();
            _wallpaperHolder = c.CreateContainerVisual();
            _desktopHolder.Children.InsertAtBottom(_wallpaperHolder);
            _holder.Children.InsertAtTop(_desktopHolder);
            Root.Children.InsertAtBottom(_holder);

            OpenDevice();
            ShowDesktop(new List<IntPtr>());   // fails here, and not later, when this Windows can't do it
        }

        private static IntPtr _drawDevicePointer;

        /// <summary>The graphics device to draw with: a new one after the driver restarted. (The old one is kept until then, so the pointer is never reused.)</summary>
        private static void OpenDevice()
        {
            Check(PearGlassDevice(out IntPtr device));
            try
            {
                if (_drawDevice != null && _drawDevicePointer == device) return;
                Check(CreateDirect3D11DeviceFromDXGIDevice(device, out IntPtr d));
                _drawDevice = MarshalInterface<IDirect3DDevice>.FromAbi(d);
                Marshal.Release(d);
                _drawDevicePointer = device;
            }
            finally { Marshal.Release(device); }
        }

        private IntPtr _madeWith, _shell;

        public static Glass TryCreate(Compositor c)
        {
            if (_broken || _failures >= 3 || Environment.TickCount64 < _restUntil || _device == IntPtr.Zero || !GraphicsCaptureSession.IsSupported()) return null;
            try { var glass = new Glass(c); _failures = 0; return glass; }
            catch (Exception ex)
            {
                Note(ex);
                _failures++;
                _restUntil = Environment.TickCount64 + 60_000;
                return null;
            }
        }

        /// <summary>Show this part of the screen (px), without the glass itself and the popups on it.</summary>
        public void Show(Win32.RECT area, List<IntPtr> without)
        {
            try
            {
                // Asking for the device waits for whatever is being drawn with it, so not at every step of something that moves.
                if (_session == null || Environment.TickCount64 - _deviceChecked > 2000) { OpenDevice(); _deviceChecked = Environment.TickCount64; }
                if (_native != IntPtr.Zero && _madeWith != _drawDevicePointer)
                {
                    Hide();
                    lock (_drawing) { PearGlassDestroy(_native); _native = IntPtr.Zero; }
                }
                var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
                if (_without == null || _shell != GetShellWindow() || !_without.SequenceEqual(without) || screen.Left != _desktop.Left || screen.Top != _desktop.Top || screen.Right != _desktop.Right || screen.Bottom != _desktop.Bottom)
                    ShowDesktop(without);
                _desktopHolder.Offset = new Vector3(_desktop.Left - area.Left, _desktop.Top - area.Top, 0);

                int w = Math.Max(area.Width, 1), h = Math.Max(area.Height, 1);
                bool resized = w != _width || h != _height;
                (_width, _height) = (w, h);
                if (resized) _holder.Size = _sprite.Size = new Vector2(w, h);
                if (_native == IntPtr.Zero)
                {
                    Check(PearGlassCreate((uint)w, (uint)h, out IntPtr native, out IntPtr chain));
                    _native = native;
                    _madeWith = _drawDevicePointer;
                    try { _sprite.Brush = ChainBrush(chain); }
                    finally { Marshal.Release(chain); }
                }
                if (_session == null) Start();
                else if (resized) _frames.Recreate(_drawDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, new Windows.Graphics.SizeInt32 { Width = w, Height = h });
            }
            catch (Exception ex)
            {
                Note(ex);   // the plain blur under it stays
                Hide();
            }
        }

        private long _deviceChecked;

        private sealed record Pieces(Card[] Cards, int Width, int Height, float Scale, bool Dark);
        private Pieces _next;   // not drawn yet

        /// <summary>
        /// Drawn on another thread: while something else keeps the graphics card busy, drawing waits for it, and the popup would stand still
        /// for as long. When layouts come faster than they can be drawn, only the newest is.
        /// </summary>
        public void Layout(Card[] cards, float scale, bool dark)
        {
            if (_native == IntPtr.Zero || _width == 0) return;
            if (Interlocked.Exchange(ref _next, new Pieces(cards, _width, _height, scale, dark)) == null)
                ThreadPool.UnsafeQueueUserWorkItem(_ => DrawLayout(), null);
        }

        private void DrawLayout()
        {
            lock (_drawing)
            {
                if (Interlocked.Exchange(ref _next, null) is not { } p || _native == IntPtr.Zero) return;
                fixed (Card* c = p.Cards) PearGlassLayout(_native, (uint)p.Width, (uint)p.Height, p.Scale, p.Dark ? 0.22f : 0.15f, p.Dark ? 1 : 0, c, (uint)p.Cards.Length);
            }
        }

        private void Start()
        {
            var item = GraphicsCaptureItem.CreateFromVisual(_holder);
            _frames = Direct3D11CaptureFramePool.CreateFreeThreaded(_drawDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, new Windows.Graphics.SizeInt32 { Width = _width, Height = _height });
            _session = _frames.CreateCaptureSession(item);
            _pace = 0;
            Rest(false);
            _frames.FrameArrived += OnFrame;
            _session.StartCapture();
        }

        /// <summary>Glass that is always on screen: look less often while nothing behind it moves. A menu is open too briefly for that to matter.</summary>
        public bool StaysOpen;
        private bool _resting;
        private long _pace;
        private int _streak;
        private long _lastChange;

        // In units of 100 ns. Glass that stays open follows a video or scrolling text behind it at 30 pictures a second, which looks the same through frosted glass.
        private const long EveryRefresh = 10_000, Steady = 330_000, Resting = 1_500_000;

        /// <summary>Windows takes a picture at every refresh of the screen, also of a still one; resting, that is a few times a second.</summary>
        private void Rest(bool rest)
        {
            if (!rest) _lastChange = Environment.TickCount64;
            long pace = rest ? Resting : StaysOpen ? Steady : EveryRefresh;
            if (pace == _pace || _session == null) return;
            (_pace, _resting) = (pace, rest);
            // Without this it is 60 pictures a second at most (Windows 11 24H2 and later can do more).
            var iid = new Guid("67C0EA62-1F85-5061-925A-239BE0AC09CB");   // IGraphicsCaptureSession5
            if (Marshal.QueryInterface(((IWinRTObject)_session).NativeObject.ThisPtr, in iid, out IntPtr s) < 0) return;
            ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(void***)s)[7])(s, pace);   // put_MinUpdateInterval
            Marshal.Release(s);
        }

        /// <summary>Runs on a capture thread, so the glass keeps moving even while the popup's own thread is busy.</summary>
        private void OnFrame(Direct3D11CaptureFramePool pool, object args)
        {
            lock (_drawing)
            {
                if (pool != _frames || _native == IntPtr.Zero) return;
                try
                {
                    Direct3D11CaptureFrame frame = null;
                    while (pool.TryGetNextFrame() is { } next) { frame?.Dispose(); frame = next; }   // only the newest
                    if (frame == null) return;
                    using (frame)
                    using (var surface = frame.Surface)
                    {
                        var iid = new Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");        // IDirect3DDxgiInterfaceAccess
                        var iidTexture = new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"); // ID3D11Texture2D
                        if (Marshal.QueryInterface(((IWinRTObject)surface).NativeObject.ThisPtr, in iid, out IntPtr access) < 0) return;
                        IntPtr texture;
                        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3])(access, &iidTexture, &texture);
                        Marshal.Release(access);
                        if (hr < 0) return;
                        bool changed = PearGlassFrame(_native, texture) == 0;
                        _streak = changed ? _streak + 1 : 0;
                        if (changed && (!_resting || _streak > 1)) Rest(false);   // not for a single blink of a text cursor
                        else if (StaysOpen && Environment.TickCount64 - _lastChange > 400) Rest(true);
                        Marshal.Release(texture);
                    }
                }
                catch (Exception ex) { Note(ex); }   // closed meanwhile
            }
        }

        /// <summary>A hidden popup costs nothing.</summary>
        public void Hide()
        {
            GraphicsCaptureSession session;
            Direct3D11CaptureFramePool frames;
            lock (_drawing)
            {
                (session, frames, _session, _frames) = (_session, _frames, null, null);
                if (_native != IntPtr.Zero) PearGlassForget(_native);
            }
            if (frames != null) frames.FrameArrived -= OnFrame;
            session?.Dispose();
            frames?.Dispose();
        }

        private CompositionSurfaceBrush ChainBrush(IntPtr chain)
        {
            var iid = new Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330");   // ICompositorInterop
            Check(Marshal.QueryInterface(((IWinRTObject)_compositor).NativeObject.ThisPtr, in iid, out IntPtr interop));
            IntPtr surface;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(void***)interop)[4])(interop, chain, &surface);   // CreateCompositionSurfaceForSwapChain
            Marshal.Release(interop);
            Check(hr);
            var s = MarshalInterface<ICompositionSurface>.FromAbi(surface);
            Marshal.Release(surface);
            var b = _compositor.CreateSurfaceBrush(s);
            b.Stretch = CompositionStretch.None;
            b.HorizontalAlignmentRatio = b.VerticalAlignmentRatio = 0;
            return b;
        }

        /// <summary>A new picture of the whole desktop. DWM ignores later changes to one, so a popup that moves only looks at another part of it.</summary>
        private void ShowDesktop(List<IntPtr> without)
        {
            var screen = System.Windows.Forms.SystemInformation.VirtualScreen;
            var area = new Win32.RECT { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
            var size = new PixelSize { Width = screen.Width, Height = screen.Height };
            Check(DwmpCreateSharedMultiWindowVisual(_sourceWindow, _device, out IntPtr visual, out IntPtr thumbnail));
            IntPtr* list = stackalloc IntPtr[without.Count + 1];
            for (int i = 0; i < without.Count; i++) list[i] = without[i];
            list[without.Count] = _sourceWindow;
            Visual picture;
            try
            {
                Check(DwmpUpdateSharedMultiWindowVisual(thumbnail, null, 0, list, (uint)without.Count + 1, ref area, ref size, 1));
                var iid = new Guid("117E202D-A859-4C89-873B-C2AA566788E3");   // Windows.UI.Composition.IVisual
                Check(Marshal.QueryInterface(visual, in iid, out IntPtr v));
                picture = Visual.FromAbi(v);
                Marshal.Release(v);
            }
            catch
            {
                Free(null, visual, thumbnail, null, IntPtr.Zero, IntPtr.Zero);   // nobody else has them yet, and the next Show tries again
                throw;
            }

            Retire();
            _desktopHolder.Children.InsertAtTop(picture);
            _desktopHolder.Size = new Vector2(screen.Width, screen.Height);
            ShowWallpaper(area);
            (_picture, _visual, _thumbnail, _desktop, _without) = (picture, visual, thumbnail, area, without);
        }

        /// <summary>The picture has every window but not the desktop itself, so that goes underneath. Without it, glass over the wallpaper is black.</summary>
        private void ShowWallpaper(Win32.RECT area)
        {
            IntPtr shell = _shell = GetShellWindow();
            if (shell == IntPtr.Zero || !Win32.GetWindowRect(shell, out var r)) return;
            var p = new ThumbnailProperties
            {
                Flags = 0x1 | 0x2 | 0x4 | 0x8 | 0x10 | 0x4000000,   // destination, source, opacity, visible, client area, 3D
                Destination = new Win32.RECT { Right = r.Width, Bottom = r.Height }, Source = new Win32.RECT { Right = r.Width, Bottom = r.Height },
                Opacity = 255, Visible = 1,
            };
            if (DwmpCreateSharedThumbnailVisual(_sourceWindow, shell, 2, ref p, _device, out _wallpaperVisual, out _wallpaperThumbnail) < 0) return;
            var iid = new Guid("117E202D-A859-4C89-873B-C2AA566788E3");
            if (Marshal.QueryInterface(_wallpaperVisual, in iid, out IntPtr v) < 0) return;
            _wallpaper = Visual.FromAbi(v);
            Marshal.Release(v);
            // DWM owns the visual, so its place is set on a container of our own.
            _wallpaperHolder.Offset = new Vector3(r.Left - area.Left, r.Top - area.Top, 0);
            _wallpaperHolder.Size = new Vector2(r.Width, r.Height);
            _wallpaperHolder.Children.InsertAtTop(_wallpaper);
        }

        private readonly List<Action> _old = new();

        /// <summary>
        /// A new picture is empty until DWM has drawn it, which showed as a flicker each time glass opened over other glass (a tooltip on
        /// All Apps). So the old one stays underneath until then.
        /// </summary>
        private void Retire()
        {
            if (_picture == null) { Drop(); return; }
            var (picture, visual, thumbnail, wallpaper, wallpaperVisual, wallpaperThumbnail) = (_picture, _visual, _thumbnail, _wallpaper, _wallpaperVisual, _wallpaperThumbnail);
            _picture = _wallpaper = null;
            _visual = _thumbnail = _wallpaperVisual = _wallpaperThumbnail = IntPtr.Zero;
            void Release() => Free(picture, visual, thumbnail, wallpaper, wallpaperVisual, wallpaperThumbnail);
            _old.Add(Release);
            var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            later.Tick += (_, _) =>
            {
                later.Stop();
                if (_old.Remove(Release)) Release();
            };
            later.Start();
        }

        private void Drop()
        {
            foreach (var release in _old) release();
            _old.Clear();
            Free(_picture, _visual, _thumbnail, _wallpaper, _wallpaperVisual, _wallpaperThumbnail);
            _picture = _wallpaper = null;
            _visual = _thumbnail = _wallpaperVisual = _wallpaperThumbnail = IntPtr.Zero;
        }

        private void Free(Visual picture, IntPtr visual, IntPtr thumbnail, Visual wallpaper, IntPtr wallpaperVisual, IntPtr wallpaperThumbnail)
        {
            if (wallpaper != null) _wallpaperHolder.Children.Remove(wallpaper);
            if (wallpaperThumbnail != IntPtr.Zero) DwmUnregisterThumbnail(wallpaperThumbnail);
            if (wallpaperVisual != IntPtr.Zero) Marshal.Release(wallpaperVisual);
            if (picture != null) _desktopHolder.Children.Remove(picture);   // DWM owns it: it must not be disposed
            if (thumbnail != IntPtr.Zero) DwmUnregisterThumbnail(thumbnail);
            if (visual != IntPtr.Zero) Marshal.Release(visual);
        }

        public void Dispose()
        {
            Hide();
            Drop();
            lock (_drawing)
            {
                if (_native != IntPtr.Zero) PearGlassDestroy(_native);
                _native = IntPtr.Zero;
            }
            foreach (IDisposable d in new IDisposable[] { _sprite, _wallpaperHolder, _desktopHolder, _holder, Root }) d.Dispose();
        }
    }

    // ---------------------------------------------------------------- Windows
    [StructLayout(LayoutKind.Sequential)] private struct PixelSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct CompositionAttribute { public int Attribute; public IntPtr Data; public int Size; }

    private const string Dll = "PearGlass64.dll";
    [DllImport(Dll, ExactSpelling = true)] private static extern int PearGlassDevice(out IntPtr device);
    [DllImport(Dll, ExactSpelling = true)] private static extern int PearGlassCreate(uint width, uint height, out IntPtr glass, out IntPtr chain);
    [DllImport(Dll, ExactSpelling = true)] private static extern int PearGlassLayout(IntPtr glass, uint width, uint height, float scale, float shadow, float night, Card* cards, uint count);
    [DllImport(Dll, ExactSpelling = true)] private static extern int PearGlassFrame(IntPtr glass, IntPtr texture);
    [DllImport(Dll, ExactSpelling = true)] private static extern void PearGlassForget(IntPtr glass);
    [DllImport(Dll, ExactSpelling = true)] private static extern void PearGlassDestroy(IntPtr glass);
    [DllImport("d3d11.dll", ExactSpelling = true)] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int length, out IntPtr h);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr h);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);
    [DllImport("dwmapi.dll", EntryPoint = "#163")] private static extern int DwmpCreateSharedMultiWindowVisual(IntPtr window, IntPtr device, out IntPtr visual, out IntPtr thumbnail);
    [DllImport("dwmapi.dll", EntryPoint = "#164")]
    private static extern int DwmpUpdateSharedMultiWindowVisual(IntPtr thumbnail, IntPtr* with, uint withCount, IntPtr* without, uint withoutCount, ref Win32.RECT source, ref PixelSize size, uint flags);
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ThumbnailProperties { public uint Flags; public Win32.RECT Destination, Source; public byte Opacity; public int Visible, ClientAreaOnly; }
    [DllImport("dwmapi.dll", EntryPoint = "#147")]
    private static extern int DwmpCreateSharedThumbnailVisual(IntPtr window, IntPtr source, uint flags, ref ThumbnailProperties properties, IntPtr device, out IntPtr visual, out IntPtr thumbnail);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr h, ref CompositionAttribute data);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
}
