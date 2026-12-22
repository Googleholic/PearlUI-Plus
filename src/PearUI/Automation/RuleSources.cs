using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.ControlCenter;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.MenuBar.Vpn;
using PearUI.Native;
using PearUI.Shell;
using Windows.Networking.Connectivity;

namespace PearUI.Automation;

/// <summary>Everything that can start a rule, as news from Windows or from the rest of PearUI. Listens only for what a rule needs. UI thread.</summary>
internal sealed class RuleSources
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Action<RuleTrigger, string> _tell;
    private readonly HashSet<RuleTrigger> _wanted = new();

    public RuleSources(Action<RuleTrigger, string> tell)
    {
        _tell = tell;
        _displayLook.Tick += (_, _) => LookAtDisplays();
        _callLook.Tick += (_, _) => LookForCall();
        _clock.Tick += (_, _) => OnClock();
    }

    private bool Any(params RuleTrigger[] triggers) => triggers.Any(_wanted.Contains);

    /// <summary>The rules changed. Called again with none to stop listening altogether.</summary>
    public void Listen(IReadOnlyList<AutomationRule> rules)
    {
        rules = rules.Where(r => r.Enabled).ToList();
        _wanted.Clear();
        foreach (var r in rules) _wanted.Add(r.When);
        WatchSession(Any(RuleTrigger.Locked, RuleTrigger.Unlocked, RuleTrigger.Wakes, RuleTrigger.Time));
        WatchDisplays(Any(RuleTrigger.DisplayConnected, RuleTrigger.DisplayDisconnected));
        WatchWifi(Any(RuleTrigger.WifiJoined, RuleTrigger.WifiLeft));
        WatchCalls(Any(RuleTrigger.CallStarts, RuleTrigger.CallEnds));
        WatchVpn(Any(RuleTrigger.VpnConnects, RuleTrigger.VpnDisconnects));
        WatchApps(rules.Where(r => r.When is RuleTrigger.AppOpens or RuleTrigger.AppQuits).Select(r => ShortcutRules.AppKey(r.Value)).Where(k => k != null).ToHashSet());
        _timed = rules.Where(r => r.When == RuleTrigger.Time).ToList();
        SetClock();
    }

    private void Post(Action act) => _ui.BeginInvoke(DispatcherPriority.Background, act);

    // ---------------------------------------------------------------- locking, waking
    private bool _session;

    private void WatchSession(bool on)
    {
        if (on == _session) return;
        _session = on;
        if (on)
        {
            SystemEvents.SessionSwitch += OnSession;
            SystemEvents.PowerModeChanged += OnPower;
            SystemEvents.TimeChanged += OnTimeChanged;
            return;
        }
        SystemEvents.SessionSwitch -= OnSession;
        SystemEvents.PowerModeChanged -= OnPower;
        SystemEvents.TimeChanged -= OnTimeChanged;
    }

    private void OnSession(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) Post(() => _tell(RuleTrigger.Locked, null));
        else if (e.Reason == SessionSwitchReason.SessionUnlock) Post(() => _tell(RuleTrigger.Unlocked, null));
    }

    private void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Post(() => { SetClock(); _tell(RuleTrigger.Wakes, null); });
    }

    private void OnTimeChanged(object sender, EventArgs e) => Post(SetClock);

    // ---------------------------------------------------------------- a time of day
    private readonly DispatcherTimer _clock = new(DispatcherPriority.Background);
    private List<AutomationRule> _timed = new();
    private DateTime _due;

    /// <summary>One timer, for the next rule that is due.</summary>
    private void SetClock()
    {
        _clock.Stop();
        var now = DateTime.Now;
        if (_timed.Select(r => RuleLogic.Next(r, now)).Where(t => t != null).Min() is not { } due) return;
        _due = due;
        _clock.Interval = due - now + TimeSpan.FromMilliseconds(50);
        _clock.Start();
    }

    private void OnClock()
    {
        _clock.Stop();
        if (RuleLogic.StillInTime(_due, DateTime.Now))
        {
            var justBefore = _due.AddTicks(-1);
            foreach (var r in _timed.Where(r => RuleLogic.Next(r, justBefore) == _due).ToList()) _tell(RuleTrigger.Time, r.Id);
        }
        SetClock();
    }

    // ---------------------------------------------------------------- displays
    private readonly DispatcherTimer _displayLook = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private HashSet<string> _displays;

    private void WatchDisplays(bool on)
    {
        if (on == (_displays != null)) return;
        if (on)
        {
            _displays = Displays();
            SystemEvents.DisplaySettingsChanged += OnDisplays;
            return;
        }
        SystemEvents.DisplaySettingsChanged -= OnDisplays;
        _displayLook.Stop();
        _displays = null;
    }

    private static HashSet<string> Displays() => WindowPlacing.Screens().Select(s => s.Id).ToHashSet();

    /// <summary>Windows says it several times for one cable.</summary>
    private void OnDisplays(object sender, EventArgs e) => Post(() => { if (_displays == null) return; _displayLook.Stop(); _displayLook.Start(); });

    private void LookAtDisplays()
    {
        _displayLook.Stop();
        if (_displays == null) return;
        var (before, now) = (_displays, Displays());
        if (now.Count == 0) return;   // between two states
        _displays = now;
        if (now.Except(before).Any()) _tell(RuleTrigger.DisplayConnected, null);
        if (before.Except(now).Any()) _tell(RuleTrigger.DisplayDisconnected, null);
    }

    // ---------------------------------------------------------------- Wi-Fi
    private bool _wifiOn, _wifiAsking, _wifiAgain;
    private HashSet<string> _wifi;

    private void WatchWifi(bool on)
    {
        if (on == _wifiOn) return;
        _wifiOn = on;
        _wifi = null;
        try
        {
            if (on) { NetworkInformation.NetworkStatusChanged += OnNetwork; _ = LookAtWifi(); }
            else NetworkInformation.NetworkStatusChanged -= OnNetwork;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private void OnNetwork(object sender) => Post(() => _ = LookAtWifi());

    private async Task LookAtWifi()
    {
        if (!_wifiOn) return;
        if (_wifiAsking) { _wifiAgain = true; return; }
        _wifiAsking = true;
        try
        {
            do
            {
                _wifiAgain = false;
                if (_wifi != null) await Task.Delay(2500);   // a change comes in several steps
                var now = await Task.Run(Networks);
                if (!_wifiOn || now == null) return;
                var before = _wifi;
                _wifi = now;
                if (before == null) continue;
                foreach (string left in before.Except(now, StringComparer.OrdinalIgnoreCase).ToList()) _tell(RuleTrigger.WifiLeft, left);
                foreach (string joined in now.Except(before, StringComparer.OrdinalIgnoreCase).ToList()) _tell(RuleTrigger.WifiJoined, joined);
            }
            while (_wifiAgain);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { _wifiAsking = false; }
    }

    /// <summary>The Wi-Fi networks this PC is on, also when a cable carries the internet. Null when Windows doesn't say.</summary>
    private static HashSet<string> Networks()
    {
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in NetworkInformation.GetConnectionProfiles())
                if (p.IsWlanConnectionProfile && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None) names.Add(p.ProfileName);
            return names;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- calls
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    private static readonly TimeSpan AfterNotice = TimeSpan.FromSeconds(2.5);   // longer than StatusFeed keeps an answer
    private static readonly Stopwatch Since = Stopwatch.StartNew();
    private readonly DispatcherTimer _callLook = new(DispatcherPriority.Background);
    private RegistryWatcher[] _callWatch;
    private CallEdge _call;

    private void WatchCalls(bool on)
    {
        if (on == (_callWatch != null)) return;
        if (on)
        {
            _callWatch = new[] { "microphone", "webcam" }.Select(k => new RegistryWatcher(Registry.CurrentUser, Store + k, () => Post(() => LookForCallIn(AfterNotice)))).ToArray();
            LookForCallIn(AfterNotice);
            return;
        }
        foreach (var w in _callWatch) w.Dispose();
        _callWatch = null;
        _call = null;
        _callLook.Stop();
    }

    private void LookForCallIn(TimeSpan wait)
    {
        if (_callWatch == null) return;
        _callLook.Stop();
        _callLook.Interval = wait;
        _callLook.Start();
    }

    private void LookForCall()
    {
        _callLook.Stop();
        if (_callWatch == null) return;
        bool call = AutoFocusPolicy.IsCall(StatusFeed.MicUsers.Concat(StatusFeed.CameraUsers), SettingsStore.Current.AutoFocusApps);
        if (_call == null) { _call = new CallEdge(call); return; }   // a call that was going on already is no news
        var (news, again) = _call.Step(call, Since.Elapsed);
        if (again is { } wait) LookForCallIn(wait < AfterNotice ? AfterNotice : wait);
        if (news != RuleTrigger.None) _tell(news, null);
    }

    // ---------------------------------------------------------------- the VPN
    private bool _vpn;
    private bool? _connected;

    private void WatchVpn(bool on)
    {
        if (on == _vpn) return;
        _vpn = on;
        _connected = null;
        if (on) { VpnService.Instance.Changed += OnVpn; OnVpn(); }
        else VpnService.Instance.Changed -= OnVpn;
    }

    private void OnVpn()
    {
        bool? now = VpnService.Instance.State switch
        {
            VpnState.Connected => true,
            VpnState.Disconnected or VpnState.Interrupted or VpnState.Reconnecting => false,
            _ => null,   // on its way, or nobody knows
        };
        if (now == null || now == _connected) return;
        bool first = _connected == null;
        _connected = now;
        if (!first) _tell(now.Value ? RuleTrigger.VpnConnects : RuleTrigger.VpnDisconnects, null);
    }

    // ---------------------------------------------------------------- apps
    private sealed class Watched { public bool Known, Running, Asking; public Process Process; }

    private readonly Dictionary<string, Watched> _apps = new();

    private void WatchApps(HashSet<string> keys)
    {
        if (keys.Count > 0 && _apps.Count == 0) WindowTracker.Instance.AppsChanged += OnApps;
        else if (keys.Count == 0 && _apps.Count > 0) WindowTracker.Instance.AppsChanged -= OnApps;
        foreach (string gone in _apps.Keys.Except(keys).ToList()) { _apps[gone].Process?.Dispose(); _apps.Remove(gone); }
        foreach (string key in keys.Except(_apps.Keys).ToList()) _ = Begin(key, _apps[key] = new());
    }

    private bool Still(string key, Watched w) => _apps.TryGetValue(key, out var now) && now == w;

    /// <summary>An app that is open already is no news.</summary>
    private async Task Begin(string key, Watched w)
    {
        var (runs, process) = await Task.Run(() => Follow(key, 0));
        if (!Still(key, w)) { process?.Dispose(); return; }
        (w.Running, w.Process, w.Known) = (runs, process, true);
        Hear(key, w);
    }

    /// <summary>
    /// "Opens" is its first window, "quits" the end of its last process: a window that is minimised, closed to the tray or on another desktop is
    /// not the end of an app, and Windows says when a process ends without being asked.
    /// </summary>
    private void OnApps()
    {
        foreach (var (key, w) in _apps.ToList())
        {
            if (!w.Known) continue;
            var window = WindowTracker.Instance.Apps.Where(a => ShortcutRules.AppKey(a.ExePath) == key).SelectMany(a => a.Windows).FirstOrDefault();
            if (!w.Running)
            {
                if (window == null) continue;
                w.Running = true;
                _tell(RuleTrigger.AppOpens, key);
                _ = Attach(key, w, (int)window.Pid);
            }
            else if (w.Process == null && window == null) _ = CheckEnd(key, w);   // Windows doesn't let us follow it (administrator): look when its windows go
        }
    }

    private async Task Attach(string key, Watched w, int pid)
    {
        var (_, process) = await Task.Run(() => Follow(key, pid));
        if (!Still(key, w)) { process?.Dispose(); return; }
        w.Process = process;
        Hear(key, w);
    }

    private void Hear(string key, Watched w)
    {
        if (w.Process is not { } p) return;
        p.Exited += (_, _) => Post(() => _ = CheckEnd(key, w));
        try { p.EnableRaisingEvents = true; }   // when it ended meanwhile, Exited comes now
        catch { p.Dispose(); w.Process = null; }
    }

    private async Task CheckEnd(string key, Watched w)
    {
        if (!Still(key, w) || !w.Running || w.Asking) return;
        w.Asking = true;
        try
        {
            w.Process?.Dispose();
            w.Process = null;
            await Task.Delay(1500);   // some start themselves again (updates), and windows of one app can belong to several processes
            var (runs, process) = await Task.Run(() => Follow(key, 0));
            if (!Still(key, w)) { process?.Dispose(); return; }
            if (runs) { w.Process = process; Hear(key, w); return; }
            w.Running = false;
        }
        finally { w.Asking = false; }
        _tell(RuleTrigger.AppQuits, key);
    }

    /// <summary>Is it running, and a process of it to follow: that one, or else the one that started first. Not on the UI thread.</summary>
    private static (bool Runs, Process Process) Follow(string key, int pid)
    {
        var all = Array.Empty<Process>();
        try
        {
            if (pid != 0) return (true, Process.GetProcessById(pid));
        }
        catch { }   // ended already
        try { all = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(key)); } catch { }
        static DateTime Started(Process p) { try { return p.StartTime; } catch { return DateTime.MaxValue; } }
        var chosen = all.MinBy(Started);
        foreach (var p in all) if (p != chosen) p.Dispose();
        return (chosen != null, chosen);
    }
}
