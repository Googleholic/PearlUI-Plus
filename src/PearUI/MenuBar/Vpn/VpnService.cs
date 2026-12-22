using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using PearUI.Core;

namespace PearUI.MenuBar.Vpn;

/// <summary>
/// The state of Private Internet Access for every bar and the card, and the pause. "piactl monitor" says when the state changes, so nothing is
/// asked in between. The end of a pause is on the disk before the VPN is disconnected; see <see cref="VpnPause"/>. UI thread.
/// </summary>
internal sealed class VpnService
{
    public static VpnService Instance { get; } = new();

    private sealed class SavedPause { public DateTimeOffset Until { get; set; } }

    private static string PauseFile => Path.Combine(SettingsStore.Folder, "vpn-pause.json");

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _again = new(), _pauseLook = new();
    private readonly VpnPause _pause = new();
    private Process _monitor, _later;
    private DateTime _monitorSince;
    private int _ended;
    private bool _started, _looking;

    public event Action Changed;

    private VpnService()
    {
        _again.Tick += (_, _) => { _again.Stop(); Follow(); };
        _pauseLook.Tick += (_, _) => _ = LookAtPauseAsync();
    }

    /// <summary>The item is wanted, and PIA is there.</summary>
    public bool On => PiaCli.Installed && SettingsStore.Current.MenuBarShowVpn;
    public VpnState State { get; private set; }
    public DateTimeOffset? PausedUntil => _pause.Until;
    public string Region { get; private set; } = "";
    public string Address { get; private set; } = "";
    /// <summary>What went wrong last; null when nothing did.</summary>
    public string Problem { get; private set; }

    public void Start()
    {
        if (_started || !PiaCli.Installed) return;
        _started = true;
        SettingsStore.Changed += Apply;
        if (Application.Current != null) Application.Current.Exit += (_, _) => { if (_pause.On) PiaCli.ConnectAndLeave(); };
        FindPause();
        Apply();
    }

    private void Apply()
    {
        Follow();
        Tell();
    }

    private void Tell() => Changed?.Invoke();

    // ---------------------------------------------------------------- the state
    /// <summary>Runs the monitor while the item is on or a pause is, and only then.</summary>
    private void Follow()
    {
        bool want = On || _pause.On;
        if (want == (_monitor != null)) return;
        _again.Stop();
        if (!want)
        {
            var old = _monitor;
            _monitor = null;
            State = VpnState.Unknown;
            try { old.Kill(); } catch { }   // it may have ended by itself
            old.Dispose();
            return;
        }
        Process mine = null;
        // Both wait until this method is done, so they see which process is the one followed now.
        mine = PiaCli.Monitor("connectionstate",
            text => _ui.BeginInvoke(() => { if (mine != null && mine == _monitor) Heard(VpnText.State(text)); }),
            () => _ui.BeginInvoke(() => { if (mine != null && mine == _monitor) Ended(); }));
        _monitorSince = DateTime.UtcNow;
        _monitor = mine;
        if (mine == null) TryAgain();
    }

    private void Ended()
    {
        _monitor.Dispose();
        _monitor = null;
        if (DateTime.UtcNow - _monitorSince > TimeSpan.FromMinutes(2)) _ended = 0;
        Heard(VpnState.Unknown);
        TryAgain();
    }

    private void TryAgain()
    {
        _again.Interval = VpnText.Restart(++_ended);
        _again.Start();
    }

    private void Heard(VpnState state)
    {
        if (state == State) return;
        State = state;
        if (state == VpnState.Connected) Problem = null;
        Tell();
        if (_pause.On) _ = LookAtPauseAsync();
    }

    /// <summary>The region and the address, for the card.</summary>
    public async Task ReadDetailsAsync()
    {
        bool on = State == VpnState.Connected;
        string region = await PiaCli.RunAsync("get", "region"), address = await PiaCli.RunAsync("get", on ? "vpnip" : "pubip");
        if (on != (State == VpnState.Connected)) return;   // it changed meanwhile, and is being read again
        Region = VpnText.Region(region);
        Address = VpnText.Address(address);
        Tell();
    }

