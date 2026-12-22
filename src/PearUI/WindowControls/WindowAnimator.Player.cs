using Bitmap = System.Drawing.Bitmap;
using Graphics = System.Drawing.Graphics;
using GdiRect = System.Drawing.Rectangle;
using ImageLockMode = System.Drawing.Imaging.ImageLockMode;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Image = System.Windows.Controls.Image;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.WindowControls;

/// <summary>Plays one animation.</summary>
public static partial class WindowAnimator
{
    private sealed class Player
    {
        private readonly IntPtr _hwnd;
        private readonly bool _minimize;
        private readonly Win32.RECT _frame;
        private readonly BitmapSource _picture;
        private readonly Action _done;
        private readonly bool _hasDock;
        private readonly System.Windows.Point _dock;
        private readonly Window _win = new()
        {
            // Not AllowsTransparency: a layered window copies every frame back from the GPU, far too slow for a big window. A glass-frame window is
            // just as see-through and stays on the GPU.
            WindowStyle = WindowStyle.None, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, ResizeMode = ResizeMode.NoResize, Focusable = false,
        };
        private readonly Canvas _canvas = new();
        private readonly System.Diagnostics.Stopwatch _clock = new();
        private MeshGeometry3D _mesh;
        private Viewport3D _viewport;
        private Image _image;
        private double _s = 1, _ox, _oy, _tx, _ty;
        private int _frames;

        private readonly bool _restore, _activate;
        private readonly IntPtr _anchor;   // the animation sits just below this window (the Dock); topmost when zero
        private Action _reveal;   // a window opening for the first time: how it comes into place (in place of restoring it)
        private volatile bool _revealed;
        private bool _restoreIssued, _shownSeen;
        private double _issuedAt, _shownAt;

        private readonly double _dockWidthPx;
        private double _tw = 44, _slow = 1;   // Dock icon width in DIPs; 4.3 while Shift is held (slow motion)

        public Player(IntPtr hwnd, bool minimize, Win32.RECT frame, BitmapSource picture, bool hasDock, System.Windows.Point dock, Action done,
                      bool restore = false, bool activate = false, IntPtr anchor = default, double dockWidthPx = 0, Action reveal = null)
        {
            _reveal = reveal;
            _dockWidthPx = dockWidthPx;
            _anchor = anchor;
            _restore = restore; _activate = activate;
            _hwnd = hwnd; _minimize = minimize || restore; _frame = frame; _picture = picture; _hasDock = hasDock; _dock = dock; _done = done;
        }

        public void Start()
        {
            _s = Win32.GetScaleForMonitorRect(_frame);
            var rect = _frame;
            double fw = _frame.Width / _s, fh = _frame.Height / _s;

            // A minimised window goes to its Dock icon, otherwise the bottom centre of the screen.
            double tx = (_frame.Left + _frame.Right) / 2.0, ty;
            if (_minimize)
            {
                if (_hasDock) { tx = _dock.X; ty = _dock.Y; }
                else { var mon = Win32.GetMonitorInfoFor(_hwnd).rcMonitor; ty = mon.Bottom - 24 * _s; }
                // The overlay covers the window and the target.
                rect = new Win32.RECT(Math.Min(rect.Left, (int)tx - 40), Math.Min(rect.Top, (int)ty - 40),
                                      Math.Max(rect.Right, (int)tx + 40), Math.Max(rect.Bottom, (int)ty + 40));
            }
            else ty = 0;

            _ox = (_frame.Left - rect.Left) / _s;
            _oy = (_frame.Top - rect.Top) / _s;
            _tx = (tx - rect.Left) / _s;
            _ty = (ty - rect.Top) / _s;
            _tw = (_hasDock && _dockWidthPx > 0 ? _dockWidthPx : 44 * _s) / _s;
            if ((GetAsyncKeyState(0x10 /*VK_SHIFT*/) & 0x8000) != 0) _slow = 1750.0 / 410.0;

            _win.Width = rect.Width / _s;
            _win.Height = rect.Height / _s;
            _win.Content = _canvas;
            BuildContent(fw, fh);

            System.Windows.Shell.WindowChrome.SetWindowChrome(_win, new System.Windows.Shell.WindowChrome
            {
                GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
            });
            var handle = new System.Windows.Interop.WindowInteropHelper(_win).EnsureHandle();
            Win32.AddExStyle(handle, 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/);
            var source = System.Windows.Interop.HwndSource.FromHwnd(handle);
            if (source?.CompositionTarget != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new Win32.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Win32.DwmExtendFrameIntoClientArea(handle, ref margins);
            Backdrop.EnableClear(handle);                    // see-through, nothing blurred
            Backdrop.SetCorners(handle, false, null);        // no corners, no border
            // Clicks go through: the window answers the hit test as transparent.
            source?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x0084 /*WM_NCHITTEST*/) { handled = true; return new IntPtr(-1) /*HTTRANSPARENT*/; }
                return IntPtr.Zero;
            });
            Win32.SetWindowPos(handle, _anchor != IntPtr.Zero ? _anchor : Win32.HWND_TOPMOST, rect.Left, rect.Top, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            _win.Show();
            Win32.SetWindowPos(handle, _anchor != IntPtr.Zero ? _anchor : Win32.HWND_TOPMOST, rect.Left, rect.Top, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);

            CompositionTarget.Rendering += OnFrame;
        }

