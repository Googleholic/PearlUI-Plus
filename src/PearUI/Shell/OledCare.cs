using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Dock;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Widgets;
using Windows.Media;
using Windows.Media.Control;

namespace PearUI.Shell;

/// <summary>
/// Spares an OLED screen from what never moves (Settings: OledCare). After a few minutes without a key or the mouse the menu bar, the Dock and
/// the widgets go out of sight, until the first touch; while the PC is in use they move by a pixel now and then. Only what PearUI draws changes:
/// nothing is ever sent to the monitor.
///
/// They are cloaked, not hidden: Windows leaves them out of the picture, while their place, the space they reserve and every check that asks
/// whether they are visible stay as they were. One timer, armed for the moment it can matter. UI thread.
/// </summary>
internal static class OledCare
{
    private const int Cloak = 13;   // DWMWA_CLOAK
    private static readonly TimeSpan Fallback = TimeSpan.FromSeconds(3);   // while resting: input the hooks do not hear (touch, a program run as administrator)

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private static readonly HookProc OnInput = Heard;   // kept: Windows holds on to it
    private static readonly System.Diagnostics.Stopwatch SinceShift = new();
    private static readonly HashSet<IntPtr> Away = new();

    private static DispatcherTimer _timer;
    private static Dispatcher _ui;
    private static IntPtr _keys, _mouse;
    private static uint _inputBefore;
    private static int _step, _woken;
    private static bool _started, _on, _resting, _asking;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _ui = Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background);
        _timer.Tick += (_, _) => _ = TickAsync();
        SettingsStore.Changed += Apply;
        Apply();
    }

    private static void Apply()
    {
        bool on = SettingsStore.Current.OledCare;
        if (!on && !_on) return;
        if (on && !_on) SinceShift.Restart();
        _on = on;
        if (_resting) Wake();
        if (on) { Plan(); return; }
        _timer.Stop();
        _step = 0;
        ShiftAll();
    }

    private static uint LastInput()
    {
        var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.dwTime : (uint)Environment.TickCount;
    }

    private static TimeSpan Idle() => TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - LastInput()));
    private static TimeSpan Limit => OledCarePlan.Limit(SettingsStore.Current.OledCareMinutes);

    private static void Plan() => Arm(OledCarePlan.Next(Idle(), Limit, SinceShift.Elapsed));

    private static void Arm(TimeSpan wait)
    {
        _timer.Stop();
        _timer.Interval = wait;
        _timer.Start();
    }

    private static async Task TickAsync()
    {
        if (_asking) return;
        try
        {
            if (_resting)
            {
                if (LastInput() != _inputBefore) Wake();
                else PutAway();   // a bar or Dock made meanwhile, after the displays changed
                return;
            }
            if (SinceShift.Elapsed >= OledCarePlan.BetweenShifts)
            {
                SinceShift.Restart();
                _step++;
                ShiftAll();
            }
            if (Idle() < Limit) { Plan(); return; }

            _timer.Stop();
            _asking = true;
            bool busy = FullScreenGuard.IsFullScreenAppActive() || Application.Current.Windows.OfType<BarPopup>().Any(w => w.IsVisible) || await VideoPlaysAsync();
            if (!_on) return;
            if (busy) Arm(OledCarePlan.AskAgain);
            else if (Idle() < Limit) Plan();
            else Rest();
        }
        catch (Exception quiet)
        {
            ErrorLog.Note(quiet);
            if (_on) Arm(_resting ? Fallback : OledCarePlan.AskAgain);
        }
        finally { _asking = false; }
    }

    private static async Task<bool> VideoPlaysAsync()
    {
        try
        {
            var media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            foreach (var session in media.GetSessions())
            {
                var info = session.GetPlaybackInfo();
                if (OledCarePlan.IsVideo(info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    info?.PlaybackType == MediaPlaybackType.Music, session.SourceAppUserModelId)) return true;
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        return false;
    }

    // ---------------------------------------------------------------- out of sight and back
    private static IEnumerable<OverlayWindow> Surfaces() =>
        Application.Current.Windows.OfType<OverlayWindow>().Where(w => w is MenuBarWindow or DockWindow or DockBackdropWindow or WidgetWindow);

    private static void Rest()
    {
        _resting = true;
        _inputBefore = LastInput();
        Interlocked.Exchange(ref _woken, 0);
        _keys = InputHookThread.Install(13 /* WH_KEYBOARD_LL */, OnInput);
        _mouse = InputHookThread.Install(14 /* WH_MOUSE_LL */, OnInput);
        PutAway();
        WidgetHost.Instance.SetAway(true);
        Arm(Fallback);
    }

    private static void PutAway()
    {
        foreach (var w in Surfaces())
            foreach (var h in new[] { w.Handle, LiquidGlass.WindowUnder(w.Handle) })
                if (h != IntPtr.Zero && Away.Add(h)) SetCloak(h, true);
    }

    private static void Wake()
    {
        if (!_resting) return;
        _resting = false;
        foreach (var h in Away) SetCloak(h, false);   // first: whatever fails after this, they are back
        Away.Clear();
        InputHookThread.Uninstall(_keys);
        InputHookThread.Uninstall(_mouse);
        _keys = _mouse = IntPtr.Zero;
        foreach (var w in Surfaces()) LiquidGlass.Refresh(w.Handle);
        WidgetHost.Instance.SetAway(false);
        if (_on) Plan();
    }

    private static void SetCloak(IntPtr window, bool away)
    {
        int value = away ? 1 : 0;
        Win32.DwmSetWindowAttribute(window, Cloak, ref value, sizeof(int));
    }

    /// <summary>On the hook thread, for every key and mouse move while resting: only the first one does anything.</summary>
    private static IntPtr Heard(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Interlocked.Exchange(ref _woken, 1) == 0) _ui.BeginInvoke(DispatcherPriority.Send, new Action(Wake));
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    // ---------------------------------------------------------------- a pixel now and then
    /// <summary>Moves what is drawn inside each window; the windows and the space they reserve stay where they are.</summary>
    private static void ShiftAll()
    {
        var (x, y) = OledCarePlan.Shift(_step);
        foreach (var w in Surfaces())
        {
            try
            {
                if (w is DockBackdropWindow || w.Content is not UIElement content) continue;
                double scale = w.DpiScale;
                if (w is DockWindow)
                {
                    // Sideways only: its height above the edge belongs to auto-hide.
                    if (content.RenderTransform is TranslateTransform { IsFrozen: false } place) place.X = x / scale;
                    LiquidGlass.Refresh(w.Handle);
                    continue;
                }
                if (w is WidgetWindow { Body.TakesTyping: true }) continue;   // a web page is a window of its own, which this would not move
                if (content.RenderTransform is TranslateTransform { IsFrozen: false } own) (own.X, own.Y) = (x / scale, y / scale);
                else if (content.RenderTransform == null || content.RenderTransform.Value.IsIdentity) content.RenderTransform = new TranslateTransform(x / scale, y / scale);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        }
    }
}
