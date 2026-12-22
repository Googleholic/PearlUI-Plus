using System.IO;
using PearUI.Core;
using PearUI.Finder;

namespace PearUI.Launcher;

/// <summary>
/// Files for search. The user's folder comes from the Windows Search index, and so does every drive that index covers in full; the other fixed
/// drives and cloud folders have an index of our own (<see cref="FileIndex"/>). For the UI thread, except <see cref="Find"/>.
/// </summary>
internal static class FileSearch
{
    /// <summary>One line in Settings.</summary>
    public sealed record Place(string Path, string Name, FileIndex Own, bool Windows, bool On);

    /// <summary>More than fits on the screen: the list scrolls.</summary>
    public const int Most = 24;
    /// <summary>Building starts this long after PearUI does, or when search is first opened.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(90);

    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string WindowsDrive = Path.GetPathRoot(Environment.SystemDirectory);

    private static readonly Dictionary<string, FileIndex> Own = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> Covered = new(StringComparer.OrdinalIgnoreCase);
    // What Find goes by: replaced as a whole, so another thread can use it.
    private static volatile FileIndex[] _own = Array.Empty<FileIndex>();
    private static volatile string[] _windows = Array.Empty<string>();
    private static List<Place> _places = new();
    private static string[] _leaveAlone = Array.Empty<string>();
    private static bool _started, _awake, _updating, _again;

    private static AppSettings S => SettingsStore.Current;

    public static IReadOnlyList<Place> Places => _places;

    /// <summary>A place came or went, or its index is ready. On the UI thread.</summary>
    public static event Action Changed;

    /// <summary>Call when PearUI starts. Nothing is read yet.</summary>
    public static async void Start()
    {
        if (_started) return;
        _started = true;
        SettingsStore.Changed += Soon;
        Drives.Changed += Update;
        Finder.Places.Changed += Update;
        await Task.Delay(Settle);
        Wake();
    }

    private static void Soon() => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Update());

    /// <summary>Search or its settings are open: get ready now, and catch up with a drive whose changes were missed.</summary>
    public static void Wake()
    {
        if (!S.LauncherSearchFiles) return;
        if (_awake) { foreach (var i in _own) i.Refresh(); return; }
        _awake = true;
        CloudFolders.Look();
        _ = Drives.Refresh();
        Update();
    }

    /// <summary>Which places there are, and who knows their files.</summary>
    private static async void Update()
    {
        if (!_awake) return;
        if (_updating) { _again = true; return; }
        _updating = true;
        try
        {
            do
            {
                _again = false;
                var found = Look();
                foreach (var (path, _) in found.Where(f => !Covered.ContainsKey(f.Path) && !IsHome(f.Path)))
                {
                    var asked = Task.Run(() => WindowsIndex.Covers(path));
                    if (await Disk.Within(asked)) Covered[path] = await asked;   // no answer: our own index then, and it is asked again another time
                }
                Arrange(found);
            }
            while (_again);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { _updating = false; }
    }

    private static bool IsHome(string path) => string.Equals(path, Home, StringComparison.OrdinalIgnoreCase);

    private static List<(string Path, string Name)> Look()
    {
        var found = new List<(string Path, string Name)> { (Home, Loc.T("Your user folder")) };
        foreach (var d in Drives.All)
        {
            if (string.Equals(d.Root, WindowsDrive, StringComparison.OrdinalIgnoreCase)) continue;
            // One that is only slow to answer stays as it is.
            if (d.Facts is { Ready: true, Type: DriveType.Fixed }) found.Add((d.Root, d.Name));
        }
        foreach (var (name, path) in CloudFolders.Shown().Select(f => (f.Name, f.Path)).Append(("OneDrive", CloudFolders.Personal())))
            if (!string.IsNullOrEmpty(path) && Finder.Places.There(path) == true && !found.Skip(1).Any(f => Inside(path, f.Path))) found.Add((path.TrimEnd('\\'), name));
        return found;
    }

    private static bool Inside(string path, string folder) => path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(path.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static void Arrange(List<(string Path, string Name)> found)
    {
        var off = (S.SearchPlacesOff ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var alone = (S.SearchLeaveAlone ?? new()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().TrimEnd('\\')).ToArray();
        bool all = !alone.SequenceEqual(_leaveAlone, StringComparer.OrdinalIgnoreCase);
        _leaveAlone = alone;

        var windows = new List<string>();
        var places = new List<Place>();
        var own = new List<FileIndex>();
        foreach (var (path, name) in found)
        {
            bool on = S.LauncherSearchFiles && !off.Contains(path);
            bool byWindows = IsHome(path) || Covered.GetValueOrDefault(path);
            FileIndex index = null;
            if (on && byWindows) { if (!windows.Any(w => Inside(path, w))) windows.Add(path); }
            else if (on)
            {
                if (!Own.TryGetValue(path, out index) || all)
                {
                    index?.Dispose();
                    Own[path] = index = new FileIndex(path, alone);
                    index.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke());
                    index.Refresh();
                }
                own.Add(index);
            }
            places.Add(new Place(path, name, index, byWindows, !off.Contains(path)));
        }
        foreach (var gone in Own.Where(o => !own.Contains(o.Value)).ToList()) { gone.Value.Dispose(); Own.Remove(gone.Key); }
        bool news = !places.SequenceEqual(_places);
        (_own, _windows, _places) = (own.ToArray(), windows.ToArray(), places);
        if (news) Changed?.Invoke();
    }

    /// <summary>
    /// The best files for what was typed. <paramref name="ready"/> is called with our own index's first when Windows takes its time, and then with all.
    /// Not on the UI thread; it calls back on the thread it runs on.
    /// </summary>
    public static async Task Find(string query, CancellationToken ct, Action<List<FileHit>> ready)
    {
        var words = FileRank.Words(query);
        if (words.Sum(w => w.Length) < 2) return;
        var (own, windows, alone) = (_own, _windows, _leaveAlone);
        var fromWindows = Task.Run(() => WindowsIndex.Search(words, windows, 200, ct), ct);
        var mine = own.AsParallel().SelectMany(i => i.Search(words, Most * 2, ct)).ToList();
        if (ct.IsCancellationRequested) return;
        if (await Task.WhenAny(fromWindows, Task.Delay(250, ct)) != fromWindows && mine.Count > 0 && !ct.IsCancellationRequested) ready(FileRank.Merge(mine, Most));
        var theirs = await fromWindows;
        if (ct.IsCancellationRequested) return;
        ready(FileRank.Merge(mine.Concat(theirs.Where(h => !FileNoise.LeftAlone(h.Path, alone))), Most));
    }
}
