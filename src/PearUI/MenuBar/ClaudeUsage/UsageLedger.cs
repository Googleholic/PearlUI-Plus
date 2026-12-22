using System.Globalization;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>What the bar and the card show at one moment. The paces are where even use would be by now (0-1).</summary>
public sealed record UsageView(
    double? Weekly, bool WeeklyEstimated, DateTimeOffset? WeeklyResets, double? WeeklyPace, IReadOnlyList<ModelUsage> Models,
    double? Monthly, DateOnly? MonthlySince, double MonthlyPace,
    double? Session, DateTimeOffset? SessionResets, double? SessionPace,
    DateTimeOffset? SyncedAt);

/// <summary>
/// The last reading, and what the readings add up to. Anthropic has no monthly limit, so "Monthly" is an estimate: the weekly percentages seen
/// this calendar month, against a month of weekly limits. Between readings the weekly number can be carried on from the tokens used on this PC,
/// at the rate two earlier readings showed. Saved as JSON; holds numbers only. Plain C# so the tests can link it.
/// </summary>
public sealed class UsageLedger
{
    public static readonly TimeSpan Week = TimeSpan.FromDays(7), SessionLength = TimeSpan.FromHours(5);
    private const double RateStep = 2;   // readings are whole percents: a smaller step says too little about the rate

    /// <summary>A hash, only to notice that another account signed in.</summary>
    public string Account { get; set; }
    public DateTimeOffset? LastAt { get; set; }
    public UsageWindow Weekly { get; set; }
    public UsageWindow Session { get; set; }
    public List<ModelUsage> Models { get; set; } = new();
    /// <summary>Weekly percent used on each local day (yyyy-MM-dd).</summary>
    public Dictionary<string, double> Days { get; set; } = new();
    public DateOnly? Since { get; set; }

    public double? AnchorPercent { get; set; }
    public DateTimeOffset? AnchorAt { get; set; }
    /// <summary>Weekly percent per unit of <see cref="LocalMeter"/> cost.</summary>
    public double? Rate { get; set; }

    public DateTimeOffset? AttemptAt { get; set; }
    public DateTimeOffset? RetryAt { get; set; }

    public void Add(UsageReading reading, string account, Func<DateTimeOffset, double> costSince = null, TimeZoneInfo zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        if (Account != account)
        {
            Account = account;
            (LastAt, Weekly, Session, Since, AnchorPercent, AnchorAt, Rate) = (null, null, null, null, null, null, null);
            Days.Clear();
        }

        if (reading.Weekly is { } week)
        {
            var start = week.ResetsAt - Week;
            bool same = Weekly != null && LastAt != null && SameWindow(Weekly.ResetsAt, week.ResetsAt) && week.Percent >= Weekly.Percent - 0.5;
            if (same) Spread(week.Percent - Weekly.Percent, LastAt.Value, reading.At, zone);
            else
            {
                var from = start ?? reading.At;
                if (Weekly != null && LastAt > from) from = LastAt.Value;
                if (from > reading.At) from = reading.At;
                Since ??= Day(from, zone);
                Spread(week.Percent, from, reading.At, zone);
            }
            Learn(week.Percent, reading.At, same, costSince);
        }

        (LastAt, Weekly, Session, Models) = (reading.At, reading.Weekly, reading.Session, reading.Models?.ToList() ?? new());
        string oldest = Key(Day(reading.At, zone).AddDays(-62));
        foreach (string old in Days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) Days.Remove(old);
    }

