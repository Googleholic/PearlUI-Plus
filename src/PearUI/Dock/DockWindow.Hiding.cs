using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Dock;

/// <summary>When the Dock is there: auto-hide with its slide, full-screen apps, and staying above other windows.</summary>
public partial class DockWindow
{
    /// <returns>Whether something is about to happen, so it has to look again soon (see LookAtEdges).</returns>
    private bool EdgeTick()
    {
        PreviewTick();
        bool preview = _preview != null || _hovered != null;
        if (!S.DockAutoHide || _fullScreenHidden) return preview;
        Win32.GetCursorPos(out var p);
        bool onScreen = _screen.Bounds.Contains(p.X, p.Y);   // not only the width: another monitor can be above or below this one
        // 8 DIP, not 2 px: a window's resize border (4-8 px) covers the last pixels of the screen, so the pointer rarely lands on them.
        bool atEdge = onScreen && p.Y >= _screen.Bounds.Bottom - Math.Max(2, (int)Math.Round(RevealBandDip * _scale));
        int plateTopPx = _winTopPx + (int)((WindowHeightDip - BottomMargin - PlateHeight - 20) * _scale);

        // Nothing to make room for (empty desktop, everything minimized): keep the Dock showing.
        if (!AnyWindowUnderDock(plateTopPx))
        {
            if (_concealed) SetConcealed(false);
            return preview;
        }

        if (_concealed && atEdge) { KeepOnTop(); SetConcealed(false); }
        else if (!_concealed && !_mouseInside && !_menuOpen && _preview == null &&
                 (DateTime.UtcNow - _lastInside).TotalMilliseconds > 700 && (p.Y < plateTopPx || !onScreen))
            SetConcealed(true);
        return preview || !_concealed;
    }

    /// <summary>Does any visible app window on this display reach into the Dock's area?</summary>
    private bool AnyWindowUnderDock(int dockTopPx)
    {
        int left = _winLeftPx + (int)(Canvas.GetLeft(Plate) * _scale);
        int right = left + (int)(Plate.Width * _scale);
        foreach (var app in WindowTracker.Instance.Apps)
            foreach (var w in app.Windows)
            {
                if (FrameOf(w.Hwnd) is not { } f) continue;
                if (f.Bottom > dockTopPx && f.Top < _screen.Bounds.Bottom && f.Right > left && f.Left < right) return true;
            }
        return false;
    }

    private void SetConcealed(bool concealed)
    {
        if (_concealed == concealed) return;
        _concealed = concealed;
        if (!concealed) _lastInside = DateTime.UtcNow;
        if (SlidesWindow) { SlideWindow(concealed); StartRendering(0.35); return; }
        var anim = new DoubleAnimation(concealed ? ConcealOffset : 0, TimeSpan.FromMilliseconds(concealed ? 260 : 200))
        {
            EasingFunction = new CubicEase { EasingMode = concealed ? EasingMode.EaseIn : EasingMode.EaseOut },
        };
        HideOffset.BeginAnimation(TranslateTransform.YProperty, anim);
        StartRendering(0.35);
    }

    // ---------- sliding ----------
    // The Dock is drawn once and its window is moved. Moving what is drawn in the window instead means a new drawing of the whole width of
    // the screen for every step, and each of those waits its turn behind a video editor or a game that keeps the graphics card busy.
    private double _slideY;        // DIPs below its place: 0 is shown, ConcealOffset is away
    private bool _sliding;
    private double _slideFrom, _slideTo;
    private readonly System.Diagnostics.Stopwatch _slideClock = new();

    /// <summary>Not with a display below this one, where a window that moves down would show, nor with the separate blur window.</summary>
    private bool SlidesWindow
    {
        get
        {
            if (_backdrop != null) return false;
            // Asked for every step of a slide. Windows Forms makes a new list when a display comes, goes or changes.
            var all = Forms.Screen.AllScreens;
            if (!ReferenceEquals(all, _screensSeen))
                (_screensSeen, _screenBelow) = (all, DockSlide.ScreenBelow(_screen.Bounds, all.Select(s => s.Bounds)));
            return !_screenBelow;
        }
    }