        private void BuildContent(double fw, double fh)
        {
            if (!_minimize)
            {
                _image = new Image
                {
                    Source = _picture, Width = fw, Height = fh, Stretch = Stretch.Fill,
                    RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1, 1),
                    Clip = new RectangleGeometry(new Rect(0, 0, fw, fh), 8, 8),   // Windows 11 corners
                };
                Canvas.SetLeft(_image, _ox);
                Canvas.SetTop(_image, _oy);
                _canvas.Children.Add(_image);
                return;
            }

            // One textured mesh: its edges are straight between rows, so the funnel is smooth.
            double w = _win.Width, h = _win.Height;
            _mesh = new MeshGeometry3D();
            for (int j = 0; j <= Rows; j++)
            {
                double v = (double)j / Rows;
                _mesh.TextureCoordinates.Add(new System.Windows.Point(0, v));
                _mesh.TextureCoordinates.Add(new System.Windows.Point(1, v));
            }
            for (int i = 0; i < Rows; i++)
            {
                int a = 2 * i, b = a + 1, c = a + 2, d = a + 3;   // top-left, top-right, bottom-left, bottom-right
                _mesh.TriangleIndices.Add(a); _mesh.TriangleIndices.Add(c); _mesh.TriangleIndices.Add(d);
                _mesh.TriangleIndices.Add(a); _mesh.TriangleIndices.Add(d); _mesh.TriangleIndices.Add(b);
            }
            var brush = new ImageBrush(_picture) { Stretch = Stretch.Fill };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);    // with a white ambient light: the picture as it is, alpha included
            var model = new GeometryModel3D(_mesh, material) { BackMaterial = material };
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Colors.White));
            group.Children.Add(model);
            _viewport = new Viewport3D
            {
                Width = w, Height = h, ClipToBounds = true, IsHitTestVisible = false,
                // World x/y are the overlay's DIP coordinates (y up); the camera looks straight at it.
                Camera = new OrthographicCamera(new Point3D(w / 2, -h / 2, 10), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), w),
            };
            _viewport.Children.Add(new ModelVisual3D { Content = group });
            _canvas.Children.Add(_viewport);
            // This is the first frame on the screen. Opening starts inside the Dock icon: at 0 the window would flash where it ends up.
            // (Not quite at 1, which is invisible: the picture then only reaches the graphics card at the second frame, and that one stalls.)
            Layout(_restore ? 0.99 : 0);
        }

        private void OnFrame(object sender, EventArgs e)
        {
            try { Step(); }
            catch (Exception ex)
            {
                // Nothing else catches errors on this thread: it would end PearUI. The window itself must still come back.
                Log(ex);
                if (_restore && !_restoreIssued)
                {
                    if (_reveal != null) _reveal(); else Win32.ShowWindowAsync(_hwnd, Win32.SW_RESTORE);
                }
                Finish();
            }
        }

        private void Step()
        {
            // The first frame has drawn the picture over the window: only now do the real thing, so nothing flashes.
            if (_frames++ == 0)
            {
                _clock.Start();
                if (!_restore) DoAction();
                return;
            }

            if (_restore) { OnRestoreFrame(); return; }

            double ms = _minimize ? MinimizeMs * _slow : CloseMs;
            double t = Math.Min(_clock.Elapsed.TotalMilliseconds / ms, 1);
            if (_minimize) Layout(t); else Fade(t);

            if (t >= 1) Finish();
        }

        /// <summary>The genie backwards: the funnel opens out of the Dock icon, then the real window comes back under the full picture.</summary>
        private void OnRestoreFrame()
        {
            double el = _clock.Elapsed.TotalMilliseconds;
            if (!_restoreIssued)
            {
                double t = Math.Min(el / (RestoreMs * _slow), 1);
                Layout(1 - EaseOutCubic(t));   // opens fast, settles gently
                if (t >= 1)
                {
                    _restoreIssued = true;
                    _issuedAt = el;
                    if (_reveal != null) { _reveal(); _revealed = true; }
                    else
                    {
                        try
                        {
                            int on = 1;
                            Win32.DwmSetWindowAttribute(_hwnd, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, sizeof(int));
                        }
                        catch (Exception quiet) { ErrorLog.Note(quiet); }
                        Win32.ShowWindowAsync(_hwnd, Win32.SW_RESTORE);
                    }
                }
                return;
            }

            // The picture stays until the window is back and has painted, or a second has gone by.
            if (!_shownSeen && (_reveal != null ? _revealed : !Win32.IsIconic(_hwnd)))
            {
                _shownSeen = true;
                _shownAt = el;
                if (_activate && _reveal == null) Win32.ActivateWindow(_hwnd);
            }
            if ((_shownSeen && el - _shownAt > 120) || el - _issuedAt > 800) Finish();
        }

        private void Fade(double t)
        {
            double e = t * t;                       // ease in
            double k = 1 - 0.07 * e;
            var st = (ScaleTransform)_image.RenderTransform;
            st.ScaleX = st.ScaleY = k;
            _image.Opacity = 1 - e;
        }

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;
        private static double Clamp01(double t) => Math.Clamp(t, 0, 1);
        private static double EaseInCubic(double t) { t = Clamp01(t); return t * t * t; }
        private static double EaseOutCubic(double t) { t = Clamp01(t); return 1 - Math.Pow(1 - t, 3); }
        private static double EaseInOutCubic(double t) { t = Clamp01(t); return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; }

        /// <summary>
        /// The genie. p: 0 = the window as it is, 1 = swallowed by the Dock icon. The bottom edge reaches the icon first and the top follows;
        /// each row narrows towards the icon's width along a cosine of its height, ending in a thin neck.
        /// </summary>
        private void Layout(double p)
        {
            double fw = _frame.Width / _s, fh = _frame.Height / _s;
            double x0 = _ox, x1 = _ox + fw, y0 = _oy, y1 = _oy + fh;

            double tBottom = EaseInOutCubic(p / 0.62);
            double tTop = EaseInCubic((p - 0.26) / 0.74);
            double curTop = Lerp(y0, _ty, tTop);
            double curBottom = Lerp(y1, _ty, tBottom);
            double pinch = EaseOutCubic(p / 0.38);
            double span = Math.Max(_ty - y0, 80);

            var pts = new Point3DCollection(2 * (Rows + 1));
            double prevY = double.NegativeInfinity;
            for (int j = 0; j <= Rows; j++)
            {
                double v = (double)j / Rows;                       // 0 = top of the picture, 1 = bottom
                double sy = Lerp(curTop, curBottom, v);
                sy = Math.Max(sy, prevY + 0.01);                   // rows never cross, even if the Dock is above the window's bottom
                prevY = sy;
                double h = Clamp01((sy - y0) / span);              // how far down towards the icon this row is
                double narrow = (0.5 - 0.5 * Math.Cos(Math.PI * h)) * pinch;
                double left = Lerp(x0, _tx - _tw / 2, narrow);
                double right = Lerp(x1, _tx + _tw / 2, narrow);
                pts.Add(new Point3D(left, -sy, 0));
                pts.Add(new Point3D(right, -sy, 0));
            }
            _mesh.Positions = pts;
            _viewport.Opacity = p > 0.88 ? Clamp01((1 - p) / 0.12) : 1;
        }

        private bool _hiddenFirst;

        private void DoAction()
        {
            try
            {
                // Windows' own close/minimise animation would play under ours: switch it off for this window for a moment.
                int on = 1;
                Win32.DwmSetWindowAttribute(_hwnd, 3 /*DWMWA_TRANSITIONS_FORCEDISABLED*/, ref on, sizeof(int));
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            // A Windows app (Calculator, Settings: ApplicationFrameWindow) hides with a ghost of the window that fades out above everything,
            // ours included. The ghost has the app's own minimise, maximise and close buttons and none of ours, so they showed for a moment.
            // Hiding the window first, with Windows' animation switched off, leaves no ghost; then the close goes to it as usual.
            if (!_minimize && IsAppFrame(_hwnd))
            {
                try { Win32.ShowWindowAsync(_hwnd, Win32.SW_HIDE); _hiddenFirst = true; } catch (Exception quiet) { ErrorLog.Note(quiet); }
            }
            Plain(_hwnd, _minimize);
        }

        private static bool IsAppFrame(IntPtr hwnd)
        {
            try
            {
                var cls = new System.Text.StringBuilder(64);
                Win32.GetClassName(hwnd, cls, 64);
                return cls.ToString() == "ApplicationFrameWindow";
            }
            catch { return false; }
        }

        private void Finish()
        {
            CompositionTarget.Rendering -= OnFrame;
            try { _win.Close(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
            _done();

            // Give the window time to go (or to refuse, e.g. a "save changes?" box), then restore Windows' transitions.
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (Win32.IsWindow(_hwnd))
                    {
                        int off = 0;
                        Win32.DwmSetWindowAttribute(_hwnd, 3, ref off, sizeof(int));
                        // The app did not close (e.g. "save changes?"): it must not stay hidden. A Windows app takes a while to go.
                        if (_hiddenFirst)
                        {
                            var again = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
                            again.Tick += (_, _) =>
                            {
                                again.Stop();
                                try { if (Win32.IsWindow(_hwnd)) Win32.ShowWindowAsync(_hwnd, 8 /*SW_SHOWNA*/); } catch (Exception quiet) { ErrorLog.Note(quiet); }
                            };
                            again.Start();
                        }
                    }
                }
                catch (Exception quiet) { ErrorLog.Note(quiet); }
            };
            timer.Start();
        }
    }
}
