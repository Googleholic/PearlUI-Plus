namespace PearUI.ActivityMonitor;

/// <summary>
/// Counters that only go up, read now and then: how much they grew since the last reading that worked. A reading that failed is left out.
/// Counted as zero it would show as a drop, and the next one as a spike of everything since Windows started.
/// </summary>
internal sealed class Growth
{
    private DateTime _at;
    private long[] _last;

    /// <param name="now">Null when the reading failed.</param>
    /// <returns>Null when there is nothing to compare: the reading failed, or it is the first.</returns>
    public (double Seconds, long[] By)? Next(DateTime at, long[] now)
    {
        if (now == null) return null;
        var (before, since) = (_last, _at);
        (_last, _at) = (now, at);
        if (before == null) return null;
        return (Math.Max(0.2, (at - since).TotalSeconds), now.Zip(before, (n, b) => Math.Max(0, n - b)).ToArray());
    }
}

/// <summary>When to try something again that failed: soon at first, then less and less often, but at least once a minute.</summary>
internal sealed class Retry
{
    private int _failed;
    private DateTime _next;

    public bool Due(DateTime now) => now >= _next;
    /// <summary>It is not just one reading that went wrong.</summary>
    public bool Lasting => _failed >= 3;
    public void Worked() { _failed = 0; _next = default; }
    public void Failed(DateTime now) { _failed++; _next = now.AddSeconds(Math.Min(60, 1.5 * Math.Pow(2, Math.Min(_failed, 10) - 1))); }
}
