using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Screenshots;

/// <summary>
/// A picture that stays on top while you work: drag it to move it, turn the wheel over it to resize it, double-click to close it. It never takes
/// the focus, is left out of screenshots and recordings, and is out of sight while a full-screen app or game is in front on its monitor.
/// </summary>
internal sealed class ShotPin : OverlayWindow
{
    private static readonly List<ShotPin> Live = new();

    /// <param name="screen">Where to put it; null for the one with the pointer.</param>
    public static void Pin(BitmapSource picture, Forms.Screen screen = null)
    {
        ShotPin pin = null;
        try
        {
            if (!ShotPinMath.Fits(Live.Count, Live.Sum(p => Pixels(p._picture)), Pixels(picture)))
            {
                ShortcutToast.Show(null, Loc.T("There is no room for another pinned picture. Close one first."), longer: true);
                return;
            }
            pin = new ShotPin(picture, screen ?? Forms.Screen.FromPoint(Forms.Cursor.Position));
            Live.Add(pin);
            if (Live.Count == 1)
            {
                FullScreenWatch.Add(Look);
                SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
            }
            pin.Show();
        }
        catch (Exception ex) { ErrorLog.Note(ex); pin?.Close(); ShortcutToast.Show(Loc.T("Screenshot"), ex.Message, longer: true); }
    }

    public static void CloseAll() { foreach (var p in Live.ToList()) p.Close(); }

    private static long Pixels(BitmapSource p) => (long)p.PixelWidth * p.PixelHeight;

    /// <summary>Before a screenshot: takes away those that Windows doesn't leave out of it by itself. True when there were any; <see cref="Look"/> brings them back.</summary>
    public static bool HideForShot()
    {
        bool any = false;
        foreach (var p in Live) if (!p._leftOut && p.IsVisible) { p.Hide(); any = true; }
        return any;
    }

    /// <summary>Shows each one, unless something full screen is in front where it is.</summary>
    public static void Look()
    {
        foreach (var p in Live.ToList())
        {
            if (p.Handle == IntPtr.Zero) continue;
            bool show = !FullScreenWatch.On(Win32.GetMonitorInfoFor(p.Handle).rcMonitor);
            if (show == p.IsVisible) continue;
            if (show) { p.Show(); p.Place(raise: true); } else p.Hide();
        }
    }

    // Can come on another thread.
    private static void OnDisplaysChanged(object sender, EventArgs e) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        var screens = Forms.Screen.AllScreens.Select(s => ToArea(s.WorkingArea)).ToList();
        foreach (var p in Live.ToList()) { p._at = ShotPinMath.Reachable(p._at, screens); p.Place(); }
    });

    private static Area ToArea(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);

    private readonly BitmapSource _picture;
    private Area _at;                // in screen pixels
    private Dot? _held;              // where the pointer has hold of it, from its corner
    private bool _twice;             // the second click of a double click
    private bool _leftOut;           // Windows keeps it out of screenshots

    private ShotPin(BitmapSource picture, Forms.Screen screen) : base(SurfaceKind.Transparent, noActivate: true)
    {
        _picture = picture;
        _at = ShotPinMath.Start(picture.PixelWidth, picture.PixelHeight, ToArea(screen.WorkingArea), Live.Count);
        Title = "PearUI Pinned Picture";
        WindowStartupLocation = WindowStartupLocation.Manual;
        Cursor = Cursors.SizeAll;
        ToolTip = Loc.T("Drag to move, turn the wheel to resize, double-click to close");
        ToolTipService.SetInitialShowDelay(this, 1200);
        System.Windows.Automation.AutomationProperties.SetName(this, Loc.T("Pinned picture"));

        var image = new Image { Source = picture, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var look = new Grid();
        look.Children.Add(image);
        look.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), IsHitTestVisible = false });
        Content = look;

        MouseLeftButtonDown += (_, e) =>
        {
            _twice = e.ClickCount == 2;   // it closes with the button up: that must not go to the window behind it
            var p = Forms.Cursor.Position;
            _held = new Dot(p.X - _at.X, p.Y - _at.Y);
            if (!CaptureMouse()) _held = null;
        };
        MouseMove += (_, _) =>
        {
            if (_held is not { } from || _twice) return;
            var p = Forms.Cursor.Position;
            _at = _at with { X = p.X - from.X, Y = p.Y - from.Y };
            Place();
        };
        MouseLeftButtonUp += (_, _) => { ReleaseMouseCapture(); if (_twice) Close(); };
        LostMouseCapture += (_, _) => _held = null;
        MouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (_held != null) return;
            var p = Forms.Cursor.Position;
            var b = Forms.Screen.FromPoint(p).Bounds;
            _at = ShotPinMath.Resize(_at, new Dot(p.X, p.Y), Math.Pow(1.1, e.Delta / 120.0), picture.PixelWidth, picture.PixelHeight, Math.Max(b.Width, b.Height));
            Place();
        };
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var p = Forms.Cursor.Position;
            new GlassMenu(new GlassMenu.Entry[]
            {
                new(Loc.T("Copy"), Action: () => _ = CopyAsync()),
                null,
                new(Loc.T("Close"), Action: Close),
                new(Loc.T("Close All"), Action: CloseAll, Enabled: Live.Count > 1),
            }).ShowAt(p.X, p.Y);
        };
        SourceInitialized += (_, _) =>
        {
            _leftOut = SetWindowDisplayAffinity(Handle, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
            Place(raise: true);
        };
        // WPF gives the window another size on a monitor with another scale; the picture keeps its own.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() => Place());
        Loaded += (_, _) => Place(raise: true);
        Closed += (_, _) =>
        {
            Live.Remove(this);
            if (Live.Count > 0) return;
            FullScreenWatch.Remove(Look);
            SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        };
    }

    private void Place(bool raise = false) { if (Handle != IntPtr.Zero) PlacePx((int)_at.X, (int)_at.Y, (int)_at.W, (int)_at.H, raise: raise); }

    private async Task CopyAsync()
    {
        bool ok = await ShotStore.CopyAsync(_picture);
        ShortcutToast.Show(Loc.T("Screenshot"), ok ? Loc.T("Copied") : Loc.T("Another app is using the clipboard. Try again."));
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
}
