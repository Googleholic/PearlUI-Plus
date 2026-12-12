using PearUI.ControlCenter;

namespace PearUI.Workspaces;

/// <summary>The virtual desktops of Windows, as far as workspaces need them (a fake one in the tests).</summary>
public interface IDesktops
{
    /// <summary>The desktop in front; empty when Windows does not say.</summary>
    Guid Current { get; }
    IReadOnlyList<Guid> All { get; }
    Guid Of(IntPtr window);
    /// <summary>Makes a desktop and returns its id; empty when this Windows has no way to do that in the background.</summary>
    Guid Create(string name);
    /// <summary>The other way: makes one with the keyboard shortcut, which also goes there.</summary>
    void CreateAndGo();
    /// <summary>Shows a desktop, then gives <paramref name="bring"/> (or else its top window) the keyboard.</summary>
    bool Go(Guid desktop, IntPtr bring);
    bool MoveWindow(IntPtr window, Guid desktop);
    void Rename(Guid desktop, string from, string to);
    /// <summary>False: there is one wallpaper for whatever desktop is in front, and the id below is ignored.</summary>
    bool WallpaperPerDesktop { get; }
    /// <summary>The one picture Windows keeps for a desktop: empty when there is none, null when it does not answer.</summary>
    string GetWallpaper(Guid desktop);
    /// <summary>Gives a desktop one picture, on all its monitors.</summary>
    bool SetWallpaper(Guid desktop, string file);
    /// <summary>What each monitor shows now, on the desktop in front; null when Windows does not answer.</summary>
    IReadOnlyList<(string Monitor, string File)> Monitors();
    /// <summary>Gives each monitor its own picture, on the desktop in front.</summary>
    bool SetMonitors(IReadOnlyList<(string Monitor, string File)> pictures);
}

/// <summary>The rest of PearUI, as far as workspaces need it.</summary>
public interface IWorkspaceHost
{
    /// <summary>Windows' notifications are silenced.</summary>
    bool Quiet { get; set; }
    bool FileExists(string path);
    void OpenApps(FocusMode mode);
    /// <summary>Another workspace, or none, is in front: the Dock and the menu bar have to follow.</summary>
    void Changed();
    void Save();
    /// <summary>Runs something when a desktop that has just come to the front has surely been drawn.</summary>
    void Later(Action run);
}

/// <summary>What is kept in the settings file.</summary>
public interface IWorkspaceSettings
{
    bool WorkspacesEnabled { get; set; }
    List<FocusMode> FocusModes { get; set; }
    string ActiveFocus { get; set; }
    bool QuietBeforeFocus { get; set; }
    Dictionary<string, string> WallpapersBeforeWorkspaces { get; set; }
    List<Guid> DesktopsBeforeWorkspaces { get; set; }
}

/// <summary>
/// Workspaces, without anything that touches Windows. A workspace is in force while its desktop is in front, however you got there
/// (PearUI, Task View, Win+Ctrl+arrows), so everything follows from <see cref="Sync"/>. Desktops that belong to no workspace are left
/// alone, and nothing here ever closes a window or removes a desktop.
/// </summary>
public sealed class WorkspaceEngine
{
    private readonly IDesktops _desktops;
    private readonly IWorkspaceHost _host;
    private readonly Func<IWorkspaceSettings> _settings;

    private readonly HashSet<Guid> _made = new();              // desktops made just now, which Windows has yet to list
    private readonly HashSet<string> _opened = new();          // workspaces whose apps were opened since PearUI started
    private readonly Dictionary<string, string> _shown = new();   // desktop -> the wallpaper we gave it
    private readonly HashSet<string> _given = new(StringComparer.OrdinalIgnoreCase);      // every wallpaper we gave a desktop since PearUI started
    private readonly HashSet<string> _half = new();               // desktops whose monitors still wait for their own pictures
    private readonly HashSet<Guid> _unseen = new();               // desktops we made where nobody has been yet
    private Guid _settled;                                        // the desktop in front, once its own wallpaper must be on the screen
    private int _arrivals;
    private FocusMode _openOnArrival, _claim;
    private HashSet<Guid> _beforeClaim;
    private Guid _last, _cameFrom;
    private FocusMode _told;
    private bool _synced, _stopped, _toldInUse;

