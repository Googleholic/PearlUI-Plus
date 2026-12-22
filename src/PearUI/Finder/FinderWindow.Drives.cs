using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// How the window lives with drives that are slow to answer. Everything it asks a drive goes through <see cref="Disk"/>, in the background:
/// the place is shown at once and filled in when the answer is there, and an answer for a place that was left meanwhile is thrown away.
/// </summary>
internal sealed partial class FinderWindow
{
    private const int Grace = 600;   // ms before the window says that it is waiting: an awake drive never gets there

    private const int DriveGrace = 150;   // the same for the cards of This PC, which can be shown one by one

    private volatile int _visit;     // goes up with every place that is gone to
    private string _waiting;         // said in place of the number of items
    private string _sidebarKey, _rootName;
    private bool _answersQueued;

    // ---------------------------------------------------------------- answers about the drives and the folders in the sidebar
    private void OnAnswers()
    {
        if (_answersQueued) return;   // they come in bursts
        _answersQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _answersQueued = false;
            if (_instance != this) return;
            if (SidebarKey() != _sidebarKey) BuildSidebarRows(ask: false);
            if (_rootName != null && _rootName != Drives.NameOf(Path.GetPathRoot(_path), ask: false)) BuildPathBar(ask: false);
            if (!_columns && _path == ThisPc && _shownPath == ThisPc) ShowDrives(_items, _list);
            foreach (var c in _cols) if (c.Loaded && c.Path == ThisPc) ShowDrives(c.Items, c.List);
        });
    }

    private void ShowDrives(BulkItems items, FinderList list)
    {
        var keep = list.SelectedItems.Cast<FinderItem>().Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool focused = list.IsKeyboardFocusWithin;
        Quietly(() =>
        {
            items.Refill(Drives.Items());
            list.Select(items.Where(i => keep.Contains(i.Path)));
        });
        if (focused && !list.IsKeyboardFocusWithin) FocusList(list);
        UpdatePreview();
        UpdateCount();
    }

    /// <summary>The drives the sidebar lists by themselves: not the ones without a disk in them, nor Google's.</summary>
    private static IEnumerable<Drives.Drive> SidebarDrives() => Drives.All.Where(d => !d.Google && (d.Waiting || d.Facts.Ready));

    /// <summary>What the sidebar shows that depends on the drives. The same again: nothing to draw.</summary>
    private static string SidebarKey()
    {
        static string State(string path) => path + "|" + Places.There(path) + Places.Waiting(path) + Places.Late(path);
        return string.Join("\n", CloudFolders.Shown().Select(f => f.Name + "|" + State(f.Path)).Prepend(State(CloudFolders.Personal() ?? ""))
            .Concat(Drives.Google().Select(g => g.Name + "|" + g.Drive.Facts.Inside + g.Drive.Late))
            .Concat(SidebarDrives().Select(d => d.Name + "|" + d.Facts?.Type + d.Waiting + d.Late)));
    }

    /// <summary>The row just added is for a drive that has not answered: it is there, but dimmed, and says why.</summary>
    private void Dim(string place, bool waiting, bool late)
    {
        if (!waiting) return;
        var row = _sidebarRows[^1].Row;
        row.Child.Opacity = 0.45;
        row.ToolTip = Disk.Waiting(place, late);
    }

    // ---------------------------------------------------------------- is it there?
    private sealed record Place(string Path, List<string> History, int At);

    /// <summary>
    /// The window is there already. When the folder turns out not to be, it goes back to where it was; a file is opened instead.
    /// </summary>
    private async void Check(string path, int visit, Place was)
    {
        int kind;
        try { kind = await Disk.Ask(path, () => Directory.Exists(path) ? 1 : File.Exists(path) ? 2 : 0, () => visit == _visit); } catch { return; }
        if (visit != _visit || _instance != this || kind == 1) return;
        if (Same(_path, path))
        {
            _history.Clear();
            _history.AddRange(was.History);
            _at = was.At;
            if (_history.Count > 0) Show(was.Path);
            else NavigateTo(Same(path, NewTabPath) ? ThisPc : NewTabPath);   // the first folder of a new window
        }
        if (kind == 2) OpenFile(path);
    }

    /// <summary>The folder of a tab can go away while another tab is in front.</summary>
    private async void CheckTab(string path, int visit)
    {
        bool there;
        try { there = await Disk.Ask(path, () => CloudFiles.OnCloudDrive(path) || Directory.Exists(path), () => visit == _visit); } catch { return; }
        if (visit == _visit && _instance == this && !there && Same(_path, path)) Show(ThisPc);
    }

    /// <summary>For what is done by code that asks the drive on the UI thread: first the drive has to show that it is awake.</summary>
    private async void WhenAwake(string path, Action act)
    {
        var answer = Disk.Ask(path, () => { try { File.GetAttributes(path); } catch { } return true; });
        if (!await Disk.Within(answer)) { _countText.Text = Disk.Waiting(Disk.PlaceOf(path), late: true); return; }
        if (_instance == this) act();
    }

    /// <summary>Opens a file with its program. Windows may have to fetch it from the cloud first.</summary>
    private async void OpenFile(string path)
    {
        string error = null;
        await Task.Factory.StartNew(() =>
        {
            try { using var started = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }); }
            catch (Exception ex) { error = ex.Message; }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (error == null) return;
        string text = Loc.F("Couldn't open \"{0}\".\n\n{1}", path, error);
        if (_instance == this) MessageBox.Show(this, text, "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(text, "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ---------------------------------------------------------------- reading a place
    /// <summary>What is in a place, drive by drive. Null when the folder is not there.</summary>
    private static List<(string Path, Func<List<FinderItem>> Read)> PartsOf(string path, bool hidden, FolderWatch watch, Func<bool> wanted)
    {
        if (path == TrashPath)
            return System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value is { } sid
                ? Environment.GetLogicalDrives().Select(root => (root, (Func<List<FinderItem>>)(() => ReadTrash(root, sid)))).ToList() : new();
        if (FinderTags.TagOf(path) is var tag and >= 0)
            return FinderTags.With(tag).GroupBy(Disk.PlaceOf, StringComparer.OrdinalIgnoreCase)
                .Select(files => (files.Key, (Func<List<FinderItem>>)(() => ReadFiles(files)))).ToList();
        return new()
        {
            (path, () =>
            {
                if (!Directory.Exists(path)) return null;
                watch?.Reading();
                return ReadFolder(path, hidden, wanted);
            }),
        };
    }

    /// <summary>Reads a place in the background. When that takes a while, <paramref name="soFar"/> gets what there is and what to say.</summary>
    /// <param name="wanted">Called on any thread: false once the window shows something else.</param>
    private static async Task<List<FinderItem>> ReadPlace(string path, bool hidden, FolderWatch watch, Func<bool> wanted, Action<List<FinderItem>, string> soFar)
    {
        if (path == ThisPc)
        {
            await Disk.Within(Drives.Refresh(), DriveGrace);   // the drives that take longer have their cards filled in by OnAnswers
            return Drives.Items();
        }
        var parts = PartsOf(path, hidden, watch, wanted);
        var reads = parts.Select(p => Disk.Ask(p.Path, p.Read, wanted)).ToList();
        var all = Task.WhenAll(reads);
        if (!await Disk.Within(all, Grace))
        {
            var limit = Task.Delay(Disk.Patience);
            while (true)
            {
                if (!wanted()) return null;
                var open = Enumerable.Range(0, reads.Count).Where(i => !reads[i].IsCompleted).ToList();
                if (open.Count == 0) break;
                bool late = limit.IsCompleted;
                soFar(Together(reads), Disk.Waiting(Disk.PlaceOf(parts[open[0]].Path), late));
                var next = open.Select(i => (Task)reads[i]);
                await Task.WhenAny(late ? next : next.Append(limit));
            }
        }
        if (reads.Count == 1) return await reads[0];
        try { await all; } catch { }   // one drive's part went wrong: the others are shown
        return Together(reads);
    }

    private static List<FinderItem> Together(List<Task<List<FinderItem>>> reads) =>
        reads.Where(r => r.IsCompletedSuccessfully && r.Result != null).SelectMany(r => r.Result).ToList();
}
