using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>An answer to show in search. The two texts are patterns for Loc.F with what goes in them; <paramref name="Copy"/> is what Enter copies.</summary>
internal sealed record Answer(string Copy, string Title, object[] TitleWith, string About, object[] AboutWith);

/// <summary>
/// Answers that need no internet: percentages, GST and VAT, dates, and the time in other cities. Everything it depends on is handed in, so the
/// tests can say what day it is. Plain C#.
/// </summary>
internal sealed class Answers
{
    private readonly DateTime _now;
    private readonly TimeZoneInfo _here;
    private readonly string _country;
    private readonly CultureInfo _culture;

    /// <param name="now">The time here.</param>
    /// <param name="country">"AU": the usual rate of its GST or VAT.</param>
    public Answers(DateTime now, TimeZoneInfo here, string country, CultureInfo culture) => (_now, _here, _country, _culture) = (DateTime.SpecifyKind(now, DateTimeKind.Unspecified), here, country, culture);

    private const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Amount = @"(?<n>\d[\d,]*(?:\.\d+)?|\.\d+)";

    public List<Answer> For(string query)
    {
        var to = new List<Answer>();
        query = Regex.Replace(query.Trim().TrimEnd('?', '=').Trim(), @"\s+", " ");
        if (query.Length is < 3 or > 80) return to;
        try
        {
            if (query.Any(char.IsAsciiDigit)) { Percent(to, query); Tax(to, query); }
            Dates(to, query);
            Clocks(to, query);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException or FormatException) { }   // a day that does not exist, or years beyond the calendar
        return to;
    }

    private static decimal? Number(string s) => decimal.TryParse(s.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d) && d < 1e15m ? d : null;
    private string Show(decimal d) => Math.Round(d, 4).ToString("#,0.####", _culture);
    private string Money(decimal d) => Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("#,0.00", _culture);

    // ---------------------------------------------------------------- percentages
    private static readonly Regex PercentOf = new($@"^(?<p>\d+(?:\.\d+)?) ?% of [$€£]?{Amount}$", Loose), PercentMore = new($@"^[$€£]?{Amount} ?(?<sign>[+-]) ?(?<p>\d+(?:\.\d+)?) ?%$", Loose);

    private void Percent(List<Answer> to, string q)
    {
        if (PercentOf.Match(q) is { Success: true } of && Number(of.Groups["n"].Value) is { } n && Number(of.Groups["p"].Value) is { } p)
            Plain(n * p / 100);
        else if (PercentMore.Match(q) is { Success: true } more && Number(more.Groups["n"].Value) is { } from && Number(more.Groups["p"].Value) is { } by)
            Plain(from + from * by / 100 * (more.Groups["sign"].Value == "+" ? 1 : -1));
        void Plain(decimal d) => to.Add(new(Show(d), "= {0}", new object[] { Show(d) }, "{0}", new object[] { q }));
    }

    // ---------------------------------------------------------------- GST and VAT
    /// <summary>The usual rate by country. Many have lower ones for some things, so the rate always stands beside the answer.</summary>
    private static readonly Dictionary<string, decimal> Rates = new()
    {
        ["AU"] = 10, ["NZ"] = 15, ["SG"] = 9, ["IN"] = 18, ["CA"] = 5, ["GB"] = 20, ["IE"] = 23, ["DE"] = 19, ["AT"] = 20, ["FR"] = 20, ["ES"] = 21, ["IT"] = 22,
        ["NL"] = 21, ["BE"] = 21, ["PL"] = 23, ["PT"] = 23, ["SE"] = 25, ["DK"] = 25, ["NO"] = 25, ["ZA"] = 15,
    };

    private static readonly Regex TaxFirst = new($@"^(?<t>gst|vat)(?: (?<p>\d+(?:\.\d+)?) ?%)?(?: on| of)? [$€£]?{Amount}$", Loose),
        TaxLast = new($@"^[$€£]?{Amount} ?(?<how>\+|plus|ex|excl|excluding|inc|incl|including|with|without|less|minus|-)? ?(?:(?<p>\d+(?:\.\d+)?) ?% )?(?<t>gst|vat)$", Loose);