    public WorkspaceEngine(IDesktops desktops, IWorkspaceHost host, Func<IWorkspaceSettings> settings)
    {
        _desktops = desktops;
        _host = host;
        _settings = settings;
    }

    private IWorkspaceSettings S => _settings();
    private List<FocusMode> Modes => S.FocusModes ??= new();

    /// <summary>The workspace whose desktop is in front, or null.</summary>
    public FocusMode Here => S.WorkspacesEnabled && !_stopped ? OwnerOf(_desktops.Current) : null;

    /// <summary>The mode that is on. One that silences ends when notifications are turned back on, wherever that was done.</summary>
    public FocusMode Active => Modes.FirstOrDefault(m => m.Id == S.ActiveFocus) is { } m && (!m.Silence || _host.Quiet) ? m : null;

    /// <summary>A workspace has been used at least once: until then nothing of them shows.</summary>
    public bool InUse => S.WorkspacesEnabled && Modes.Any(m => m.OwnDesktop && m.DesktopId != Guid.Empty);

    public FocusMode OwnerOf(Guid desktop) => desktop == Guid.Empty ? null : Modes.FirstOrDefault(m => m.OwnDesktop && m.DesktopId == desktop);

    public bool IsWorkspace(FocusMode m) => S.WorkspacesEnabled && m.OwnDesktop;

    private bool Exists(Guid id) => id != Guid.Empty && (_made.Contains(id) || _desktops.All.Contains(id));

    // ---------------------------------------------------------------- following the desktop in front
    public void Start()
    {
        _settled = _desktops.Current;
        Sync();
    }

    /// <summary>Another desktop came to the front, or the list of desktops changed.</summary>
    public void DesktopChanged()
    {
        Guid now = _desktops.Current;
        if (now != _last)
        {
            if (_last != Guid.Empty) _cameFrom = _last;
            _last = now;
            // For a moment the monitors still show the desktop you came from.
            _settled = Guid.Empty;
            int arrival = ++_arrivals;
            _host.Later(() =>
            {
                if (_stopped || arrival != _arrivals || _desktops.Current != now) return;
                _settled = now;
                _unseen.Remove(now);
                SyncWallpapers();
            });
            if (_claim != null)
            {
                // The desktop made with the keyboard shortcut is the one that was not there before.
                if (now != Guid.Empty && !_beforeClaim.Contains(now)) { _claim.DesktopId = now; _host.Save(); }
                _claim = null;
            }
        }
        _made.ExceptWith(_desktops.All);
        Sync();
    }

    /// <summary>Makes everything agree with the desktop in front and the settings. Does nothing when it already does.</summary>
    public void Sync()
    {
        if (_stopped) return;
        if (_last == Guid.Empty) _last = _desktops.Current;

        var here = Here;
        // Only on the way in or out: a plain focus mode turned on inside a workspace stays.
        if (S.WorkspacesEnabled && (here != _told || !_synced))
        {
            var on = Modes.FirstOrDefault(m => m.Id == S.ActiveFocus);
            if (here != null && here != on) Switch(here);
            else if (here == null && on is { OwnDesktop: true }) Switch(null);
        }
        _synced = true;
        SyncWallpapers();
        Tell(here);   // the one this was about: when the desktop changed again meanwhile, the next call has to see the difference
        if (_openOnArrival != null && _openOnArrival == here)
        {
            _openOnArrival = null;
            _host.OpenApps(here);
        }
    }

    /// <summary>The shortcuts come and go with <see cref="InUse"/>, the Dock and the menu bar follow <see cref="Here"/>.</summary>
    private void Tell(FocusMode here)
    {
        if (here == _told && InUse == _toldInUse) return;
        _told = here;
        _toldInUse = InUse;
        _host.Changed();
    }

    /// <summary>Turns a mode on (null: the one that is on off), with its notifications. What was set before the first one comes back at the end.</summary>
    private void Switch(FocusMode next)
    {
        var was = Active;
        bool quiet = _host.Quiet;
        if (was == null && next != null) S.QuietBeforeFocus = quiet;
        bool want = next == null ? (was is { Silence: true } ? S.QuietBeforeFocus : quiet)
            : next.Silence || quiet && S.QuietBeforeFocus;
        S.ActiveFocus = next?.Id;
        _host.Save();
        if (want != quiet) _host.Quiet = want;
    }

