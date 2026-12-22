using System.IO;
using System.Text.Json;

namespace PearUI.MenuBar.ClaudeUsage;

public enum SessionState { Working, Waiting, Idle }

/// <summary>One Claude Code session that is running on this PC.</summary>
/// <param name="Since">In this state since.</param>
/// <param name="Started">When its process started, as a Windows file time; 0 when the file doesn't say.</param>
public sealed record ClaudeSession(int Pid, string Name, string Folder, SessionState State, DateTimeOffset Since, long Started)
{
    private const int LongestName = 80;

    /// <summary>The folder as people know it: the project's own name, also for a session in one of its worktrees.</summary>
    public string Place
    {
        get
        {
            var parts = Folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            int tree = Array.FindIndex(parts, p => p == ".claude");
            if (tree > 0 && tree + 1 < parts.Length && parts[tree + 1] == "worktrees") return parts[tree - 1];
            return parts.Length > 0 ? parts[^1] : "";
        }
    }

    /// <summary>The file is Claude's own and not documented, so anything unexpected gives null.</summary>
    public static ClaudeSession Parse(ReadOnlyMemory<byte> json, int pid)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long? Number(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

            if (Number("pid") != pid) return null;
            SessionState? state = Text("status") switch { "busy" => SessionState.Working, "waiting" => SessionState.Waiting, "idle" => SessionState.Idle, _ => null };
            long since = Number("statusUpdatedAt") ?? 0;
            if (state == null || since <= 0 || since > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()) return null;

            string folder = Text("cwd") ?? "";
            string name = string.Join(' ', (Text("name") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            if (name.Length > LongestName) name = name[..LongestName].TrimEnd() + "…";
            var session = new ClaudeSession(pid, name, folder, state.Value, DateTimeOffset.FromUnixTimeMilliseconds(since), long.TryParse(Text("procStart"), out long started) ? started : 0);
            return name.Length > 0 ? session : session with { Name = session.Place.Length > 0 ? session.Place : "Claude" };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }   // the second: text that isn't valid Unicode
    }

    /// <summary>Reads the session files, and only those: the .key files next to them are none of our business.</summary>
    /// <param name="unread">Files that made no sense, perhaps because they were just being written.</param>
    public static List<ClaudeSession> ReadAll(string folder, Func<ClaudeSession, bool> runs, out HashSet<int> unread)
    {
        var found = new List<ClaudeSession>();
        unread = new();
        if (!Directory.Exists(folder)) return found;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid) || pid <= 0) continue;
            try
            {
                if (Parse(ClaudeFiles.Read(file), pid) is not { } session) unread.Add(pid);
                else if (runs(session)) found.Add(session);
            }
            catch (FileNotFoundException) { }   // it ended meanwhile
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread.Add(pid); }
        }
        return found;
    }
}

/// <summary>Remembers the sessions from one look to the next, and which of them want you: they stopped working, or are waiting for an answer.</summary>
public sealed class SessionTracker
{
    /// <summary>Between two steps a session can stop for a moment: only what lasts counts.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    private sealed record Known(ClaudeSession Session, bool NeedsYou);
    private Dictionary<int, Known> _known;

    public bool NeedsYou(int pid) => _known != null && _known.TryGetValue(pid, out var k) && k.NeedsYou;
    public bool AnyNeedsYou => _known?.Values.Any(k => k.NeedsYou) == true;
    public int Working => _known?.Values.Count(k => k.Session.State == SessionState.Working) ?? 0;

    /// <summary>Those that want you first, then the ones at work, then the rest; the latest change first.</summary>
    public IReadOnlyList<ClaudeSession> Sessions => _known == null ? Array.Empty<ClaudeSession>()
        : _known.Values.OrderBy(k => k.NeedsYou ? 0 : k.Session.State == SessionState.Working ? 1 : 2).ThenByDescending(k => k.Session.Since).ThenBy(k => k.Session.Pid).Select(k => k.Session).ToList();

    /// <summary>Takes in what is there now. Gives the sessions that want you since the last look; the first look only gets to know them.</summary>
    /// <param name="again">Some have only just stopped: look again in a moment.</param>
    public List<ClaudeSession> Look(IEnumerable<ClaudeSession> now, DateTimeOffset at, out bool again)
    {
        bool first = _known == null;
        var before = _known ?? new();
        var after = new Dictionary<int, Known>();
        var news = new List<ClaudeSession>();
        again = false;
        foreach (var s in now)
        {
            var old = before.GetValueOrDefault(s.Pid);
            if (old != null && old.Session.Started != s.Started) old = null;   // Windows gave the number to another process
            bool stopped = old?.Session.State == SessionState.Working && s.State != SessionState.Working;
            if (stopped && at >= s.Since && at - s.Since < Settle) { after[s.Pid] = old; again = true; continue; }

            bool asks = s.State == SessionState.Waiting && old?.Session.State != SessionState.Waiting;
            bool needs = stopped || asks || s.State == old?.Session.State && old.NeedsYou;
            after[s.Pid] = new(s, needs);
            if ((stopped || asks) && !first) news.Add(s);
        }
        _known = after;
        return news;
    }

    /// <summary>You have seen it.</summary>
    public void Seen(int pid) { if (_known != null && _known.TryGetValue(pid, out var k)) _known[pid] = k with { NeedsYou = false }; }

    public void Forget() => _known = null;
}

/// <summary>Which window a session is in: that of the nearest program above it that has one, as long as there is only one it could be.</summary>
public static class SessionWindow
{
    private const int Furthest = 8;

    /// <param name="started">When a process started, as a file time; 0 when it is gone or can't be asked.</param>
    public static IntPtr Find(uint pid, Func<uint, uint> parent, Func<uint, long> started, Func<uint, bool> isShell, ILookup<uint, IntPtr> windows)
    {
        long at = started(pid);
        for (int i = 0; i < Furthest && pid != 0 && at != 0 && !isShell(pid); i++)
        {
            var own = windows[pid].Take(2).ToList();
            if (own.Count > 0) return own.Count == 1 ? own[0] : IntPtr.Zero;
            pid = parent(pid);
            long above = pid == 0 ? 0 : started(pid);
            if (above > at) return IntPtr.Zero;   // the real parent is gone and its number was given to another
            at = above;
        }
        return IntPtr.Zero;
    }
}
