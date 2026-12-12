namespace PearUI.MenuBar;

/// <summary>
/// Works out how long something still takes from how fast it has been going, evenly enough to read: the pace is averaged over a time that
/// grows with the job, and the minutes shown only change when the estimate really has. Free of WPF, for the tests.
/// </summary>
internal sealed class TimeLeft
{
    private const double MinSeconds = 4, MinDone = 0.01;

    private double _first, _last = -1, _pace, _weight, _longestStep;
    private DateTime _start, _at;
    private int? _shown;

    public void Reset() => (_last, _pace, _weight, _longestStep, _shown) = (-1, 0, 0, 0, null);

    public void Add(double fraction, DateTime now)
    {
        if (_last < 0 || fraction < _last)   // the first one, or it started over
        {
            Reset();
            (_first, _last, _start, _at) = (fraction, fraction, now, now);
            return;
        }
        // Programs that count whole percents say the same for a while: that is one long step, not a standstill.
        double dt = (now - _at).TotalSeconds;
        if (fraction == _last || dt < 0.2) return;
        double tau = Math.Clamp((now - _start).TotalSeconds / 4, 5, 60), a = 1 - Math.Exp(-dt / tau);
        _pace += a * ((fraction - _last) / dt - _pace);
        _weight += a * (1 - _weight);   // what the average is still missing for having started at nothing
        _longestStep = Math.Max(_longestStep, dt);
        (_last, _at) = (fraction, now);
    }

    /// <summary>null until there is enough to go on, or when it has stopped moving.</summary>
    public TimeSpan? Remaining(DateTime now)
    {
        if (_last < 0 || _pace <= 0 || _last - _first < MinDone || (_at - _start).TotalSeconds < MinSeconds) return null;
        if ((now - _at).TotalSeconds > Math.Max(20, 3 * _longestStep)) return null;
        double s = (1 - _last) / (_pace / _weight);
        return s < 48 * 3600 ? TimeSpan.FromSeconds(s) : null;
    }

    /// <summary>The remaining time in whole minutes, 0 for less than one.</summary>
    public int? Minutes(DateTime now)
    {
        if (Remaining(now) is not TimeSpan t) return _shown = null;
        double m = t.TotalMinutes;
        if (_shown is int s && Math.Abs(m - s) < (s == 0 ? 1.1 : 0.8) && !(s > 0 && m < 0.75)) return s;
        return _shown = m < 1 ? 0 : (int)Math.Round(m);
    }
}
