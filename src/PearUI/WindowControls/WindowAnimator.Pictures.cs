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

/// <summary>The pictures of windows that the animations are made of, and those kept for minimised ones.</summary>
public static partial class WindowAnimator
{
    // ---------- opening a minimised window again: the genie in reverse
    // A minimised window can't be photographed, so the picture from when it was minimised is kept and played backwards.
    // Kept as a JPEG (about 1 MB, and back in some 20 ms): as they are, the pictures of eight windows on a wide screen take over 200 MB.
    private sealed record Snap(byte[] Jpeg, Win32.RECT Frame, DateTime At)
    {
        public BitmapSource Picture()
        {
            using var stream = new System.IO.MemoryStream(Jpeg);
            var picture = new FormatConvertedBitmap(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Pbgra32, null, 0);
            // Converted now, not while the first frame of the animation is waiting for it.
            var ready = new CachedBitmap(picture, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            ready.Freeze();
            return ready;
        }
    }
    private static readonly Dictionary<IntPtr, Snap> Snaps = new();
    private const int MaxPictures = 8;

    /// <summary>The last picture of a window, or null.</summary>
    public static BitmapSource PictureOf(IntPtr hwnd)
    {
        Snap snap;
        lock (Snaps) if (!Snaps.TryGetValue(hwnd, out snap)) return null;
        return snap.Picture();
    }

    private static void Remember(IntPtr hwnd, byte[] jpeg, Win32.RECT frame, bool minimising = false)
    {
        lock (Snaps)
        {
            Snaps[hwnd] = new Snap(jpeg, frame, DateTime.UtcNow);
            foreach (var gone in Snaps.Keys.Where(h => !Win32.IsWindow(h)).ToList()) Snaps.Remove(gone);
            // Pictures are big: keep a few. A window that is minimised is the one that will be needed, so those go last,
            // and so does the one that is being minimised right now.
            while (Snaps.Count > MaxPictures)
            {
                var drop = Snaps.OrderBy(kv => (minimising && kv.Key == hwnd) || Win32.IsIconic(kv.Key) ? 1 : 0).ThenBy(kv => kv.Value.At).First().Key;
                Snaps.Remove(drop);
            }
        }
    }

    // A window minimised any other way (its own button, Win+Down, a shortcut) is never photographed by Minimize above, so on opening it
    // again there is no picture to play and it just appears. Photograph the window in front once it has stayed there a moment, so there
    // is always a recent picture to play.
    private static System.Windows.Threading.DispatcherTimer _primeTimer;

    public static void StartPriming()
    {
        if (_primeTimer != null) return;
        _primeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _primeTimer.Tick += (_, _) => { _primeTimer.Stop(); Prime(WindowTracker.Instance.ForegroundWindow); };
        WindowTracker.Instance.ForegroundChanged += () =>
        {
            _primeTimer.Stop(); _primeTimer.Start();
            // A window minimised right after it came to the front must already have a picture.
            var fg = WindowTracker.Instance.ForegroundWindow;
            bool has; lock (Snaps) has = Snaps.ContainsKey(fg);
            if (!has) Prime(fg);
        };
        WindowTracker.Instance.ForegroundMoved += _ => { _primeTimer.Stop(); _primeTimer.Start(); };
        WindowTracker.Instance.AppsChanged += () => { try { PrimeMissing(); } catch (Exception quiet) { ErrorLog.Note(quiet); } };
        PrimeMissing();
    }

    /// <summary>Windows that were open before PearUI started, or came up behind others, have never been in front: photograph a few.</summary>
    private static void PrimeMissing()
    {
        int room;
        lock (Snaps) room = MaxPictures - 2 - Snaps.Count;
        if (room <= 0) return;
        foreach (var app in WindowTracker.Instance.Apps.ToList())
            foreach (var w in app.Windows.ToList())
            {
                if (w.Minimized) continue;
                bool has; lock (Snaps) has = Snaps.ContainsKey(w.Hwnd);
                if (has) continue;
                Prime(w.Hwnd);
                if (--room <= 0) return;
            }
    }

