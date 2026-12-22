using System.IO;
using PearUI.Core;
using PearUI.Finder;

namespace PearUI.Launcher;

/// <summary>
/// Files for search. The user's folder comes from the Windows Search index, and so does every drive that index covers in full; the other fixed
/// drives have an index of our own (<see cref="FileIndex"/>), and so do cloud and network places that were turned on. For the UI thread, except <see cref="Find"/>.
/// </summary>
internal static class FileSearch
{
    /// <summary>One line in Settings.</summary>
    /// <param name="Far">In the cloud or on the network: only searched when it was turned on.</param>
    public sealed record Place(string Path, string Name, FileIndex Own, bool Windows, bool On, bool Far);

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
    /// <summary>Places that are off, but inside one Windows is asked about.</summary>
    private static volatile string[] _without = Array.Empty<string>();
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
                foreach (var (path, _, far) in found.Where(f => !Covered.ContainsKey(f.Path) && !IsHome(f.Path)))
                {
                    if (far && !On(path, far)) continue;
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

    private static bool On(string path, bool far) => PlaceChoice.Is(S.SearchPlacesOn, S.SearchPlacesOff, path, far);

    private static List<(string Path, string Name, bool Far)> Look()
    {
        var found = new List<(string Path, string Name, bool Far)> { (Home, Loc.T("Your user folder"), false) };
        foreach (var d in Drives.All)
        {
            if (string.Equals(d.Root, WindowsDrive, StringComparison.OrdinalIgnoreCase)) continue;
            // One that is only slow to answer stays as it is.
            if (d.Facts is not { Ready: true, Type: DriveType.Fixed or DriveType.Network } f) continue;
            found.Add((d.Root, d.Name, f.Type == DriveType.Network || d.Google || f.Label.Contains("Google Drive", StringComparison.OrdinalIgnoreCase)));
        }
        foreach (var (name, path) in CloudFolders.Shown().Select(f => (f.Name, f.Path)).Append(("OneDrive", CloudFolders.Personal())))
            if (!string.IsNullOrEmpty(path) && Finder.Places.There(path) == true && !found.Skip(1).Any(f => Inside(path, f.Path))) found.Add((path.TrimEnd('\\'), name, !HoldsMine(path)));
        return found;
    }

    /// <summary>OneDrive can take over the Desktop and Documents folders. Then it is where the user's own files are, and leaving it out would hide them.</summary>
    private static bool HoldsMine(string cloud) =>
        new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments }.Any(f => Environment.GetFolderPath(f) is { Length: > 0 } mine && Inside(mine, cloud));

    private static bool Inside(string path, string folder) => path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || string.Equals(path.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static void Arrange(List<(string Path, string Name, bool Far)> found)
    {
        var alone = (S.SearchLeaveAlone ?? new()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim().TrimEnd('\\')).ToArray();
        bool all = !alone.SequenceEqual(_leaveAlone, StringComparer.OrdinalIgnoreCase);
        _leaveAlone = alone;

        var windows = new List<string>();
        var places = new List<Place>();
        var own = new List<FileIndex>();
        foreach (var (path, name, far) in found)
        {
            bool on = S.LauncherSearchFiles && On(path, far);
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
            places.Add(new Place(path, name, index, byWindows, On(path, far), far));
        }
        foreach (var gone in Own.Where(o => !own.Contains(o.Value)).ToList()) { gone.Value.Dispose(); Own.Remove(gone.Key); }
        bool news = !places.SequenceEqual(_places);
        (_own, _windows, _places) = (own.ToArray(), windows.ToArray(), places);
        _without = places.Where(p => !p.On && windows.Any(w => Inside(p.Path, w))).Select(p => p.Path).ToArray();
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
        var (own, windows, alone) = (_own, _windows, _leaveAlone.Concat(_without).ToArray());
        var fromWindows = Task.Run(() => WindowsIndex.Search(words, windows, 200, ct), ct);
        var mine = own.AsParallel().SelectMany(i => i.Search(words, Most * 2, ct)).ToList();
        if (ct.IsCancellationRequested) return;
        if (await Task.WhenAny(fromWindows, Task.Delay(250, ct)) != fromWindows && mine.Count > 0 && !ct.IsCancellationRequested) ready(FileRank.Merge(mine, Most));
        var theirs = await fromWindows;
        if (ct.IsCancellationRequested) return;
        ready(FileRank.Merge(mine.Concat(theirs.Where(h => !FileNoise.LeftAlone(h.Path, alone))), Most));
    }
}
