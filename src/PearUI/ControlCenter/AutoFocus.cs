using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Workspaces;

namespace PearUI.ControlCenter;

/// <summary>
/// Turns Do Not Disturb on while a call uses the microphone or the camera, and off again afterwards (Settings: AutoFocus, off by default). Windows
/// says when an app starts or stops using them, so nothing runs in between. <see cref="AutoFocusPolicy"/> decides. UI thread.
/// </summary>
internal static class AutoFocus
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    private static readonly TimeSpan AfterNotice = TimeSpan.FromSeconds(2.5);   // longer than StatusFeed keeps an answer
    private static readonly TimeSpan WithoutNotices = TimeSpan.FromSeconds(15);
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static AppSettings S => SettingsStore.Current;

    private static AutoFocusPolicy _policy;
    private static DispatcherTimer _look;
    private static RegistryWatcher[] _watchers = Array.Empty<RegistryWatcher>();
    private static bool _on, _started;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _look = new DispatcherTimer(DispatcherPriority.Background);
        _look.Tick += (_, _) => Look();
        SettingsStore.Changed += Apply;
        if (Application.Current != null) Application.Current.Exit += (_, _) => Leave();
        if (!S.AutoFocus && S.AutoFocusTurnedOn) GiveBack();   // switched off in the file, or PearUI ended during a call
        Apply();
    }

    private static void Apply()
    {
        if (S.AutoFocus == _on)
        {
            if (_on) LookIn(AfterNotice);   // the list of apps may have changed
            return;
        }
        _on = S.AutoFocus;
        if (_on)
        {
            _policy = new AutoFocusPolicy(S.AutoFocusTurnedOn);
            var ui = Dispatcher.CurrentDispatcher;
            _watchers = new[] { "microphone", "webcam" }
                .Select(k => new RegistryWatcher(Registry.CurrentUser, Store + k, () => ui.BeginInvoke(() => LookIn(AfterNotice)))).ToArray();
            LookIn(AfterNotice);
            return;
        }
        foreach (var w in _watchers) w.Dispose();
        _watchers = Array.Empty<RegistryWatcher>();
        _look.Stop();
        if (_policy.Ours) GiveBack();
        _policy = null;
    }

    private static void LookIn(TimeSpan wait)
    {
        if (!_on) return;
        _look.Stop();
        _look.Interval = wait;
        _look.Start();
    }

    private static void Look()
    {
        _look.Stop();
        if (!_on) return;
        try
        {
            var mode = FocusModes.Active;
            bool ours = _policy.Ours;
            bool call = AutoFocusPolicy.IsCall(StatusFeed.MicUsers.Concat(StatusFeed.CameraUsers), S.AutoFocusApps);
            var move = _policy.Step(Clock.Elapsed, call, SystemStatus.GetDoNotDisturb(), mode != null);
            if (ours && mode != null && !_policy.Ours)
            {
                // A mode chosen during the call found notifications silenced: it would keep them so, or silence them again when it ends.
                S.QuietBeforeFocus = false;
                if (!mode.Silence) WorkspaceManager.Engine.Edited(mode, mode.Name);
            }
            if (ours != _policy.Ours) Remember(_policy.Ours);   // first, so that they come back even if PearUI is ended now
            if (move != FocusMove.None) WorkspaceManager.SetQuiet(move == FocusMove.On);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }

        var next = _policy.Next(Clock.Elapsed);
        if (_watchers.Any(w => !w.Watching) && (next == null || next > WithoutNotices)) next = WithoutNotices;
        if (next is { } wait) LookIn(wait);
    }

    private static void GiveBack()
    {
        Remember(false);
        if (FocusModes.Active == null && SystemStatus.GetDoNotDisturb()) WorkspaceManager.SetQuiet(false);
    }

    /// <summary>PearUI ends during a call: nobody would turn notifications on again.</summary>
    private static void Leave()
    {
        if (_policy?.Ours != true) return;
        Remember(false);
        if (SystemStatus.GetDoNotDisturb()) SystemStatus.SetDoNotDisturb(false, quitting: true);
    }

    private static void Remember(bool ours)
    {
        S.AutoFocusTurnedOn = ours;
        SettingsStore.Save(raiseEvent: false);
    }
}