    /// <summary>"gst 1100" could mean either way, so it gets both answers, each saying which it is.</summary>
    private void Tax(List<Answer> to, string q)
    {
        var m = TaxFirst.Match(q);
        if (!m.Success) m = TaxLast.Match(q);
        if (!m.Success || Number(m.Groups["n"].Value) is not { } n) return;
        decimal rate;
        if (m.Groups["p"].Success) { if (Number(m.Groups["p"].Value) is not { } typed || typed > 100) return; rate = typed; }
        else if (!Rates.TryGetValue(_country ?? "", out rate)) return;
        string tax = m.Groups["t"].Value.ToUpperInvariant(), how = m.Groups["how"].Value.ToLowerInvariant(), percent = Show(rate) + "%";
        // "1100 ex gst": the 1100 has none in it yet. "1100 inc gst": it is in there. "1100 less gst": take it out.
        bool add = how is not ("inc" or "incl" or "including" or "without" or "less" or "minus" or "-"), takeOut = how is "" or "inc" or "incl" or "including" or "without" or "less" or "minus" or "-";
        if (add)
        {
            decimal more = Math.Round(n * rate / 100, 2, MidpointRounding.AwayFromZero);
            to.Add(new(Money(n + more), "{0} with {1} added", new object[] { Money(n + more), tax }, "{0} without {1}, plus {2} at {3}", new object[] { Money(n), tax, Money(more), percent }));
        }
        if (takeOut)
        {
            decimal without = Math.Round(n / (1 + rate / 100), 2, MidpointRounding.AwayFromZero);
            to.Add(new(Money(without), "{0} without {1}", new object[] { Money(without), tax }, "{0} has {1} in it: {2} at {3}", new object[] { Money(n), tax, Money(n - without), percent }));
        }
    }

    // ---------------------------------------------------------------- dates
    private static readonly Regex Until = new(@"^(?:how many )?days? (?<w>until|till|to|since|from) (?<d>.+)$", Loose),
        Counted = new(@"^(?:(?<d>.+?) ?(?<sign>[+-]) ?|in )?(?<n>\d{1,5}) (?<u>days?|weeks?|months?|years?|business days?|working days?)(?: (?<w>from now|from today|ago|before|after|from))?(?: (?<d2>.+))?$", Loose);

    private void Dates(List<Answer> to, string q)
    {
        var today = _now.Date;
        if (Until.Match(q) is { Success: true } u)
        {
            bool since = u.Groups["w"].Value.ToLowerInvariant() is "since" or "from";
            if (Day(u.Groups["d"].Value, since) is not { } day) return;
            int days = Math.Abs((day - today).Days);
            to.Add(new(days.ToString(CultureInfo.InvariantCulture), days == 1 ? "{0} day" : "{0} days", new object[] { days.ToString("N0", _culture) }, day < today ? "Since {0}" : "Until {0}", new object[] { Long(day) }));
            return;
        }
        if (Counted.Match(q) is not { Success: true } c) return;
        string how = c.Groups["w"].Value.ToLowerInvariant(), start = c.Groups["d"].Success ? c.Groups["d"].Value : c.Groups["d2"].Value;
        bool alone = how is "from now" or "from today" or "ago", into = q.StartsWith("in ", StringComparison.OrdinalIgnoreCase);
        if (alone || into ? start.Length > 0 : start.Length == 0) return;   // "5 days" on its own is no question, and "5 days ago Monday" none we know
        if (c.Groups["d"].Success && how.Length > 0 || c.Groups["d2"].Success && how.Length == 0) return;
        DateTime from = today;
        if (start.Length > 0) { if (Day(start, false) is not { } day) return; from = day; }
        int n = int.Parse(c.Groups["n"].Value, CultureInfo.InvariantCulture) * (c.Groups["sign"].Value == "-" || how is "ago" or "before" ? -1 : 1);
        var at = c.Groups["u"].Value.ToLowerInvariant().TrimEnd('s') switch
        {
            "day" => from.AddDays(n), "week" => from.AddDays(7 * n), "month" => from.AddMonths(n), "year" => from.AddYears(n),
            _ => Working(from, n),
        };
        to.Add(new(at.ToString("d", _culture), "{0}", new object[] { Long(at) }, "{0}", new object[] { q }));
    }