    public UsageView View(DateTimeOffset now, Func<DateTimeOffset, double> costSince = null, TimeZoneInfo zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        double Extra(DateTimeOffset since) => Rate is double rate && costSince != null ? rate * costSince(since) : 0;

        double? weekly = null, weeklyPace = null;
        bool estimated = false, rolled = false;
        var resets = Weekly?.ResetsAt;
        if (Weekly != null && LastAt is { } last)
        {
            while (resets <= now) { resets += Week; rolled = true; }
            double extra = Extra(rolled ? resets.Value - Week : last);
            weekly = Math.Min(100, (rolled ? 0 : Weekly.Percent) + extra);
            estimated = rolled || extra >= 0.5;
            weeklyPace = Pace(now, resets, Week);
        }

        var today = Day(now, zone);
        var first = new DateOnly(today.Year, today.Month, 1);
        int length = DateTime.DaysInMonth(today.Year, today.Month);
        double? monthly = null;
        if (weekly != null)
        {
            string from = Key(first);
            double points = Days.Where(d => string.CompareOrdinal(d.Key, from) >= 0).Sum(d => d.Value);
            var monthStart = Start(first, zone);
            points += Extra(LastAt.Value > monthStart ? LastAt.Value : monthStart);
            monthly = points / (length / 7.0);
        }
        var local = TimeZoneInfo.ConvertTime(now, zone);
        double monthPace = (today.Day - 1 + local.TimeOfDay.TotalDays) / length;

        // A session that has run out says nothing about the next one.
        var session = Session != null && !(Session.ResetsAt <= now) ? Session : null;
        return new(weekly, estimated, resets, weeklyPace, rolled ? Array.Empty<ModelUsage>() : Models,
            monthly, Since is { } s && s > first ? s : weekly == null ? null : first, monthPace,
            session?.Percent, session?.ResetsAt, session == null ? null : Pace(now, session.ResetsAt, SessionLength), LastAt);
    }

    /// <summary>When something shown changes without a new reading: a limit starts again, or a month.</summary>
    public DateTimeOffset NextTurn(DateTimeOffset now, TimeZoneInfo zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var today = Day(now, zone);
        var next = Start(new DateOnly(today.Year, today.Month, 1).AddMonths(1), zone);
        var week = View(now, null, zone).WeeklyResets;
        if (week > now && week < next) next = week.Value;
        if (Session?.ResetsAt is { } s && s > now && s < next) next = s;
        return next;
    }

    /// <summary>How far through the window it is, 0-1.</summary>
    public static double? Pace(DateTimeOffset now, DateTimeOffset? resets, TimeSpan length) =>
        resets is { } r ? Math.Clamp(1 - (r - now) / length, 0, 1) : null;

    private void Learn(double percent, DateTimeOffset at, bool same, Func<DateTimeOffset, double> costSince)
    {
        if (same && AnchorPercent is double p && AnchorAt is { } since)
        {
            if (percent - p < RateStep) return;
            double cost = costSince?.Invoke(since) ?? 0;
            if (cost > 0)
            {
                double seen = (percent - p) / cost;
                Rate = Rate is double before ? (before + seen) / 2 : seen;
            }
        }
        (AnchorPercent, AnchorAt) = (percent, at);
    }

    private static bool SameWindow(DateTimeOffset? a, DateTimeOffset? b) =>
        a == null || b == null ? a == b : (a.Value - b.Value).Duration() < TimeSpan.FromHours(12);   // the time given can differ by a moment

    /// <summary>Shares the points out over the days they were used in: when exactly isn't known.</summary>
    private void Spread(double points, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        if (points <= 0) return;
        double total = (to - from).TotalSeconds;
        if (total <= 0) { Put(Day(to, zone), points); return; }
        for (var day = Day(from, zone); day <= Day(to, zone); day = day.AddDays(1))
        {
            var a = Start(day, zone);
            var b = Start(day.AddDays(1), zone);
            if (a < from) a = from;
            if (b > to) b = to;
            if (b > a) Put(day, points * (b - a).TotalSeconds / total);
        }
    }

    private void Put(DateOnly day, double points) => Days[Key(day)] = Days.GetValueOrDefault(Key(day)) + points;

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static DateOnly Day(DateTimeOffset t, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime);
    private static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        return new(midnight, zone.GetUtcOffset(midnight));
    }
}
