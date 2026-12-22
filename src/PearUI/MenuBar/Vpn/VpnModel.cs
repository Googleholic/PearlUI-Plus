namespace PearUI.MenuBar.Vpn;

/// <summary>The states Private Internet Access reports ("piactl get connectionstate").</summary>
internal enum VpnState { Unknown, Disconnected, Connecting, Connected, Interrupted, Reconnecting, DisconnectingToReconnect, Disconnecting }

/// <summary>What piactl says, in our words. Plain C# for the tests.</summary>
internal static class VpnText
{
    public static VpnState State(string line) =>
        line?.Trim() is { Length: > 0 } s && char.IsLetter(s[0]) && Enum.TryParse(s, ignoreCase: true, out VpnState state) ? state : VpnState.Unknown;

    /// <summary>On its way to a connection.</summary>
    public static bool Coming(VpnState s) => s is VpnState.Connecting or VpnState.Reconnecting or VpnState.DisconnectingToReconnect or VpnState.Interrupted;

    /// <summary>"au-sydney" is "AU Sydney", "us-new-york-city" is "US New York City".</summary>
    public static string Region(string id)
    {
        id = id?.Trim() ?? "";
        if (id.Length == 0 || id.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return "";
        var words = id.Split('-', '_', ' ').Where(w => w.Length > 0).ToArray();
        return string.Join(" ", words.Select((w, i) => i == 0 && w.Length == 2 && words.Length > 1 ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    public static string Address(string line) => System.Net.IPAddress.TryParse(line?.Trim(), out var ip) ? ip.ToString() : "";

    public static string Left(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        int s = (int)Math.Ceiling(t.TotalSeconds);
        return $"{s / 60}:{s % 60:00}";
    }

    /// <summary>How long to wait before starting "piactl monitor" again after it ended for the n-th time in a row.</summary>
    public static TimeSpan Restart(int ended) => TimeSpan.FromSeconds(ended switch { <= 1 => 2, 2 => 15, 3 => 60, _ => 600 });
}

internal enum PauseStep { Nothing, Reconnect, Over }

/// <summary>
/// A pause of the VPN that always ends: once the time is up it asks for the connection again and again until the VPN says it is connected. Every
/// doubt (the clock was put back, PearUI was started again) shortens the pause. Plain C# for the tests.
/// </summary>
internal sealed class VpnPause
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(5);

    private bool _wasOff;       // seen without a connection since the pause began: "connected" now means it is back
    private int _tries;
    private DateTimeOffset _next, _last;

    public DateTimeOffset? Until { get; private set; }
    public bool On => Until != null;

    public void Begin(DateTimeOffset now) => Set(now + Length, wasOff: false);

    /// <summary>A pause found on the disk when PearUI starts.</summary>
    public void Resume(DateTimeOffset until, DateTimeOffset now) => Set(until - now > Length ? now : until, wasOff: true);

    /// <summary>Enough: connect at the next look.</summary>
    public void EndNow(DateTimeOffset now) { if (On) Set(now, _wasOff); }

    public void Clear() => Until = null;

    private void Set(DateTimeOffset until, bool wasOff) => (Until, _wasOff, _tries, _next, _last) = (until, wasOff, 0, default, default);

    public PauseStep Look(DateTimeOffset now, VpnState state)
    {
        if (Until is not { } until) return PauseStep.Nothing;
        if (until - now > Length) Until = until = now;
        if (state is not (VpnState.Connected or VpnState.Unknown)) _wasOff = true;
        if (state == VpnState.Connected && (_wasOff || now >= until)) { Clear(); return PauseStep.Over; }
        if (now < until) return PauseStep.Nothing;

        if (_next - now > Wait(_tries)) _next = now;   // the clock was put back
        if (now < _next) return PauseStep.Nothing;
        if (_tries > 0 && VpnText.Coming(state) && now >= _last && now - _last < TimeSpan.FromMinutes(1)) return PauseStep.Nothing;   // asking again would start it over
        _last = now;
        _next = now + Wait(++_tries);
        return PauseStep.Reconnect;
    }

    /// <summary>When to look again; null when there is no pause.</summary>
    public TimeSpan? NextLook(DateTimeOffset now)
    {
        if (Until is not { } until) return null;
        // Short steps: a timer that slept with the PC would otherwise wait out its whole time after it wakes.
        var wait = until > now ? until - now : TimeSpan.FromSeconds(5);
        return wait > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : wait < TimeSpan.FromSeconds(0.2) ? TimeSpan.FromSeconds(0.2) : wait;
    }

    private static TimeSpan Wait(int tries) => TimeSpan.FromSeconds(tries switch { 0 => 0, <= 3 => 20, <= 6 => 60, _ => 300 });
}
