using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>
/// The Claude sessions on this PC, from the small files Claude Code keeps about them. Windows says when one changes or its process ends;
/// nothing is asked on a timer. It only ever reads there. Use it on the UI thread.
/// </summary>
internal sealed class ClaudeSessionsService
{
    private const int Tries = 3;   // for a file that is just being written
    private static readonly TimeSpan Gather = TimeSpan.FromSeconds(1);

    public static ClaudeSessionsService Instance { get; } = new();

    private static string Folder => Path.Combine(ClaudeFiles.Folder, "sessions");

    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _look = new() { Interval = Gather };
    private readonly SessionTracker _tracker = new();
    private readonly Dictionary<int, Process> _processes = new();
    private FileSystemWatcher _files;
    private bool _on, _looking, _changedMeanwhile;
    private int _misread, _run;

    public event Action Changed;

    public IReadOnlyList<ClaudeSession> Sessions => _tracker.Sessions;
    public int Working => _tracker.Working;
    public bool AnyNeedsYou => _tracker.AnyNeedsYou && _tracker.Sessions.Any(NeedsYou);
    public bool NeedsYou(ClaudeSession session) => _tracker.NeedsYou(session.Pid) && !ClaudeMutes.Has(session);

    private readonly SessionBurst _burst = new();
    private readonly DispatcherTimer _tell = new();   // only while something waits to be told

    private ClaudeSessionsService()
    {
        _look.Tick += (_, _) => { _look.Stop(); _ = LookAsync(); };
        _tell.Tick += (_, _) => { _tell.Stop(); Tell(); };
    }

    public void Mute(ClaudeSession session, bool muted)
    {
        ClaudeMutes.Set(session, muted);
        Changed?.Invoke();
    }

    public void Start()
    {
        if (_on) return;
        _on = true;
        _run++;
        Watch();
        _ = LookAsync();
    }

    public void Stop()
    {
        if (!_on) return;
        _on = false;
        _look.Stop();
        _tell.Stop();
        _burst.Forget();
        _files?.Dispose();
        _files = null;
        foreach (var p in _processes.Values) p.Dispose();
        _processes.Clear();
        _tracker.Forget();
        Changed?.Invoke();
    }

    /// <summary>The card opened: a folder that was not there before is found now.</summary>
    public void CardOpened()
    {
        if (!_on || _files != null) return;
        Watch();
        if (_files != null) _ = LookAsync();
    }