    // ---------------------------------------------------------------- what the user asks for
    /// <summary>
    /// Goes to a workspace, making its desktop if there is none (any more), and opens its apps the first time. A mode without a
    /// desktop is just turned on. False when Windows would not do it.
    /// </summary>
    public bool Go(FocusMode mode, IntPtr bring = default)
    {
        if (!IsWorkspace(mode))
        {
            // A workspace's own focus ends with its desktop; here only another plain mode can be on.
            Switch(mode);
            _host.OpenApps(mode);
            return true;
        }
        if (!EnsureDesktop(mode))
        {
            _claim = mode;
            _beforeClaim = _desktops.All.ToHashSet();
            if (_opened.Add(mode.Id)) _openOnArrival = mode;
            _desktops.CreateAndGo();
            return true;
        }
        _openOnArrival = _opened.Add(mode.Id) ? mode : null;
        if (_desktops.Current == mode.DesktopId) { Sync(); return true; }
        if (_desktops.Go(mode.DesktopId, bring)) return true;
        if (_openOnArrival != null) { _openOnArrival = null; _opened.Remove(mode.Id); }
        return false;
    }

    /// <summary>Turns a mode off: from a workspace that means back to the desktop you came from.</summary>
    public void Leave(FocusMode mode)
    {
        if (mode != Here) { if (mode == Active) Switch(null); return; }
        Guid to = _cameFrom != _desktops.Current && Exists(_cameFrom) ? _cameFrom
            : _desktops.All.FirstOrDefault(d => OwnerOf(d) == null);
        if (to == Guid.Empty) to = _desktops.All.FirstOrDefault(d => d != _desktops.Current);
        if (to != Guid.Empty) _desktops.Go(to, IntPtr.Zero);
    }

    /// <summary>Notifications only: ends the mode without going anywhere ("Do Not Disturb" in the menu).</summary>
    public void EndFocus() { if (Active != null) Switch(null); }

    /// <summary>Moves a window to a workspace and goes there with it, like Win+Shift+3 does for desktop 3.</summary>
    public bool MoveWindow(IntPtr window, FocusMode mode)
    {
        if (window == IntPtr.Zero || !IsWorkspace(mode) || !EnsureDesktop(mode)) return false;
        if (_desktops.Of(window) != mode.DesktopId && !_desktops.MoveWindow(window, mode.DesktopId)) return false;
        return Go(mode, window);
    }

    private bool EnsureDesktop(FocusMode mode)
    {
        if (Exists(mode.DesktopId)) return true;
        Guid id = _desktops.Create(mode.Name);
        if (id == Guid.Empty) return false;
        _made.Add(id);
        _unseen.Add(id);
        mode.DesktopId = id;
        _opened.Remove(mode.Id);
        _host.Save();
        SyncWallpapers();      // before you get there, so the old picture is never seen
        Tell(Here);
        return true;
    }

    /// <summary>A window has just opened: the workspace its app always opens in, if that is another desktop. Workspaces without a desktop yet claim nothing.</summary>
    public FocusMode HomeFor(IntPtr window, Func<string, bool> isApp)
    {
        if (!S.WorkspacesEnabled || _stopped) return null;
        var homes = Modes.Where(m => m.OwnDesktop && Exists(m.DesktopId) && m.Always?.Any(isApp) == true).ToList();
        if (homes.Count == 0) return null;
        Guid on = _desktops.Of(window);
        return on == Guid.Empty || homes.Any(m => m.DesktopId == on) ? null : homes[0];
    }

    /// <summary>Some workspace wants to know about new windows.</summary>
    public bool WatchesWindows => S.WorkspacesEnabled && !_stopped && Modes.Any(m => m.OwnDesktop && m.DesktopId != Guid.Empty && m.Always?.Count > 0);

