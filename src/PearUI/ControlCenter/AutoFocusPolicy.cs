namespace PearUI.ControlCenter;

internal enum FocusMove { None, On, Off }

/// <summary>
/// When Focus follows a call: on after the call has lasted a moment, off a while after it ended, and never back and forth, because each change
/// restarts Windows' notification service. What the user does meanwhile wins. Times come from a clock that only runs forward. Plain C# for the tests.
/// </summary>
internal sealed class AutoFocusPolicy
{
    public static readonly TimeSpan BeforeOn = TimeSpan.FromSeconds(10), BeforeOff = TimeSpan.FromSeconds(30), Settle = TimeSpan.FromSeconds(20), Recheck = TimeSpan.FromMinutes(1);

    /// <summary>What counts as a call when the user has not changed the list. A voice recorder is not on it.</summary>
    public const string DefaultApps = "Teams, Zoom, Webex, Slack, Discord, WhatsApp, Skype, Chrome, Edge, Brave, Firefox, Opera, Vivaldi";

    private bool _call, _answered;      // _answered: this call has had its turn, whatever came of it
    private TimeSpan _since;
    private TimeSpan? _moved;

    /// <summary>Focus is on because of a call, and goes off with it.</summary>
    public bool Ours { get; private set; }

    /// <param name="ours">Focus was turned on here before PearUI was started again.</param>
    public AutoFocusPolicy(bool ours = false) => Ours = ours;

    /// <summary>Is one of these apps (as Windows names them: "ms-teams", "Google Chrome") on the list of names, separated by commas?</summary>
    public static bool IsCall(IEnumerable<string> users, string list)
    {
        static string Plain(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var names = (list ?? "").Split(',', ';', '\n').Select(Plain).Where(n => n.Length > 0).ToList();
        return users.Any(u => u != null && names.Any(Plain(u).Contains));
    }

    /// <param name="call">An app on the list uses the microphone or the camera.</param>
    /// <param name="quiet">Do Not Disturb is on.</param>
    /// <param name="mode">One of the user's own focus modes is on.</param>
    public FocusMove Step(TimeSpan now, bool call, bool quiet, bool mode)
    {
        if (call != _call) { _call = call; _since = now; }
        // The user chose something else during the call. Windows takes a moment to say what it was just told, so not right after a change.
        if (Ours && (mode || !quiet && (_moved is not { } at || now - at >= Settle))) { Ours = false; _answered = true; }

        if (!call)
        {
            if (now - _since < BeforeOff) return FocusMove.None;
            _answered = false;
            if (!Ours) return FocusMove.None;
            Ours = false;
            _moved = now;
            return FocusMove.Off;
        }
        if (Ours || _answered || now - _since < BeforeOn) return FocusMove.None;
        _answered = true;
        if (quiet || mode) return FocusMove.None;   // already on: not ours to turn off later
        Ours = true;
        _moved = now;
        return FocusMove.On;
    }

    /// <summary>How long until <see cref="Step"/> is needed again; null: not before something changes.</summary>
    public TimeSpan? Next(TimeSpan now)
    {
        TimeSpan? wait = _call && !Ours && !_answered ? BeforeOn - (now - _since)
            : !_call && (Ours || _answered) ? BeforeOff - (now - _since)
            : Ours ? Recheck : null;
        return wait is { } w && w < TimeSpan.FromSeconds(0.5) ? TimeSpan.FromSeconds(0.5) : wait;
    }
}
