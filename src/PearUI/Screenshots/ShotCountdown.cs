using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Screenshots;

/// <summary>
/// Counts down before a screenshot, so that a menu can be opened for it. It never takes the focus and the mouse goes through it, so the menu stays
/// open; Esc stops it (that key goes to nobody else meanwhile). It is closed before the picture is taken.
/// </summary>
internal sealed class ShotCountdown : OverlayWindow
{
    public const int Seconds = 3;
    private const int EscId = 0x5C01;
    private static ShotCountdown _current;

    /// <summary>True when one was running; it is stopped.</summary>
    public static bool Stop()
    {
        if (_current == null) return false;
        _current.Close();
        return true;
    }

    public static void Start(Action then)
    {
        Stop();
        _current = new ShotCountdown(then);
        _current.Show();
    }

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock _number = new() { Text = Seconds.ToString(), FontSize = 34, FontWeight = FontWeights.SemiBold, MinWidth = 26, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private int _left = Seconds;
    private bool _esc;

    private ShotCountdown(Action then) : base(SurfaceKind.Popup, noActivate: true, liquid: true)
    {
        Title = "PearUI Screenshot Countdown";
        FallbackCornerRadius = 18;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 8, 22, 10) };
        row.Children.Add(_number);
        row.Children.Add(new TextBlock { Text = Loc.T("Open what should be in the picture  ·  Esc to cancel"), FontSize = 14, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Content = row;

        SourceInitialized += (_, _) =>
        {
            Win32.AddExStyle(Handle, 0x20 /* clicks go through it */);
            SetWindowDisplayAffinity(Handle, 0x11 /* WDA_EXCLUDEFROMCAPTURE */);
            HwndSource.FromHwnd(Handle)?.AddHook(OnMessage);
            _esc = Win32.RegisterHotKey(Handle, EscId, Win32.MOD_NOREPEAT, 0x1B);
        };
        Loaded += (_, _) =>
        {
            // Bottom centre of the display the pointer is on, above the Dock: menus mostly open further up.
            var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
            void Place()
            {
                double s = DpiScale;
                int w = (int)Math.Ceiling(ActualWidth * s), h = (int)Math.Ceiling(ActualHeight * s);
                PlacePx(area.Left + (area.Width - w) / 2, area.Bottom - h - (int)(70 * s), w, h);
            }
            Place();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);   // again: on a screen with another scale it has just changed size
            _tick.Start();
        };
        _tick.Tick += (_, _) =>
        {
            if (--_left > 0) { _number.Text = _left.ToString(); return; }
            Close();
            then();
        };
        Closing += (_, _) => { if (_esc) Win32.UnregisterHotKey(Handle, EscId); _esc = false; };
        Closed += (_, _) =>
        {
            _tick.Stop();
            if (_current == this) _current = null;
        };
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Win32.WM_HOTKEY || wParam.ToInt64() != EscId) return IntPtr.Zero;
        handled = true;
        Dispatcher.BeginInvoke(Close);
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
}
