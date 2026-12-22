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

/// <summary>
/// The close and minimise animations of the red and yellow buttons, and the genie back out of the Dock on restore.
/// The window is photographed and the picture is animated in a click-through overlay while the real close or minimise happens underneath,
/// with Windows' own transition switched off for that window. Anything that fails falls back to a plain close or minimise.
/// </summary>
public static partial class WindowAnimator
{
    private const int Rows = 120;   // mesh rows: enough for a smooth funnel edge
    private const double CloseMs = 170, MinimizeMs = 410, RestoreMs = 370;
    private static readonly HashSet<IntPtr> Busy = new();

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetWindowRectNative(IntPtr hwnd, out Win32.RECT r);

    public static void Close(IntPtr hwnd) => Run(hwnd, minimize: false);
    public static void Minimize(IntPtr hwnd) => Run(hwnd, minimize: true);

    private static void Plain(IntPtr hwnd, bool minimize)
    {
        if (minimize) WindowTracker.Minimize(hwnd); else WindowTracker.Close(hwnd);
    }

    // ---------- the animation thread
    // Runs on its own thread: closing or minimising makes PearUI's UI thread busy (the Dock, Stage Manager and menu bar refresh), which
    // would stall the frames.
    private static readonly object Gate = new();
    private static System.Windows.Threading.Dispatcher _disp;

    private static System.Windows.Threading.Dispatcher AnimDispatcher
    {
        get
        {
            lock (Gate)
            {
                if (_disp != null) return _disp;
                using var ready = new ManualResetEventSlim();
                var t = new Thread(() =>
                {
                    _disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                }) { IsBackground = true, Name = "PearUI window animations" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                ready.Wait();
                return _disp;
            }
        }
    }

    /// <summary>Starts the thread and warms up WPF on it, so the first animation is as quick as the others.</summary>
    public static void Warm()
    {
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                var w = new Window { Width = 1, Height = 1, WindowStyle = WindowStyle.None, AllowsTransparency = true, ShowInTaskbar = false };
                new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
                w.Close();
            });
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>True while an animation is playing; PearUI holds back its own window refresh until it ends.</summary>
    public static bool IsPlaying { get { lock (Busy) return Busy.Count > 0; } }