    // ---------------------------------------------------------------- changes to the workspaces themselves
    /// <summary>After the editor: <paramref name="oldName"/> renames the desktop along, unless the user called it something else in Windows.</summary>
    public void Edited(FocusMode mode, string oldName)
    {
        // A desktop can only be one workspace's: the last one that asks for it gets it.
        foreach (var other in Modes) if (other != mode && mode.DesktopId != Guid.Empty && other.DesktopId == mode.DesktopId) other.DesktopId = Guid.Empty;
        if (mode.OwnDesktop && Exists(mode.DesktopId) && !string.IsNullOrEmpty(oldName) && oldName != mode.Name) _desktops.Rename(mode.DesktopId, oldName, mode.Name);
        // Its notifications, if it is on now.
        if (Active == mode || S.ActiveFocus == mode.Id)
        {
            bool quiet = _host.Quiet, want = mode.Silence || quiet && S.QuietBeforeFocus;
            if (want != quiet) _host.Quiet = want;
        }
        Refresh();
    }

    /// <summary>Forgets a workspace. Its desktop and windows stay, as an ordinary desktop.</summary>
    public void Remove(FocusMode mode)
    {
        if (S.ActiveFocus == mode.Id) Switch(null);
        Modes.Remove(mode);
        Refresh();
    }

    public void SetEnabled(bool on)
    {
        if (S.WorkspacesEnabled == on) return;
        if (!on && Here != null) Switch(null);
        S.WorkspacesEnabled = on;
        Refresh();
    }

    private void Refresh()
    {
        _host.Save();
        var told = (_told, _toldInUse);
        Sync();
        if (told == (_told, _toldInUse)) _host.Changed();       // icon, name or Dock apps may be different even when the workspace is the same
    }

    /// <summary>PearUI quits: the notifications and wallpapers are what they were before. The next start puts the workspace back.</summary>
    public void Stop()
    {
        if (_stopped) return;
        if (Here != null && S.ActiveFocus == Here.Id) Switch(null);
        _stopped = true;
        SyncWallpapers();
    }

    // ---------------------------------------------------------------- wallpaper
    // Windows keeps one picture per desktop. Two monitors with different pictures can only be read, and put back, while their desktop
    // is in front. So with several monitors a desktop gets its workspace's picture once it has been seen, and a note of different
    // pictures is kept until they could be put back one by one.
    private void SyncWallpapers()
    {
        var before = S.WallpapersBeforeWorkspaces ??= new();
        if (before.Count == 0 && !Modes.Any(m => !string.IsNullOrEmpty(m.Wallpaper))) return;      // the usual case: leave Windows alone
        bool each = _desktops.WallpaperPerDesktop;
        var want = new Dictionary<string, string>();
        if (S.WorkspacesEnabled && !_stopped)
            foreach (var m in each ? Modes.Where(m => m.OwnDesktop && Exists(m.DesktopId)) : Here is { } here ? new[] { here } : Array.Empty<FocusMode>())
                if (!string.IsNullOrEmpty(m.Wallpaper) && _host.FileExists(m.Wallpaper)) want.TryAdd(each ? m.DesktopId.ToString() : "", m.Wallpaper);

        foreach (var key in before.Keys.Where(k => !want.ContainsKey(k)).ToList())
        {
            // An empty desktop list means Windows did not answer, not that the desktop is gone: keep it for later.
            if (key != "" && _desktops.All.Count == 0) continue;
            _shown.Remove(key);
            if (!PutBack(key, before[key])) continue;      // Explorer is busy or gone, or the desktop is not in front: again next time
            before.Remove(key);
            _half.Remove(key);
            _host.Save();
        }
        foreach (var (key, file) in want)
        {
            // Once is enough: if the user picks another picture in Windows meanwhile, that one stays.
            if (_shown.TryGetValue(key, out var shown) && shown == file) continue;
            Guid id = key == "" ? Guid.Empty : Guid.Parse(key);
            if (!before.ContainsKey(key))
            {
                if ((key == "" ? Join(_desktops.Monitors()) : Original(id)) is not { } original) continue;      // not known yet: don't replace what can't be put back
                if (before.Count == 0)
                {
                    var old = S.DesktopsBeforeWorkspaces ?? new();
                    S.DesktopsBeforeWorkspaces = _desktops.All.Where(d => old.Contains(d) || !IsOurs(_desktops.GetWallpaper(d) ?? "")).ToList();
                }
                before[key] = original;
                _host.Save();          // first the note, then the change
            }
            if (!_desktops.SetWallpaper(id, file)) continue;
            _shown[key] = file;
            _given.Add(file);
            _half.Remove(key);
        }
    }