    // ---------------------------------------------------------------- what the user asks for
    public async Task ConnectAsync()
    {
        if (_pause.On) { _pause.EndNow(DateTimeOffset.UtcNow); SavePause(); await LookAtPauseAsync(); return; }
        await AskToConnectAsync();
    }

    /// <summary>Off until the user connects again. Ends a pause: this is what they want now.</summary>
    public async Task DisconnectAsync()
    {
        EndPause();
        Problem = await PiaCli.RunAsync("disconnect") == null ? "Private Internet Access did not answer." : null;
        Tell();
    }

    public async Task PauseAsync()
    {
        if (State != VpnState.Connected || _pause.On) return;
        _pause.Begin(DateTimeOffset.UtcNow);
        // Both ways back have to be there before the VPN goes off.
        if (!SavePause() || (_later = PiaCli.ConnectLater(VpnPause.Length + TimeSpan.FromMinutes(1), PauseFile)) == null)
        {
            EndPause();
            Problem = "The pause could not be saved, so the VPN stays on.";
            Tell();
            return;
        }
        Problem = null;
        PlanLook();
        Tell();
        if (await PiaCli.RunAsync("disconnect") != null || !_pause.On) return;
        Problem = "Private Internet Access did not answer.";
        _pause.EndNow(DateTimeOffset.UtcNow);
        SavePause();
        await LookAtPauseAsync();
        Tell();
    }

    private async Task AskToConnectAsync()
    {
        bool client = PiaCli.ClientRunning;
        if (!client) PiaCli.OpenClient();   // the command does nothing without it
        string answer = await PiaCli.RunAsync("connect");
        Problem = answer == null && client ? "Private Internet Access did not answer." : null;
        Tell();
    }

    // ---------------------------------------------------------------- the pause
    private async Task LookAtPauseAsync()
    {
        if (_looking) return;
        _looking = true;
        try
        {
            _pauseLook.Stop();
            var state = State;
            if (state == VpnState.Unknown && _pause.On) state = VpnText.State(await PiaCli.RunAsync("get", "connectionstate"));
            switch (_pause.Look(DateTimeOffset.UtcNow, state))
            {
                case PauseStep.Reconnect: await AskToConnectAsync(); break;
                case PauseStep.Over: EndPause(); Tell(); break;
            }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally
        {
            _looking = false;
            PlanLook();
        }
    }

    private void PlanLook()
    {
        _pauseLook.Stop();
        if (_pause.NextLook(DateTimeOffset.UtcNow) is not { } wait) return;
        _pauseLook.Interval = wait;
        _pauseLook.Start();
    }

    private void EndPause()
    {
        _pause.Clear();
        _pauseLook.Stop();
        try { File.Delete(PauseFile); File.Delete(SafeFile.BackupOf(PauseFile)); } catch (Exception quiet) { ErrorLog.Note(quiet); }
        try { _later?.Kill(entireProcessTree: true); } catch { }   // it is over by now, or finds no file
        _later?.Dispose();
        _later = null;
        Follow();
    }

    private bool SavePause()
    {
        if (_pause.Until is not { } until) return false;
        try { SafeFile.Write(PauseFile, JsonSerializer.Serialize(new SavedPause { Until = until })); return true; }
        catch (Exception quiet) { ErrorLog.Note(quiet); return false; }
    }

    /// <summary>PearUI ended during a pause. A file that cannot be read still says that there was one.</summary>
    private void FindPause()
    {
        if (!File.Exists(PauseFile)) return;
        var now = DateTimeOffset.UtcNow;
        var until = now;
        try { until = JsonSerializer.Deserialize<SavedPause>(File.ReadAllText(PauseFile))?.Until ?? now; } catch (Exception quiet) { ErrorLog.Note(quiet); }
        _pause.Resume(until, now);
        PlanLook();
    }
}