    private void Watch()
    {
        FileSystemWatcher files = null;
        try
        {
            if (!Directory.Exists(Folder)) return;
            files = new FileSystemWatcher(Folder, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            files.Changed += (_, _) => Later();
            files.Created += (_, _) => Later();
            files.Deleted += (_, _) => Later();
            files.Renamed += (_, _) => Later();
            files.Error += (_, _) => Later();
            files.EnableRaisingEvents = true;
            _files = files;
        }
        catch (Exception quiet) { files?.Dispose(); ErrorLog.Note(quiet); }
    }

    /// <summary>From any thread. Whatever changes within a second is one look.</summary>
    private void Later() => _ui.BeginInvoke(Soon);

    private void Soon()
    {
        if (!_on) return;
        if (_looking) _changedMeanwhile = true;
        else if (!_look.IsEnabled) _look.Start();
    }

    private async Task LookAsync()
    {
        if (_looking) { _changedMeanwhile = true; return; }
        _looking = true;
        int run = _run;
        bool again = false;
        try
        {
            var (found, unread) = await Task.Run(() => (ClaudeSession.ReadAll(Folder, Runs, out var bad), bad));
            if (!_on || run != _run) { again = _on; return; }
            _misread = unread.Count == 0 ? 0 : _misread + 1;
            if (_misread is > 0 and < Tries)
            {
                found.AddRange(_tracker.Sessions.Where(s => unread.Contains(s.Pid)));   // as it was, until the file can be read
                again = true;
            }
            var news = _tracker.Look(found, DateTimeOffset.Now, out bool unsettled);
            again |= unsettled;
            FollowProcesses();
            ClaudeMutes.Keep(_tracker.Sessions);
            Changed?.Invoke();
            if (news.Count > 0) { _burst.Add(news); Tell(); }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally
        {
            _looking = false;
            if (again || _changedMeanwhile) Soon();
            _changedMeanwhile = false;
        }
    }

    /// <summary>A session that crashes leaves its file behind, so its process is what counts.</summary>
    private static bool Runs(ClaudeSession session)
    {
        long started;
        try
        {
            using var p = Process.GetProcessById(session.Pid);
            started = p.StartTime.ToFileTimeUtc();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }   // it is there, but run as someone else
        return session.Started == 0 || Math.Abs(started - session.Started) < TimeSpan.TicksPerSecond * 2;
    }

    private void FollowProcesses()
    {
        var now = _tracker.Sessions.Select(s => s.Pid).ToHashSet();
        foreach (int gone in _processes.Keys.Where(pid => !now.Contains(pid)).ToList()) { _processes[gone].Dispose(); _processes.Remove(gone); }
        foreach (int pid in now.Where(pid => !_processes.ContainsKey(pid)))
        {
            Process p = null;
            try
            {
                p = Process.GetProcessById(pid);
                p.Exited += (_, _) => Later();
                p.EnableRaisingEvents = true;
                _processes[pid] = p;
            }
            catch (ArgumentException) { Later(); }   // ended just now
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { p?.Dispose(); }   // can't be followed; its file still is
        }
    }

    /// <summary>One banner for a burst, in the place of the last one. Not over a game or in Focus, as with other apps' banners: the bar still shows it.</summary>
    private void Tell()
    {
        var now = DateTimeOffset.Now;
        if (_burst.Wait(now) is not { } wait) return;
        if (wait > TimeSpan.Zero)
        {
            _tell.Stop();
            _tell.Interval = wait;
            _tell.Start();
            return;
        }
        var news = _burst.Take(now, NeedsYou);
        if (news.Count == 0 || !SettingsStore.Current.ClaudeSessionBanners || SystemStatus.GetDoNotDisturb() || GameDetector.IsGameInFront()) return;
        int asking = news.Count(s => s.State == SessionState.Waiting);
        string title = news.Count == 1 ? Loc.T(asking > 0 ? "Claude needs you" : "Claude has finished")
            : asking > 0 ? Loc.F("Claude needs you ({0})", asking) : Loc.F("Claude has finished ({0})", news.Count);
        string body = news.Count > 1 ? string.Join(", ", news.Take(4).Select(s => s.Name)) + (news.Count > 4 ? "…" : "")
            : Loc.F(asking > 0 ? "{0} is waiting for your answer." : "{0} has stopped working.", news[0].Name);
        NotificationBanners.ShowInPlace("claude", title, body, asking > 0 || news.Count > 1 ? MenuBarWindow.ShowClaudeUsage : null);
    }

    /// <summary>Its mark goes, and its window comes to the front if it is clear which one that is.</summary>
    /// <returns>Whether there was a window.</returns>
    public bool Open(ClaudeSession session)
    {
        _tracker.Seen(session.Pid);
        Changed?.Invoke();
        try
        {
            if (!Runs(session)) return false;
            var windows = WindowTracker.Instance.WindowsOnAllDesktops().ToLookup(w => w.Window.Pid, w => w.Window.Hwnd);
            IntPtr window = SessionWindow.Find((uint)session.Pid, Win32.GetParentPid, Started, IsShell, windows);
            if (window == IntPtr.Zero) return false;
            Win32.ActivateWindow(window);
            return true;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return false; }
    }

    private static long Started(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.StartTime.ToFileTimeUtc(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
    }

    /// <summary>What Explorer or PearUI started has no window above it that would be the session's.</summary>
    private static bool IsShell(uint pid) =>
        pid == (uint)Environment.ProcessId || string.Equals(Path.GetFileName(Win32.GetProcessPath(pid)), "explorer.exe", StringComparison.OrdinalIgnoreCase);
}
