using System.Windows;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.MenuBar;

/// <summary>The input method item.</summary>
public partial class MenuBarWindow
{
    // ---------- input method chip (中 / 英 / EN…) ----------
    private readonly DispatcherTimer _inputTimer = new() { Interval = TimeSpan.FromSeconds(1) };   // and at once with another window in front
    private IntPtr _inputTarget;      // the window in front that is not PearUI's own (a click on the menu bar must not make the chip read PearUI)
    private bool _inputCanSwitch;
    private bool _inputBusy;
    private bool _inputTimerHooked;
    private InputSourceState _lastInputState;
    private bool _hasInputState;

    private void RefreshInputSource()
    {
        if (!_inputTimerHooked) { _inputTimerHooked = true; _inputTimer.Tick += (_, _) => RefreshInputSource(); }
        if (InputButton.Visibility != Visibility.Visible || !IsVisible || _autoHidden || _openMenu != null || _inputBusy) return;
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(fg, out uint pid);
            if (pid != (uint)Environment.ProcessId) _inputTarget = fg;
        }
        if (_inputTarget != IntPtr.Zero && !Win32.IsWindow(_inputTarget)) _inputTarget = IntPtr.Zero;
        IntPtr target = _inputTarget;
        var tsf = InputSource.SnapshotTsf();
        _inputBusy = true;
        // Asking another program's IME can wait a moment when that program is busy: not on the UI thread.
        _ = ReadInput(target, tsf).ContinueWith(t =>
        {
            _inputBusy = false;
            if (t.Status != TaskStatus.RanToCompletion) return;
            var state = t.Result;
            if (!_hasInputState || state != _lastInputState)
            {
                _hasInputState = true;
                _lastInputState = state;
                InputText.Text = state.Text;
                InputBadge.Opacity = state.CapsLock ? 1.0 : (state.CanSwitchMode && !state.IsNativeMode ? 0.78 : 0.95);
                string hint = state.CanSwitchMode
                    ? "Left-click: switch Chinese/English · Right-click: choose input method"
                    : "Click: choose input method";
                InputButton.ToolTip = (string.IsNullOrEmpty(state.Name) ? "Input method" : state.Name) + Environment.NewLine + hint;
            }
            _inputCanSwitch = state.CanSwitchMode;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static (IntPtr Of, long At, Task<InputSourceState> Answer) _inputRead;

    /// <summary>The bars of the other displays, which ask right after the first one, share its answer.</summary>
    private static Task<InputSourceState> ReadInput(IntPtr target, TsfSnapshot tsf)
    {
        if (_inputRead.Answer == null || _inputRead.Of != target || Environment.TickCount64 - _inputRead.At > 50)
            _inputRead = (target, Environment.TickCount64, Task.Run(() => InputSource.Read(target, tsf)));
        return _inputRead.Answer;
    }

    private void Input_Click(object sender, RoutedEventArgs e)
    {
        if (_inputCanSwitch && _inputTarget != IntPtr.Zero)
        {
            IntPtr target = _inputTarget;
            _ = Task.Run(() => InputSource.ToggleMode(target)).ContinueWith(_ => RefreshInputSource(), TaskScheduler.FromCurrentSynchronizationContext());
        }
        else
        {
            OpenMenu(InputButton, BuildInputMenuEntries());
        }
    }

    private List<GlassMenu.Entry> BuildInputMenuEntries()
    {
        var entries = new List<GlassMenu.Entry>();
        var tsf = InputSource.SnapshotTsf(forceRefresh: true);
        IntPtr target = _inputTarget;
        foreach (var profile in tsf.Profiles)
        {
            var p = profile;
            entries.Add(Item(
                p.DisplayName,
                () =>
                {
                    InputSource.ActivateProfile(p, target);
                    var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                    delay.Tick += (_, _) => { delay.Stop(); RefreshInputSource(); };
                    delay.Start();
                },
                gesture: p.ShortTag,
                isChecked: p.IsActive));
        }
        if (entries.Count > 0) entries.Add(null);
        entries.Add(Item("Keyboard Settings…", () => Launch.Settings("regionlanguage")));
        return entries;
    }
}