    private string Long(DateTime d) => d.ToString("D", _culture);

    /// <summary>Monday to Friday. It knows of no public holidays.</summary>
    private static DateTime Working(DateTime from, int n)
    {
        for (int step = Math.Sign(n); n != 0;)
        {
            from = from.AddDays(step);
            if (from.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) n -= step;
        }
        return from;
    }

    private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
    private static readonly Regex DayMonth = new(@"^(?<d>\d{1,2})(?:st|nd|rd|th)?(?: of)? (?<m>[a-z]{3,9})\.?,?(?: (?<y>\d{4}))?$", Loose), MonthDay = new(@"^(?<m>[a-z]{3,9})\.? (?<d>\d{1,2})(?:st|nd|rd|th)?,?(?: (?<y>\d{4}))?$", Loose);

    /// <summary>A day as people type it. Without a year: the next one, or the last one when <paramref name="past"/>.</summary>
    private DateTime? Day(string text, bool past)
    {
        text = text.Trim().ToLowerInvariant();
        var today = _now.Date;
        switch (text)
        {
            case "today" or "now": return today;
            case "tomorrow": return today.AddDays(1);
            case "yesterday": return today.AddDays(-1);
            case "christmas" or "xmas": return Yearly(12, 25);
            case "new year" or "new years" or "new year's" or "new years day": return Yearly(1, 1);
        }
        for (int i = 0; i < 7; i++)
        {
            string name = ((DayOfWeek)i).ToString().ToLowerInvariant();
            if (text != name && text != name[..3]) continue;
            int away = (i - (int)today.DayOfWeek + 7) % 7;
            return past ? today.AddDays(away - 7) : today.AddDays(away == 0 ? 7 : away);
        }
        var m = DayMonth.Match(text);
        if (!m.Success) m = MonthDay.Match(text);
        if (m.Success)
        {
            string month = m.Groups["m"].Value;
            int at = Array.FindIndex(Months, x => month.StartsWith(x));
            if (at < 0 || !CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(at + 1).StartsWith(month, StringComparison.OrdinalIgnoreCase) && month != "sept") return null;
            int d = int.Parse(m.Groups["d"].Value);
            return m.Groups["y"].Success ? new DateTime(int.Parse(m.Groups["y"].Value), at + 1, d) : Yearly(at + 1, d);
        }
        if (DateTime.TryParseExact(text, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)) return iso;
        // 3/4 is April here and March there: as Windows writes dates on this PC, and only with a year.
        return Regex.IsMatch(text, @"^\d{1,4}[/.-]\d{1,2}[/.-]\d{2,4}$") && DateTime.TryParse(text, _culture, DateTimeStyles.None, out var local) ? local.Date : null;

        DateTime Yearly(int month, int day)
        {
            // 29 February: the nearest year that has one.
            for (int y = today.Year, step = past ? -1 : 1, tries = 0; tries < 9; y += step, tries++)
                if (day <= DateTime.DaysInMonth(y, month) && new DateTime(y, month, day) is var on && (past ? on <= today : on >= today)) return on;
            throw new ArgumentException("no such day");
        }
    }

    // ---------------------------------------------------------------- other cities
    private static readonly Dictionary<string, (string Name, string Zone)> Cities = BuildCities();

