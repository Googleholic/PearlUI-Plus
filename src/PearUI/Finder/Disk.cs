using System.Collections.Concurrent;
using System.IO;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// The one way Finder asks a drive something. A drive that sleeps, is unplugged or waits for the internet can take a minute to answer, and
/// nothing can call such a question back. So each is asked on a thread of its own, never the UI's, with only a few at a time per drive:
/// the others wait without holding a thread, and are dropped when the answer is no longer wanted by the time it is their turn.
/// </summary>
internal static class Disk
{
    /// <summary>How long a drive gets before Finder says it isn't answering. The question stays open: a late answer still counts.</summary>
    public const int Patience = 4000;
    private const int AtOnce = 4;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Doors = new(StringComparer.OrdinalIgnoreCase);
    private static volatile string[] _apart = Array.Empty<string>();

    /// <summary>Folders in the cloud: each counts as a drive of its own, so one that hangs does not hold up the drive it is on.</summary>
    public static void SetApart(IEnumerable<string> folders) => _apart = folders.Select(f => f.TrimEnd('\\')).OrderByDescending(f => f.Length).ToArray();

    /// <summary>The drive (or cloud folder) a path is on.</summary>
    public static string PlaceOf(string path)
    {
        foreach (string folder in _apart)
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '\\')) return folder;
        return Path.GetPathRoot(path) is { Length: > 0 } root ? root : path;
    }

    /// <summary>What to call it: "H:", or the name of the cloud folder.</summary>
    public static string NameOf(string place) => place.TrimEnd('\\') is var p && Path.GetFileName(p) is { Length: > 0 } leaf ? leaf : p;

    /// <param name="wanted">Asked again when it is this question's turn; when it says no, the drive is not asked and the answer is empty.</param>
    public static async Task<T> Ask<T>(string path, Func<T> question, Func<bool> wanted = null)
    {
        var door = Doors.GetOrAdd(PlaceOf(path), _ => new SemaphoreSlim(AtOnce));
        await door.WaitAsync().ConfigureAwait(false);
        try
        {
            if (wanted != null && !wanted()) return default;
            return await Task.Factory.StartNew(question, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
        }
        finally { door.Release(); }
    }

    /// <summary>Waits for an answer, but not for ever. False when it did not come in time.</summary>
    public static async Task<bool> Within(Task answer, int ms = Patience) => await Task.WhenAny(answer, Task.Delay(ms)) == answer;

    /// <summary>The words for a drive that is waited for.</summary>
    public static string Waiting(string place, bool late) => Loc.F(late ? "{0} isn't answering" : "Waiting for {0}…", NameOf(place));
}

/// <summary>
/// Threads for pictures, a few for each drive: files on a drive that hangs keep only its own threads. (The shell's thumbnail handlers want STA.)
/// </summary>
internal sealed class DriveThreads(string name, int each)
{
    private readonly ConcurrentDictionary<string, Lazy<BlockingCollection<Action>>> _drives = new(StringComparer.OrdinalIgnoreCase);

    public void Run(string path, Action job) => _drives.GetOrAdd(Disk.PlaceOf(path), _ => new(Start)).Value.Add(job);

    private BlockingCollection<Action> Start()
    {
        var queue = new BlockingCollection<Action>();
        for (int i = 0; i < each; i++)
        {
            var t = new Thread(() => { foreach (var job in queue.GetConsumingEnumerable()) try { job(); } catch { } }) { IsBackground = true, Name = name + i };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        return queue;
    }
}

/// <summary>Whether the folders in the sidebar are there, as far as is known. For the UI thread.</summary>
internal static class Places
{
    private sealed class Place { public bool? There; public bool Late; public Task Pending; }

    private static readonly Dictionary<string, Place> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>An answer came that is different from what was known.</summary>
    public static event Action Changed;

    /// <summary>Null as long as nobody knows.</summary>
    public static bool? There(string path) => Known.TryGetValue(path, out var p) ? p.There : null;
    /// <summary>It has not answered, or not this time.</summary>
    public static bool Waiting(string path) => !Known.TryGetValue(path, out var p) || p.There == null || p.Late;
    public static bool Late(string path) => Known.TryGetValue(path, out var p) && p.Late;

    public static void Ask(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (string.IsNullOrEmpty(path)) continue;
            if (!Known.TryGetValue(path, out var place)) Known[path] = place = new Place();
            if (place.Pending is not { IsCompleted: false }) place.Pending = Look(path, place);
        }
    }

    private static async Task Look(string path, Place place)
    {
        var answer = Disk.Ask(path, () => Directory.Exists(path));
        if (!await Disk.Within(answer)) { place.Late = true; Changed?.Invoke(); }
        bool there;
        try { there = await answer; } catch { there = false; }
        bool news = place.Late || place.There != there;
        (place.There, place.Late) = (there, false);
        if (news) Changed?.Invoke();
    }
}