    private Forms.Screen[] _screensSeen;
    private bool _screenBelow;

    private double Offset => SlidesWindow ? _slideY : HideOffset.Y;
    private int SlideTopPx => _winTopPx + (SlidesWindow ? (int)Math.Round(_slideY * _scale) : 0);

    private void SlideWindow(bool away)
    {
        (_slideFrom, _slideTo) = (_slideY, away ? ConcealOffset : 0);
        _slideClock.Reset();   // runs from the first step, so a late one does not skip the start
        if (_sliding) return;  // turned round half-way: the steps go on from here
        _sliding = true;
        // One step for each picture Windows puts together, whether or not WPF has anything to draw.
        new Thread(() =>
        {
            try
            {
                bool more = true;
                while (more)
                {
                    if (DwmFlush() != 0) Thread.Sleep(7);
                    more = Dispatcher.Invoke(SlideStep, DispatcherPriority.Send);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) { }   // PearUI is closing
            catch (Exception ex)
            {
                // On a thread of its own this would end PearUI; and the Dock must be able to slide again.
                ErrorLog.Note(ex);
                Dispatcher.BeginInvoke(() => _sliding = false);
            }
        }) { IsBackground = true, Name = "Dock slide" }.Start();
    }

    /// <summary>False when the Dock has arrived.</summary>
    private bool SlideStep()
    {
        if (Handle == IntPtr.Zero) { _sliding = false; return false; }   // closed meanwhile
        if (!_slideClock.IsRunning) _slideClock.Start();
        _slideY = DockSlide.At(_slideFrom, _slideTo, _slideClock.Elapsed.TotalMilliseconds, out bool done);
        Win32.SetWindowPos(Handle, IntPtr.Zero, _winLeftPx, SlideTopPx, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
        if (!done) return true;
        _sliding = false;
        if (!SlidesWindow) HideOffset.Y = _slideY;   // a display was put below this one meanwhile
        Layout(false);   // the glass goes when the Dock is away
        return false;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    /// <summary>Hides the Dock while a full-screen app or game is in front. Checked as soon as one comes: a window left over a game for a moment can knock it out.</summary>
    private DateTime _lastFullScreen = DateTime.MinValue;

    private void CheckFullScreen()
    {
        var mon = new Win32.RECT(_screen.Bounds.Left, _screen.Bounds.Top, _screen.Bounds.Right, _screen.Bounds.Bottom);
        bool full = FullScreenWatch.On(mon);
        if (full) { _lastFullScreen = DateTime.UtcNow; _appBar?.Suspend(); }
        // Hide at once; come back only after a calm moment (focus flickers around game launches).
        if (!full && _fullScreenHidden && (DateTime.UtcNow - _lastFullScreen).TotalMilliseconds < 700) return;
        if (!full) _appBar?.Resume();
        if (full != _fullScreenHidden)
        {
            _fullScreenHidden = full;
            if (full) { Hide(); if (_backdrop != null) _backdrop.Visibility = Visibility.Hidden; }
            else { Show(); Layout(false); LookAtEdges(); }
        }
    }

    /// <summary>
    /// The Dock is a topmost window, but a normal window (a maximised browser, say) can still end up above it, and then the Dock slides up
    /// behind that window and never shows. Putting it on top again is what a switch of virtual desktop does by accident. Only done when a
    /// visible window that is not topmost really is above the Dock, so it never reshuffles the other topmost surfaces of PearUI.
    /// </summary>
    private void KeepOnTop()
    {
        if (!IsVisible || _fullScreenHidden) return;
        // The blur window first, then the Dock: each goes just above the normal windows and no higher (see OverlayWindow.RaiseIfCovered).
        _backdrop?.RaiseIfCovered();
        RaiseIfCovered();
        LiquidGlass.Refresh(Handle);
    }

    private void SlowTick()
    {
        CheckFullScreen();
        KeepOnTop();
        UpdateBadges();
    }
}
