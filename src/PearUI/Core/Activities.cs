using System.Windows;
using System.Windows.Threading;
using PearUI.MenuBar;

namespace PearUI.Core;

/// <summary>Something that takes a while (a conversion, a copy, a render), shown as a live activity in the menu bar. Safe to use from any thread.</summary>
public interface IActivity
{
    /// <param name="fraction">0 to 1, or null when it is not known how far along it is.</param>
    /// <param name="detail">A few words, such as "12 of 40". The time left is worked out from the fraction.</param>
    void Report(double? fraction, string detail = null);
    void Done(string message = null);
    void Fail(string message);
    /// <summary>Set when the user asks to stop it from the menu bar.</summary>
    CancellationToken Cancelled { get; }
}

public static class Activities
{
    private static readonly List<Activity> List = new();
    private static int _queued;

    /// <param name="open">What a click on it does (show the file, open the app); null: nothing.</param>
    public static IActivity Start(string title, string glyph = "\uE895", bool canCancel = false, Action open = null) => Begin(title, glyph, canCancel, open);

    /// <param name="iconSource">An app or file whose icon to show instead of the glyph (see ShellIcons).</param>
    internal static Activity Begin(string title, string glyph, bool canCancel = false, Action open = null, string iconSource = null)
    {
        var a = new Activity(title, glyph, canCancel, open, iconSource);
        lock (List) List.Add(a);
        Post();
        return a;
    }

    /// <summary>Something started, ended or moved on. Raised on the UI thread, a few times a second at most however often activities report.</summary>
    internal static event Action Changed;

    /// <summary>Oldest first, with the ones that ended a moment ago and the failures nobody has looked at yet.</summary>
    internal static List<Activity> Current { get { lock (List) return new(List); } }

    internal static void Remove(Activity a)
    {
        bool removed;
        lock (List) removed = List.Remove(a);
        if (removed) Post();
    }

    /// <summary>The user has seen these failures: they can go.</summary>
    internal static void Seen(IEnumerable<Activity> failures)
    {
        foreach (var a in failures.Where(a => a.State == ActivityState.Failed)) Remove(a);
    }

    internal static void Moved()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        Task.Delay(250).ContinueWith(_ => { Volatile.Write(ref _queued, 0); Post(); });
    }

    internal static void Post() => Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Changed?.Invoke());
}

internal sealed class Activity : IActivity
{
    private static readonly TimeSpan TickStays = TimeSpan.FromSeconds(4);

    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly TimeLeft _left = new();
    private double? _fraction;
    private string _title, _detail;
    private ActivityState _state;
    private bool _stopping;

    public Activity(string title, string glyph, bool canCancel, Action open, string iconSource)
    {
        _title = title;
        (Glyph, CanCancel, Open, IconSource) = (glyph, canCancel, open, iconSource);
    }

    public string Glyph { get; }
    public string IconSource { get; }
    public bool CanCancel { get; }
    public Action Open { get; }
    public CancellationToken Cancelled => _cancel.Token;

    public string Title { get { lock (_gate) return _title; } }
    public string Detail { get { lock (_gate) return _detail; } }
    public double? Fraction { get { lock (_gate) return _fraction; } }
    public bool Stopping { get { lock (_gate) return _stopping; } }
    public ActivityState State { get { lock (_gate) return _state; } }
    /// <summary>Whole minutes to go, 0 for less than one, null while it can't be told.</summary>
    public int? MinutesLeft { get { lock (_gate) return _state == ActivityState.Running ? _left.Minutes(DateTime.UtcNow) : null; } }
    public ActivityInfo Info { get { lock (_gate) return new(_state, _fraction, _state == ActivityState.Running ? _left.Remaining(DateTime.UtcNow) : null); } }

    public void Report(double? fraction, string detail = null) => Report(null, fraction, detail);

    /// <param name="title">null: as it was.</param>
    internal void Report(string title, double? fraction, string detail)
    {
        lock (_gate)
        {
            if (_state != ActivityState.Running || _stopping) return;
            double? f = fraction is double v && double.IsFinite(v) ? Math.Clamp(v, 0, 1) : null;
            if (f is double known) _left.Add(known, DateTime.UtcNow); else _left.Reset();
            if (f == _fraction && detail == _detail && (title == null || title == _title)) return;
            (_fraction, _detail, _title) = (f, detail, title ?? _title);
        }
        Activities.Moved();
    }

    public void Done(string message = null)
    {
        if (!End(ActivityState.Done, message)) return;
        Task.Delay(TickStays).ContinueWith(_ => Activities.Remove(this));
    }

    public void Fail(string message) => End(ActivityState.Failed, message);

    /// <summary>Takes it away without a word: it was called off, or it is not known how it ended.</summary>
    internal void Drop() => Activities.Remove(this);

    internal void RequestCancel()
    {
        lock (_gate)
        {
            if (!CanCancel || _state != ActivityState.Running || _stopping) return;
            _stopping = true;
            _fraction = null;
            _detail = Loc.T("Stopping…");
        }
        // what listens for it may do real work, so not on the UI thread
        Task.Run(() => { try { _cancel.Cancel(); } catch (Exception quiet) { ErrorLog.Note(quiet); } });
        Activities.Post();
    }

    private bool End(ActivityState state, string message)
    {
        lock (_gate)
        {
            if (_state != ActivityState.Running) return false;
            _state = state;
            _detail = message;
            if (state == ActivityState.Done) _fraction = 1;
        }
        if (_stopping) { Activities.Remove(this); return false; }   // stopped by the user: neither a success nor a failure
        Activities.Post();
        return true;
    }
}