    private static Dictionary<string, (string, string)> BuildCities()
    {
        var all = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        void Add(string zone, params string[] names) { foreach (string n in names) { var parts = n.Split('='); all[parts[0]] = (parts[^1], zone); } }
        Add("Etc/UTC", "UTC", "GMT");
        Add("Pacific/Auckland", "Auckland", "Wellington", "Christchurch", "New Zealand");
        Add("Australia/Sydney", "Sydney", "Canberra"); Add("Australia/Melbourne", "Melbourne"); Add("Australia/Hobart", "Hobart"); Add("Australia/Brisbane", "Brisbane", "Gold Coast", "Cairns");
        Add("Australia/Adelaide", "Adelaide"); Add("Australia/Darwin", "Darwin"); Add("Australia/Perth", "Perth");
        Add("Pacific/Fiji", "Fiji", "Suva"); Add("Asia/Tokyo", "Tokyo", "Osaka", "Japan"); Add("Asia/Seoul", "Seoul", "Korea"); Add("Asia/Shanghai", "Shanghai", "Beijing", "Shenzhen", "China");
        Add("Asia/Hong_Kong", "Hong Kong"); Add("Asia/Taipei", "Taipei", "Taiwan"); Add("Asia/Singapore", "Singapore"); Add("Asia/Kuala_Lumpur", "Kuala Lumpur"); Add("Asia/Manila", "Manila", "Philippines");
        Add("Asia/Jakarta", "Jakarta"); Add("Asia/Makassar", "Bali", "Denpasar"); Add("Asia/Bangkok", "Bangkok", "Phuket", "Thailand"); Add("Asia/Ho_Chi_Minh", "Hanoi", "Ho Chi Minh City", "Saigon", "Vietnam");
        Add("Asia/Kolkata", "Delhi", "New Delhi", "Mumbai", "Bangalore", "Bengaluru", "Chennai", "Kolkata", "India"); Add("Asia/Colombo", "Colombo", "Sri Lanka"); Add("Asia/Kathmandu", "Kathmandu", "Nepal");
        Add("Asia/Dhaka", "Dhaka"); Add("Asia/Karachi", "Karachi", "Pakistan"); Add("Asia/Dubai", "Dubai", "Abu Dhabi"); Add("Asia/Riyadh", "Riyadh"); Add("Asia/Qatar", "Doha", "Qatar"); Add("Asia/Tehran", "Tehran");
        Add("Asia/Jerusalem", "Jerusalem", "Tel Aviv", "Israel"); Add("Europe/Istanbul", "Istanbul"); Add("Europe/Moscow", "Moscow"); Add("Europe/Kyiv", "Kyiv", "Kiev=Kyiv"); Add("Europe/Athens", "Athens", "Greece");
        Add("Europe/Helsinki", "Helsinki"); Add("Europe/Stockholm", "Stockholm"); Add("Europe/Oslo", "Oslo"); Add("Europe/Copenhagen", "Copenhagen"); Add("Europe/Berlin", "Berlin", "Munich", "Hamburg", "Frankfurt", "Germany");
        Add("Europe/Paris", "Paris", "France"); Add("Europe/Amsterdam", "Amsterdam", "Netherlands"); Add("Europe/Brussels", "Brussels"); Add("Europe/Zurich", "Zurich", "Geneva", "Switzerland"); Add("Europe/Vienna", "Vienna");
        Add("Europe/Rome", "Rome", "Milan", "Italy"); Add("Europe/Madrid", "Madrid", "Barcelona", "Spain"); Add("Europe/Lisbon", "Lisbon", "Portugal"); Add("Europe/Prague", "Prague"); Add("Europe/Warsaw", "Warsaw", "Poland");
        Add("Europe/Budapest", "Budapest"); Add("Europe/London", "London", "Edinburgh", "Manchester", "UK", "England"); Add("Europe/Dublin", "Dublin", "Ireland"); Add("Atlantic/Reykjavik", "Reykjavik", "Iceland");
        Add("Africa/Cairo", "Cairo"); Add("Africa/Johannesburg", "Johannesburg", "Cape Town", "South Africa"); Add("Africa/Nairobi", "Nairobi"); Add("Africa/Lagos", "Lagos"); Add("Africa/Casablanca", "Casablanca");
        Add("America/New_York", "New York", "NYC=New York", "Boston", "Washington", "Miami", "Atlanta"); Add("America/Toronto", "Toronto", "Montreal", "Ottawa"); Add("America/Chicago", "Chicago", "Dallas", "Houston", "Austin");
        Add("America/Denver", "Denver"); Add("America/Phoenix", "Phoenix"); Add("America/Los_Angeles", "Los Angeles", "LA=Los Angeles", "San Francisco", "SF=San Francisco", "Seattle", "San Diego", "Las Vegas", "Portland");
        Add("America/Vancouver", "Vancouver"); Add("America/Anchorage", "Anchorage"); Add("Pacific/Honolulu", "Honolulu", "Hawaii"); Add("America/Mexico_City", "Mexico City"); Add("America/Bogota", "Bogota"); Add("America/Lima", "Lima");
        Add("America/Santiago", "Santiago"); Add("America/Argentina/Buenos_Aires", "Buenos Aires"); Add("America/Sao_Paulo", "Sao Paulo", "Rio", "Rio de Janeiro");
        return all;
    }