    /// <summary>True when the note is no longer needed.</summary>
    private bool PutBack(string key, string note)
    {
        Guid id = key == "" ? Guid.Empty : Guid.TryParse(key, out var g) ? g : Guid.Empty;
        if (key != "" && !Exists(id)) return true;
        var monitors = Split(note);
        if (key == "") return monitors == null ? _desktops.SetWallpaper(id, note) : _desktops.SetMonitors(monitors);
        if (monitors == null) return _desktops.SetWallpaper(id, note);

        string first = monitors[0].File;
        if (id == _settled && id == _desktops.Current)
        {
            if (_half.Contains(key))
            {
                if (_desktops.GetWallpaper(id) is not { } now) return false;
                if (!Same(now, first)) return true;      // the user picked another one since
            }
            return _desktops.SetMonitors(monitors);
        }
        // Until you get there: the first monitor's picture on all of them, rather than the workspace's.
        if (!_half.Contains(key) && _desktops.SetWallpaper(id, first)) _half.Add(key);
        return false;
    }

    /// <summary>What a desktop we have not touched looks like, as it goes in the note. Null when that can't be told (yet).</summary>
    private string Original(Guid id)
    {
        if (_desktops.GetWallpaper(id) is not { } record || _desktops.Monitors() is not { Count: > 0 } monitors) return null;
        // A new desktop can start with the picture of the one it was made from, which may be a workspace's. One that was there before can't.
        bool own = S.DesktopsBeforeWorkspaces?.Contains(id) == true;
        bool good = record != "" && (own || !IsOurs(record));
        if (_unseen.Contains(id)) return good ? record : Plain(id);      // nobody has chosen anything for it yet
        if (monitors.Count == 1 && record != "" && (!good || _host.FileExists(record))) return good ? record : Plain(id);

        if (id != _settled || id != _desktops.Current) return null;
        string instead = good ? record : null;
        var found = new List<(string, string)>();
        foreach (var (monitor, file) in monitors)
        {
            string use = !IsOurs(file) || own && Same(file, record) ? file : instead ??= Plain(id);
            if (use == null) return null;
            found.Add((monitor, use));
        }
        return Join(found);
    }

    /// <summary>The user's own picture for a desktop that has none: that of the desktop it was made from, or else of any other.</summary>
    private string Plain(Guid id)
    {
        var before = S.WallpapersBeforeWorkspaces;
        foreach (Guid from in new[] { _desktops.Current, _cameFrom })
        {
            if (from == id || from == Guid.Empty) continue;
            if (before.TryGetValue(from.ToString(), out var note)) return First(note);
            if (_desktops.GetWallpaper(from) is { Length: > 0 } record && (!IsOurs(record) || S.DesktopsBeforeWorkspaces?.Contains(from) == true)) return record;
        }
        return before.Values.Select(First).FirstOrDefault(f => f != "");
    }

    /// <summary>A workspace's picture that is or was on some desktop because we put it there.</summary>
    private bool IsOurs(string file) => file != "" && (_given.Contains(file)
        || Modes.Any(m => Same(m.Wallpaper, file) && S.WallpapersBeforeWorkspaces.ContainsKey(m.DesktopId.ToString())));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string First(string note) => Split(note)?[0].File ?? note;

    // A note is one file, or "monitor|file" lines when the monitors differ ('|' can't be in a path).
    private static string Join(IReadOnlyList<(string Monitor, string File)> monitors) =>
        monitors is not { Count: > 0 } ? null
        : monitors.All(m => Same(m.File, monitors[0].File)) ? monitors[0].File
        : string.Join("\n", monitors.Select(m => m.Monitor + "|" + m.File));

    private static List<(string Monitor, string File)> Split(string note) =>
        !note.Contains('|') ? null : note.Split('\n').Select(l => (l[..l.LastIndexOf('|')], l[(l.LastIndexOf('|') + 1)..])).ToList();
}
