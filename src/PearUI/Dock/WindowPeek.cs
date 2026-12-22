using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.WindowControls;
using Forms = System.Windows.Forms;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Resting on a window's preview over the Dock shows that window at its place, with everything else darkened.</summary>
        public bool DockPeek { get; set; }
    }
}

namespace PearUI.Dock
{
    /// <summary>
    /// A look at a window without going to it: Windows draws it live (a DWM thumbnail) where it is, over a darkened display, under the Dock and its previews.
    /// A minimised one is shown as it last looked. Nothing takes the focus, and the window itself is not touched.
    /// </summary>
    internal sealed class WindowPeek
    {
        private readonly IntPtr _under;
        private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromMilliseconds(450) };
        private IntPtr _wanted;
        private Pane _dark, _picture;
        private IntPtr _thumb;

        /// <param name="under">The Dock: it stays on top.</param>
        public WindowPeek(IntPtr under)
        {
            _under = under;
            _wait.Tick += (_, _) => { _wait.Stop(); Open(); };
        }

        /// <summary>The pointer is on this window's card. The first time it has to rest there; from then on the next one shows at once.</summary>
        public void Want(IntPtr hwnd)
        {
            if (!SettingsStore.Current.DockPeek) return;
            _wanted = hwnd;
            _wait.Stop();
            if (_dark != null) Open(); else _wait.Start();
        }

        /// <summary>The pointer left a card. It may be on its way to the next one, so the picture stays a moment.</summary>
        public void Leave(IntPtr hwnd)
        {
            if (_wanted != hwnd) return;
            _wanted = IntPtr.Zero;
            _wait.Stop();
            if (_dark == null) return;
            var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            soon.Tick += (_, _) => { soon.Stop(); if (_wanted == IntPtr.Zero) Close(); };
            soon.Start();
        }

        public void Close()
        {
            _wait.Stop();
            _wanted = IntPtr.Zero;
            Drop();
            _dark?.Close();
            _dark = null;
        }

        private void Drop()
        {
            if (_thumb != IntPtr.Zero) Win32.DwmUnregisterThumbnail(_thumb);
            _thumb = IntPtr.Zero;
            _picture?.Close();
            _picture = null;
        }

        private void Open()
        {
            IntPtr hwnd = _wanted;
            Drop();
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) { Close(); return; }
            try
            {
                bool minimised = Win32.IsIconic(hwnd);
                var still = minimised ? WindowAnimator.PictureOf(hwnd) : null;
                if (minimised && still == null) { Close(); return; }
                var frame = minimised ? default : Win32.GetFrameBounds(hwnd);
                var screen = minimised ? Forms.Screen.FromHandle(_under) : Forms.Screen.FromHandle(hwnd);
                if (_dark == null || _dark.On != screen.DeviceName)
                {
                    _dark?.Close();
                    _dark = new Pane(screen.DeviceName, 110);
                    var b = screen.Bounds;
                    _dark.Place(b.Left, b.Top, b.Width, b.Height, _under);
                }
                if (minimised)
                {
                    var area = screen.WorkingArea;
                    double k = Math.Min(1, Math.Min(area.Width * 0.85 / still.PixelWidth, area.Height * 0.85 / still.PixelHeight));
                    int w = Math.Max(1, (int)(still.PixelWidth * k)), h = Math.Max(1, (int)(still.PixelHeight * k));
                    _picture = new Pane(screen.DeviceName, 255) { Content = new Image { Source = still, Stretch = Stretch.Fill } };
                    _picture.Place(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h, _under);
                    return;
                }
                int width = frame.Right - frame.Left, height = frame.Bottom - frame.Top;
                if (width <= 0 || height <= 0) return;
                _picture = new Pane(screen.DeviceName, 255);
                _picture.Place(frame.Left, frame.Top, width, height, _under);
                if (Win32.DwmRegisterThumbnail(_picture.Handle, hwnd, out _thumb) != 0) { _thumb = IntPtr.Zero; Drop(); return; }
                var props = new Win32.DWM_THUMBNAIL_PROPERTIES
                {
                    dwFlags = Win32.DWM_TNP_RECTDESTINATION | Win32.DWM_TNP_VISIBLE | Win32.DWM_TNP_OPACITY,
                    rcDestination = new Win32.RECT { Left = 0, Top = 0, Right = width, Bottom = height },
                    opacity = 255,
                    fVisible = true,
                };
                Win32.DwmUpdateThumbnailProperties(_thumb, ref props);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); Close(); }
        }

        /// <summary>A plain black window the pointer goes through and that never gets the focus.</summary>
        private sealed class Pane : Window
        {
            private readonly byte _alpha;
            public string On { get; }
            public IntPtr Handle { get; private set; }

            public Pane(string on, byte alpha)
            {
                (On, _alpha) = (on, alpha);
                Title = "PearUI Peek";
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowActivated = false;
                ShowInTaskbar = false;
                Focusable = false;
                IsHitTestVisible = false;
                Background = Brushes.Black;
                WindowStartupLocation = WindowStartupLocation.Manual;
            }

            public void Place(int x, int y, int width, int height, IntPtr under)
            {
                Handle = new WindowInteropHelper(this).EnsureHandle();
                Win32.AddExStyle(Handle, Win32.WS_EX_NOACTIVATE | 0x80 /* tool window */ | 0x20 /* clicks go through */ | 0x80000 /* layered */);
                SetLayeredWindowAttributes(Handle, 0, _alpha, 2);
                int square = 1;
                DwmSetWindowAttribute(Handle, 33 /* corners */, ref square, sizeof(int));
                Win32.SetWindowPos(Handle, under, x, y, width, height, Win32.SWP_NOACTIVATE);
                Show();
                Win32.SetWindowPos(Handle, under, x, y, width, height, Win32.SWP_NOACTIVATE);   // Show can move it to another scale's size
            }
        }

        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int what, ref int value, int size);
    }
}