    private static void Prime(IntPtr hwnd)
    {
        if (!CanAnimate(hwnd) || IsPlaying) return;
        if (hwnd == IntPtr.Zero) return;
        Win32.RECT frame;
        try { frame = Win32.GetFrameBounds(hwnd); } catch { return; }
        // A recent picture of the window where it still is does not need taking again.
        lock (Snaps)
            if (Snaps.TryGetValue(hwnd, out var old) && DateTime.UtcNow - old.At < TimeSpan.FromSeconds(1)) return;
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (!Win32.IsWindow(hwnd) || Win32.IsIconic(hwnd)) return;
                    using var photo = Photograph(hwnd, frame);
                    if (photo != null) Remember(hwnd, Pack(photo), frame);
                }
                catch (Exception ex) { ErrorLog.Note(ex); }
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>
    /// PrintWindow doesn't include PearUI's own button windows, so the Windows buttons would show instead while the window shrinks. The title
    /// bar band is therefore copied from the screen as it really looks.
    /// </summary>
    private static void PasteTitleBarFromScreen(IntPtr dstDc, Win32.RECT windowRect, Win32.RECT frame)
    {
        int band = Math.Min(frame.Height, (int)Math.Ceiling(40 * Win32.GetScaleForMonitorRect(frame)));
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;
        try
        {
            // CAPTUREBLT includes layered windows such as the buttons.
            BitBlt(dstDc, frame.Left - windowRect.Left, frame.Top - windowRect.Top, frame.Width, band, screen, frame.Left, frame.Top, 0x00CC0020 | 0x40000000);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>A picture of the window's visible area, or null when it can't be taken.</summary>
    private static BitmapSource Capture(IntPtr hwnd, Win32.RECT frame)
    {
        using var photo = Photograph(hwnd, frame);
        return photo == null ? null : ToPicture(photo);
    }

    private static readonly System.Drawing.Imaging.ImageCodecInfo JpegCodec =
        System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);

    private static byte[] Pack(Bitmap photo)
    {
        using var settings = new System.Drawing.Imaging.EncoderParameters(1);
        settings.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        using var stream = new System.IO.MemoryStream();
        photo.Save(stream, JpegCodec, settings);
        return stream.ToArray();
    }

    private static BitmapSource ToPicture(Bitmap photo)
    {
        var data = photo.LockBits(new GdiRect(0, 0, photo.Width, photo.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        BitmapSource full;
        try { full = BitmapSource.Create(photo.Width, photo.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * data.Height, data.Stride); }
        finally { photo.UnlockBits(data); }
        full.Freeze();
        // PrintWindow leaves alpha at 0: make the picture opaque, or the genie's 3D surface draws it see-through.
        var opaque = new FormatConvertedBitmap(full, PixelFormats.Pbgra32, null, 0);
        opaque.Freeze();
        return opaque;
    }

    private static Bitmap Photograph(IntPtr hwnd, Win32.RECT frame)
    {
        if (WindowPlacing.IsHungAppWindow(hwnd)) return null;   // PrintWindow waits for the app: every other animation would wait with it
        if (!GetWindowRectNative(hwnd, out var wr) || wr.Width <= 0 || wr.Height <= 0) return null;
        using var bmp = new Bitmap(wr.Width, wr.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr dc = g.GetHdc();
            bool ok;
            try
            {
                ok = PrintWindow(hwnd, dc, 2 /*PW_RENDERFULLCONTENT: includes GPU-drawn content*/);
                if (ok) PasteTitleBarFromScreen(dc, wr, frame);
            }
            finally { g.ReleaseHdc(dc); }
            if (!ok) return null;
        }

        // The window rectangle includes the invisible resize border and shadow: keep only what is drawn.
        int x = Math.Clamp(frame.Left - wr.Left, 0, bmp.Width - 1), y = Math.Clamp(frame.Top - wr.Top, 0, bmp.Height - 1);
        int w = Math.Min(frame.Width, bmp.Width - x), h = Math.Min(frame.Height, bmp.Height - y);
        if (w < 50 || h < 50) return null;
        return bmp.Clone(new GdiRect(x, y, w, h), PixelFormat.Format32bppRgb);
    }
}
