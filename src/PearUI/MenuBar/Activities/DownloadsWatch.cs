using System.IO;
using System.Runtime.InteropServices;
using PearUI.Core;
using Microsoft.Win32.SafeHandles;

namespace PearUI.MenuBar;

/// <summary>
/// Files a browser is writing in Downloads. Windows says when one appears or gets its real name; in between their size is read once a second.
/// Nothing in the file tells how big it will be, so the percentage is the browser's own, from its taskbar button (<see cref="TaskbarProgress"/>).
/// </summary>
internal sealed class DownloadsWatch : IActivitySource
{
    private static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<string, PartialDownload> _files = new(StringComparer.OrdinalIgnoreCase);   // full path
    private readonly Timer _tick;
    private FileSystemWatcher _watcher;
    private readonly string _given;
    private string _folder;
    private string _finished;
    private Activity _shown;

    /// <summary>A download is in the menu bar from here, so the browser's own progress need not be.</summary>
    public static bool Showing { get; private set; }

    /// <param name="folder">null: the user's Downloads.</param>
    public DownloadsWatch(string folder = null)
    {
        _given = folder;
        _tick = new Timer(_ => { try { Tick(); } catch (Exception quiet) { ErrorLog.Note(quiet); } });   // on this thread an error would end PearUI
    }

    public void Start()
    {
        lock (_gate) Watch();
        TaskbarProgress.BrowserMoved += LookAround;
    }

    /// <summary>Nothing when the folder is not there (yet): the next download looks again.</summary>
    private void Watch()
    {
        _folder = _given ?? DownloadsFolder.Path;
        if (!Directory.Exists(_folder)) return;
        _watcher = new FileSystemWatcher(_folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
        foreach (string x in PartialDownload.Extensions) _watcher.Filters.Add("*" + x);
        _watcher.Created += (_, e) => Noticed(e.FullPath);
        _watcher.Changed += (_, e) => Noticed(e.FullPath);
        _watcher.Renamed += (_, e) => Renamed(e.OldFullPath, e.FullPath);
        _watcher.Deleted += (_, e) => Gone(e.FullPath);
        _watcher.Error += (s, _) => Task.Delay(30000).ContinueWith(_ => { lock (_gate) if (s == _watcher) { Stop(); Start(); } });   // the drive went away
        _watcher.EnableRaisingEvents = true;
    }

    public void Stop()
    {
        TaskbarProgress.BrowserMoved -= LookAround;
        lock (_gate)
        {
            _watcher?.Dispose();
            _watcher = null;
            _files.Clear();
            _tick.Change(Timeout.Infinite, Timeout.Infinite);
            _shown?.Drop();
            _shown = null;
            Showing = false;
        }
    }

    /// <summary>A browser is downloading: one that was paused for long, and forgotten here, may have gone on.</summary>
    private void LookAround()
    {
        lock (_gate)
        {
            if (_files.Count > 0) return;
            try
            {
                if (_watcher == null || _folder != (_given ?? DownloadsFolder.Path))   // it was missing, or has been moved
                {
                    _watcher?.Dispose();
                    _watcher = null;
                    Watch();
                    if (_watcher == null) return;
                }
                foreach (string f in Directory.EnumerateFiles(_folder, "*.*").Where(PartialDownload.IsPartial)) Noticed(f);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        }
    }

    private void Noticed(string path)
    {
        if (!PartialDownload.IsPartial(path)) return;
        lock (_gate)
        {
            if (_watcher == null || _files.ContainsKey(path)) return;
            _files[path] = new();
            if (_files.Count == 1) _tick.Change(0, 1000);
        }
    }

    private void Renamed(string from, string to)
    {
        lock (_gate)
        {
            if (!_files.Remove(from, out var file)) { Noticed(to); return; }
            if (PartialDownload.IsPartial(to)) { _files[to] = file; return; }   // the browser settled on a name
            if (file.Started) _finished = to;
            Show();
        }
    }

    private void Gone(string path)
    {
        lock (_gate) if (_files.Remove(path)) Show();
    }

    private void Tick()
    {
        if (FullScreenGuard.IsFullScreenAppActive()) return;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            foreach (var (path, file) in _files.ToList())
            {
                if (SizeOf(path) is long size) file.Add(size, now);
                else if (!File.Exists(path)) _files.Remove(path);
                if (file.Quiet(now) > (file.Started ? GiveUp : TimeSpan.FromSeconds(30))) _files.Remove(path);   // a leftover, or paused for long
            }
            Show();
        }
    }

    private void Show()
    {
        var now = DateTime.UtcNow;
        if (_files.Count == 0) _tick.Change(Timeout.Infinite, Timeout.Infinite);
        var going = _files.Where(f => f.Value.Started).ToList();
        if (going.Count == 0)
        {
            string finished = _finished;
            if (_shown != null)
            {
                if (finished != null) { _shown.Report(Path.GetFileName(finished), 1, null); _shown.Done(Loc.T("Downloaded")); }
                else _shown.Drop();   // called off
            }
            (_shown, _finished, Showing) = (null, null, false);
            return;
        }

        string title = going.Count > 1 ? Loc.F("{0} downloads", going.Count) : PartialDownload.NameOf(Path.GetFileName(going[0].Key)) ?? Loc.T("Download");
        string detail = PartialDownload.Bytes(going.Sum(f => f.Value.Size));
        double speed = going.Sum(f => f.Value.Speed);
        detail += " · " + (going.All(f => f.Value.Quiet(now).TotalSeconds > 8) ? Loc.T("Waiting…") : PartialDownload.Bytes(speed) + "/s");
        string folder = _folder;
        _shown ??= Activities.Begin(title, "\uE896", open: () => Open(folder));
        _shown.Report(title, TaskbarProgress.BrowserFraction, detail);
        Showing = true;
    }

    private static void Open(string folder) => Launch.Open(folder);

    /// <summary>The size so far. The folder's own listing only catches up when the file is closed, so it has to be opened, without asking for
    /// its contents: that can't get in the browser's way.</summary>
    private static long? SizeOf(string path)
    {
        const uint ReadAttributes = 0x80, ShareAll = 7, OpenExisting = 3;
        using var h = CreateFile(path, ReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        return !h.IsInvalid && GetFileSizeEx(h, out long size) ? size : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool GetFileSizeEx(SafeFileHandle file, out long size);
}
