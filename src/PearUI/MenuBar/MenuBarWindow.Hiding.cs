using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>When the bar is there: staying on top, auto-hide with its slide, and full-screen apps.</summary>
public partial class MenuBarWindow
{
    /// <summary>
    /// "Show desktop" (Win+D) and similar make Windows treat the desktop as a full-screen window and push app bars to the
    /// bottom of the stacking order, which hides the bar behind the wallpaper. Put it back on top (a few times, because
    /// Windows does this a moment after the notification).
    /// </summary>
    private void ReassertOnTop()
    {
        // The same four timers every time.
        _onTopTimers ??= new[] { 1, 80, 300, 800 }.Select(delay =>
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (!IsVisible || _autoHidden) return;
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
            };
            return t;
        }).ToArray();
        foreach (var t in _onTopTimers) { t.Stop(); t.Start(); }   // all four after the last change
    }

    private DispatcherTimer[] _onTopTimers;

    private void CheckFullScreen()
    {
        ReassertOnTop();
        QuickFullScreenCheck();
    }

    // ===================== auto-hide =====================
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _slide = 1;            // 1 = fully shown, 0 = fully tucked above the screen
    private bool _autoHidden;             // true while hidden by auto-hide
    private DateTime _lastNeeded = DateTime.UtcNow, _edgeSince = DateTime.MaxValue;
    private double _slideFrom, _slideTo;
    private DateTime _slideStart;
    private bool _sliding;

    private void OnGameAboutToActivate()
    {
        _lastFullScreen = DateTime.UtcNow;   // stays released until the game is up (or never came)
        _appBar?.Suspend();
    }

    /// <summary>Hides the bar while a game or full-screen app is in front, and brings it back after a calm moment.</summary>
    private DateTime _lastFullScreen = DateTime.MinValue;

    private void QuickFullScreenCheck()
    {
        bool full = FullScreenWatch.On(MonitorRect);
        if (full)
        {
            _lastFullScreen = DateTime.UtcNow;
            _appBar?.Suspend();   // the game gets the whole display
            if (IsVisible) Hide();
            return;
        }

        // Return only after the game has been gone a moment: focus flickers around game launches and switches.
        if ((DateTime.UtcNow - _lastFullScreen).TotalMilliseconds <= 700) return;
        _appBar?.Resume();
        if (!IsVisible && !_autoHidden) { Show(); _appBar?.UpdatePosition(); }
    }

    private void WakeEdge() { if (!_edgeTimer.IsEnabled) _edgeTimer.Start(); }

    private void EdgeTick()
    {
        var mon = _screen.Bounds;
        Win32.GetCursorPos(out var p);
        // Tucked away, with the pointer far from the top edge: there is nothing to see until it moves (WakeEdge).
        if (_autoHidden && !_sliding && (p.X < mon.Left || p.X >= mon.Right || p.Y < mon.Top || p.Y > mon.Top + mon.Height / 8))
        {
            _edgeSince = DateTime.MaxValue;
            _edgeTimer.Stop();
            return;
        }
        bool onScreen = p.X >= mon.Left && p.X < mon.Right && p.Y >= mon.Top && p.Y < mon.Bottom;
        int barPx = (int)Math.Ceiling(BarHeight * Win32.GetScaleForScreen(_screen));
        bool atEdge = onScreen && p.Y <= mon.Top + 1;
        bool overBar = onScreen && p.Y < mon.Top + barPx + 4;
        bool busy = _openMenu != null || _popup != null || App.Instance.ControlCenterOpen || Mouse.LeftButton == MouseButtonState.Pressed;

        if (_autoHidden)
        {
            // Staying at the top edge brings it back. The delay and the ignored corners are set in Settings → Menu Bar.
            var s = SettingsStore.Current;
            int cornerPx = (int)Math.Ceiling(s.MenuBarCornerIgnoreWidth * Win32.GetScaleForScreen(_screen));
            bool inIgnoredCorner = p.X < mon.Left + cornerPx || p.X >= mon.Right - cornerPx;
            if (atEdge && !inIgnoredCorner) { if (_edgeSince == DateTime.MaxValue) _edgeSince = DateTime.UtcNow; }
            else _edgeSince = DateTime.MaxValue;
            if (_edgeSince != DateTime.MaxValue && (DateTime.UtcNow - _edgeSince).TotalMilliseconds >= s.MenuBarRevealDelayMs && !GameFullScreen())
                SetAutoHidden(false);
        }
        else
        {
            if (overBar || busy) _lastNeeded = DateTime.UtcNow;
            else if ((DateTime.UtcNow - _lastNeeded).TotalMilliseconds > 700) SetAutoHidden(true);
        }
    }

    /// <summary>
    /// With the menu bar not reserving space, a maximized app covers the whole monitor, which the usual full-screen
    /// check would mistake for a game. Only a frameless window the size of the monitor counts here.
    /// </summary>
    private bool GameFullScreen()
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Win32.GetShellWindow()) return false;
        Win32.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId) return false;   // PearUI's own screens (All Apps covers the whole monitor) are not a game
        long style = Win32.GetWindowLongPtr(fg, Win32.GWL_STYLE).ToInt64();
        if (((style & 0x00C00000L) != 0 || (style & 0x00040000L) != 0) && !GameDetector.IsGameProcess(fg)) return false; // title bar or resize frame = a normal window, unless it is a game
        Win32.GetWindowRect(fg, out var r);
        var m = MonitorRect;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    private void SetAutoHidden(bool hide)
    {
        if (_autoHidden == hide) return;
        _autoHidden = hide;
        _edgeSince = DateTime.MaxValue;
        _lastNeeded = DateTime.UtcNow;
        if (!hide && !IsVisible) Show();
        _slideFrom = _slide;
        _slideTo = hide ? 0 : 1;
        _slideStart = DateTime.UtcNow;
        if (!_sliding) { _sliding = true; CompositionTarget.Rendering += OnSlideFrame; }
    }

    private void OnSlideFrame(object sender, EventArgs e)
    {
        double ms = _slideTo == 0 ? 260 : 200;
        double t = Math.Clamp((DateTime.UtcNow - _slideStart).TotalMilliseconds / ms, 0, 1);
        double eased = _slideTo == 0 ? t * t * t : 1 - Math.Pow(1 - t, 3); // ease in to hide, ease out to show
        _slide = _slideFrom + (_slideTo - _slideFrom) * eased;
        _appBar?.UpdatePosition();
        if (t >= 1)
        {
            _sliding = false;
            CompositionTarget.Rendering -= OnSlideFrame;
            if (_autoHidden) Hide(); // fully tucked away: nothing left to catch clicks at the top edge
        }
    }
}
