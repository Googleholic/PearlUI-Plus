namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>
/// Turns what happens in the sessions into as few banners as possible: the first is told at once, what follows soon after waits and is told together.
/// A question waits less than a session that is done. Plain C# so the tests can link it.
/// </summary>
public sealed class SessionBurst
{
    public static readonly TimeSpan RestDone = TimeSpan.FromMinutes(2), RestAsks = TimeSpan.FromSeconds(20);

    private readonly Dictionary<int, ClaudeSession> _waiting = new();
    private DateTimeOffset _told = DateTimeOffset.MinValue;

    public void Add(IEnumerable<ClaudeSession> news) { foreach (var s in news) _waiting[s.Pid] = s; }

    /// <summary>How long until there is something to tell; null when there is nothing.</summary>
    public TimeSpan? Wait(DateTimeOffset now)
    {
        if (_waiting.Count == 0) return null;
        var since = now - _told;
        if (since < TimeSpan.Zero) return TimeSpan.Zero;   // the clock was set back
        var rest = _waiting.Values.Any(s => s.State == SessionState.Waiting) ? RestAsks : RestDone;
        return since >= rest ? TimeSpan.Zero : rest - since;
    }

    /// <summary>What to tell now. Sessions you have looked at meanwhile, or that went on working, are left out.</summary>
    public List<ClaudeSession> Take(DateTimeOffset now, Func<ClaudeSession, bool> still)
    {
        var tell = _waiting.Values.Where(still).OrderBy(s => s.State == SessionState.Waiting ? 0 : 1).ThenByDescending(s => s.Since).ToList();
        _waiting.Clear();
        if (tell.Count > 0) _told = now;
        return tell;
    }

    public void Forget() => _waiting.Clear();
}