    private static readonly Regex NowIn = new(@"^(?:what )?(?:is the )?time (?:is it )?(?:in |at )?(?<c>[a-z .]+)$|^(?<c>[a-z .]+?) time(?: now)?$", Loose),
        TimeIn = new(@"^(?<h>\d{1,2})(?:[:.](?<m>\d{2}))? ?(?<ap>am|pm)? (?<w>in |to |at )?(?<c>[a-z .]+?)(?: time)?$", Loose);

    private void Clocks(List<Answer> to, string q)
    {
        if (NowIn.Match(q) is { Success: true } now && City(now.Groups["c"].Value) is { } there)
        {
            var at = TimeZoneInfo.ConvertTime(_now, _here, there.Zone);
            to.Add(new(Time(at), "{0} in {1}", new object[] { Time(at), there.Name }, "{0}, now", new object[] { Long(at) }));
            return;
        }
        if (TimeIn.Match(q) is not { Success: true } t) return;
        int hour = int.Parse(t.Groups["h"].Value), minute = t.Groups["m"].Success ? int.Parse(t.Groups["m"].Value) : 0;
        string half = t.Groups["ap"].Value.ToLowerInvariant();
        if (half.Length == 0 && !t.Groups["m"].Success || minute > 59 || (half.Length > 0 ? hour is < 1 or > 12 : hour > 23)) return;   // "12 london" is no time
        if (half.Length > 0) hour = hour % 12 + (half == "pm" ? 12 : 0);
        if (City(t.Groups["c"].Value) is not { } city) return;
        // "3pm London" is mostly their three o'clock, "3pm to London" ours. Both are shown, the likelier one first.
        var rows = new List<Answer>();
        var theirs = TimeZoneInfo.ConvertTime(_now, _here, city.Zone).Date.AddHours(hour).AddMinutes(minute);
        if (!city.Zone.IsInvalidTime(theirs))
        {
            var here = TimeZoneInfo.ConvertTime(theirs, city.Zone, _here);
            rows.Add(new(Time(here), "{0} here", new object[] { When(here, theirs.Date) }, "When it is {0} in {1}", new object[] { Time(theirs), city.Name }));
        }
        var ours = _now.Date.AddHours(hour).AddMinutes(minute);
        if (!_here.IsInvalidTime(ours))
        {
            var away = TimeZoneInfo.ConvertTime(ours, _here, city.Zone);
            rows.Add(new(Time(away), "{0} in {1}", new object[] { When(away, ours.Date), city.Name }, "When it is {0} here", new object[] { Time(ours) }));
        }
        if (t.Groups["w"].Value.StartsWith("to", StringComparison.OrdinalIgnoreCase)) rows.Reverse();
        to.AddRange(rows);
    }

    private string Time(DateTime t) => t.ToString("t", _culture);
    /// <summary>With the day of the week when it is another day there.</summary>
    private string When(DateTime t, DateTime day) => t.Date == day ? Time(t) : Time(t) + " " + t.ToString("ddd", _culture);

    private static (string Name, TimeZoneInfo Zone)? City(string typed)
    {
        if (!Cities.TryGetValue(typed.Trim(), out var c)) return null;
        try { return (c.Name, TimeZoneInfo.FindSystemTimeZoneById(c.Zone)); } catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }
}
