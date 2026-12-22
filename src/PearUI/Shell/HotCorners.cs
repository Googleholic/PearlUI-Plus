using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>
/// macOS Hot Corners: push the pointer into a screen corner to trigger an action.
/// A short dwell avoids accidental triggers; the corner re-arms once the pointer leaves it.
/// </summary>
public sealed class HotCorners : IDisposable
{
    private const int CornerPx = 2;     // how close to the corner counts
    private const int RearmPx = 40;     // must move this far away before triggering again
    private static readonly TimeSpan Dwell = TimeSpan.FromMilliseconds(180);

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private string _current;           // corner the pointer is in
    private DateTime _enteredAt;
    private bool _fired;
    private bool _any;                  // a corner has an action
    private long _movedAt;

    private ScreenRect[] _screens;      // monitor bounds, read again only when the displays change
    private int _lastX = int.MinValue, _lastY = int.MinValue;

    public HotCorners()
    {
        _timer.Tick += (_, _) => Tick();
        Use();
        SettingsStore.Changed += Use;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
    }

    /// <summary>How often the pointer is checked (Efficiency mode checks less often).</summary>
    public TimeSpan Interval { get => _timer.Interval; set => _timer.Interval = value; }

    /// <summary>With no action on any corner there is nothing to look for.</summary>
    private void Use()
    {
        if (!_timer.Dispatcher.CheckAccess()) { _timer.Dispatcher.BeginInvoke(Use); return; }
        var s = SettingsStore.Current;
        bool any = !_disposed && new[] { s.HotCornerTopLeft, s.HotCornerTopRight, s.HotCornerBottomLeft, s.HotCornerBottomRight }.Any(a => !string.IsNullOrEmpty(a) && a != "None");
        if (any == _any) return;
        _any = any;
        if (any) { PointerWatch.Start(Wake); Wake(); }
        else { PointerWatch.Stop(Wake); _timer.Stop(); _current = null; _fired = false; }
    }

    /// <summary>The pointer moves: follow it closely until it lies still again.</summary>
    private void Wake()
    {
        if (!_any || _timer.IsEnabled) return;
        _movedAt = Environment.TickCount64;
        _timer.Start();
    }

    private bool _disposed;

    private void OnDisplaysChanged(object sender, EventArgs e) => _screens = null;

    private static ScreenRect[] ReadScreens() =>
        Forms.Screen.AllScreens.Select(sc => new ScreenRect(sc.Bounds.Left, sc.Bounds.Top, sc.Bounds.Right, sc.Bounds.Bottom)).ToArray();

    private void Tick()
    {
        var s = SettingsStore.Current;
        if (!Win32.GetCursorPos(out var p)) return;
        // Most ticks end here: the pointer has not moved, and no corner is waiting for its dwell or re-arm.
        bool moved = p.X != _lastX || p.Y != _lastY;
        _lastX = p.X; _lastY = p.Y;
        if (moved) _movedAt = Environment.TickCount64;
        else if (_current == null || _fired)   // nothing is waiting for the pointer to stay where it is
        {
            if (Environment.TickCount64 - _movedAt > 500) _timer.Stop();   // PointerWatch starts it again
            return;
        }

        _screens ??= ReadScreens();
        var (corner, screen) = HotCornerGeometry.CornerAt(p.X, p.Y, _screens, CornerPx);
        if (corner != null && (Forms.Control.MouseButtons & (Forms.MouseButtons.Left | Forms.MouseButtons.Right)) != 0)
        {
            _lastX = int.MinValue;   // dragging: look again on the next tick, so letting go in the corner still counts
            return;
        }

        if (corner == null)
        {
            // Re-arm only after moving clearly away from the corner.
            if (_current != null && (screen == null || HotCornerGeometry.FarFromCorners(p.X, p.Y, screen.Value, RearmPx)))
            { _current = null; _fired = false; }
            return;
        }

        if (corner != _current)
        {
            _current = corner;
            _enteredAt = DateTime.Now;
            _fired = false;
            return;
        }

        if (!_fired && DateTime.Now - _enteredAt >= Dwell)
        {
            _fired = true;
            string action = corner switch
            {
                "TL" => s.HotCornerTopLeft,
                "TR" => s.HotCornerTopRight,
                "BL" => s.HotCornerBottomLeft,
                _ => s.HotCornerBottomRight,
            };
            if (!string.IsNullOrEmpty(action) && action != "None" && !FullScreenGuard.IsFullScreenAppActive()) Features.Run(action); // never over a game or a movie
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _any = false;
        PointerWatch.Stop(Wake);
        _timer.Stop();
        SettingsStore.Changed -= Use;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
    }
}