    private static void Release(IntPtr hwnd)
    {
        bool last;
        lock (Busy) { Busy.Remove(hwnd); last = Busy.Count == 0; }
        // The window list was not refreshed during the animation: catch up once.
        if (last) try { System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { WindowTracker.Instance.Refresh(); _primeTimer?.Stop(); _primeTimer?.Start(); }); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>
    /// A window that is opening for the first time: it has been shown out of sight (so it could be photographed) and <paramref name="reveal"/>
    /// moves it to its place. Plays the genie out of its Dock icon first; without animations it just calls reveal.
    /// </summary>
    public static void Open(IntPtr hwnd, int targetLeft, int targetTop, Action reveal)
    {
        if (!CanAnimate(hwnd)) { reveal(); return; }
        lock (Busy) { if (!Busy.Add(hwnd)) { reveal(); return; } }
        Win32.RECT frame, wr;
        try { frame = Win32.GetFrameBounds(hwnd); GetWindowRectNative(hwnd, out wr); }
        catch { Release(hwnd); reveal(); return; }
        int dx = targetLeft - wr.Left, dy = targetTop - wr.Top;
        var target = new Win32.RECT(frame.Left + dx, frame.Top + dy, frame.Right + dx, frame.Bottom + dy);
        bool hasDock = App.Instance.TryGetDockIconCenter(hwnd, out var dock, out double dockWidth);
        IntPtr anchor = App.Instance.DockZAnchor(hwnd);
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try
                {
                    var picture = Capture(hwnd, frame);
                    if (picture == null) { Release(hwnd); App.Current.Dispatcher.BeginInvoke(reveal); return; }
                    new Player(hwnd, false, target, picture, hasDock, dock, () => Release(hwnd), restore: true, activate: true, anchor: anchor, dockWidthPx: dockWidth,
                               reveal: () => App.Current.Dispatcher.BeginInvoke(reveal)).Start();
                }
                catch (Exception ex) { Log(ex); Release(hwnd); App.Current.Dispatcher.BeginInvoke(reveal); }
            });
        }
        catch (Exception ex) { Log(ex); Release(hwnd); reveal(); }
    }

    /// <summary>Brings a minimised window back out of its Dock icon; a plain restore when there is no picture to play.</summary>
    public static void Restore(IntPtr hwnd, bool activate = true)
    {
        void PlainRestore()
        {
            // A game is never restored with SW_RESTORE (it would come back windowed): ActivateWindow does it the way Alt+Tab does.
            if (!GameDetector.IsGameProcess(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            if (activate || GameDetector.IsGameProcess(hwnd)) Win32.ActivateWindow(hwnd);
        }

        Snap snap = null;
        if (SettingsStore.Current.WindowAnimations && !Efficiency.Active && Win32.IsWindow(hwnd) && Win32.IsIconic(hwnd) && !WindowHookInjector.IsAboveUs(hwnd))
            lock (Snaps)
                Snaps.TryGetValue(hwnd, out snap);   // kept: the window may be minimised again without PearUI seeing it
        if (snap == null || DateTime.UtcNow - snap.At > TimeSpan.FromHours(6))
        {
            PlainRestore(); return;
        }

        lock (Busy) { if (!Busy.Add(hwnd)) return; }
        bool hasDock = App.Instance.TryGetDockIconCenter(hwnd, out var dock, out double dockWidth);   // UI thread only
        IntPtr anchor = App.Instance.DockZAnchor(hwnd);
        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try { new Player(hwnd, false, snap.Frame, snap.Picture(), hasDock, dock, () => Release(hwnd), restore: true, activate: activate, anchor: anchor, dockWidthPx: dockWidth).Start(); }
                catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
            });
        }
        catch (Exception ex) { Log(ex); Release(hwnd); PlainRestore(); }
    }

    /// <summary>A click on an app's Dock icon: bring its minimised windows back and put the app in front.</summary>
    public static void ShowApp(RunningApp app)
    {
        if (app.Windows.Count == 0) return;
        var first = app.Windows[0].Hwnd;   // the most recently used window
        foreach (var w in app.Windows.Where(w => w.Minimized)) Restore(w.Hwnd, activate: w.Hwnd == first);
        bool animating;
        lock (Busy) animating = Busy.Contains(first);
        if (!animating) WindowTracker.ActivateApp(app);   // an animating window is activated by the animation when it ends
    }

    private static void Run(IntPtr hwnd, bool minimize)
    {
        if (!CanAnimate(hwnd)) { Plain(hwnd, minimize); return; }
        lock (Busy) { if (!Busy.Add(hwnd)) return; }   // a second click while it is still playing

        // Only the UI thread may ask the Dock where the icon is.
        System.Windows.Point dock = default;
        double dockWidth = 0;
        bool hasDock = minimize && App.Instance.TryGetDockIconCenter(hwnd, out dock, out dockWidth);
        IntPtr anchor = App.Instance.DockZAnchor(hwnd);
        Win32.RECT frame;
        try { frame = Win32.GetFrameBounds(hwnd); }
        catch { Release(hwnd); Plain(hwnd, minimize); return; }

        try
        {
            AnimDispatcher.BeginInvoke(() =>
            {
                try
                {
                    BitmapSource picture;
                    using (var photo = Photograph(hwnd, frame))
                    {
                        if (photo == null) { Release(hwnd); Plain(hwnd, minimize); return; }
                        if (minimize) Remember(hwnd, Pack(photo), frame, minimising: true);
                        picture = ToPicture(photo);
                    }
                    new Player(hwnd, minimize, frame, picture, hasDock, dock, () => Release(hwnd), anchor: anchor, dockWidthPx: dockWidth).Start();
                }
                catch (Exception ex)
                {
                    Log(ex);
                    Release(hwnd);
                    Plain(hwnd, minimize);
                }
            });
        }
        catch (Exception ex)
        {
            Log(ex);
            Release(hwnd);
            Plain(hwnd, minimize);
        }
    }

    // Fall back to the plain action, and leave a trace in the error log.
    private static void Log(Exception ex)
    {
        ErrorLog.Note(ex);
    }

    private static bool CanAnimate(IntPtr hwnd)
    {
        try
        {
            if (!SettingsStore.Current.WindowAnimations || Efficiency.Active) return false;   // Efficiency mode skips them too
            if (GameDetector.IsGameProcess(hwnd)) return false;   // games are left alone
            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
            if (WindowHookInjector.IsAboveUs(hwnd)) return false;   // Windows would refuse the close/minimise anyway
            var f = Win32.GetFrameBounds(hwnd);
            return f.Width >= 160 && f.Height >= 80;
        }
        catch { return false; }
    }
}
