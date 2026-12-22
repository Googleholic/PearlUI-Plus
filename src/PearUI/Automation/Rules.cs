using System.Globalization;
using PearUI.Automation;
using PearUI.Shell;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>"When this happens, do that" (Settings, Shortcuts). None until the user makes one.</summary>
        public List<AutomationRule> AutomationRules { get; set; } = new();
    }
}

namespace PearUI.Automation
{
    /// <summary>What can start a rule. Saved by name.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RuleTrigger>))]
    public enum RuleTrigger
    {
        None, AppOpens, AppQuits, DisplayConnected, DisplayDisconnected, WifiJoined, WifiLeft, Locked, Unlocked, Wakes, Time, CallStarts, CallEnds, VpnConnects, VpnDisconnects,
    }

    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RuleDays>))]
    public enum RuleDays { Every, Weekdays, Weekend }

    public sealed class AutomationRule
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        /// <summary>Empty: it is called after what starts it.</summary>
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public RuleTrigger When { get; set; }
        /// <summary>The program ("notepad.exe"), the Wi-Fi network (empty: any) or the time ("08:30").</summary>
        public string Value { get; set; } = "";
        public RuleDays Days { get; set; }
        /// <summary>What it does, in order: the same steps a shortcut has.</summary>
        public List<ShortcutStep> Steps { get; set; } = new();
    }

    /// <summary>What a rule means. Plain C# so the tests can link it.</summary>
    internal static class RuleLogic
    {
        public static bool Matches(AutomationRule rule, RuleTrigger what, string value)
        {
            if (rule is not { Enabled: true } || rule.When != what || what == RuleTrigger.None) return false;
            return what switch
            {
                RuleTrigger.AppOpens or RuleTrigger.AppQuits => ShortcutRules.AppKey(rule.Value) is { } app && app == ShortcutRules.AppKey(value),
                RuleTrigger.WifiJoined or RuleTrigger.WifiLeft => string.IsNullOrWhiteSpace(rule.Value) || string.Equals(rule.Value.Trim(), value?.Trim(), StringComparison.OrdinalIgnoreCase),
                _ => true,
            };
        }

        public static List<ShortcutStep> StepsOf(AutomationRule rule) =>
            (rule.Steps ?? new()).Where(s => !string.IsNullOrEmpty(s?.Action)).Take(ShortcutRules.MostSteps).ToList();

        /// <summary>It would lock the user out: the PC goes to sleep or locks again each time it wakes or is unlocked.</summary>
        public static bool ShutsTheUserOut(AutomationRule rule) =>
            rule.When is RuleTrigger.Wakes or RuleTrigger.Unlocked && StepsOf(rule).Any(s => s.Action is "sleep" or "lock");

        public static bool TryTime(string text, out TimeSpan time)
        {
            time = default;
            if (!DateTime.TryParseExact(text?.Trim(), new[] { "H:mm", "HH:mm", "H.mm", "HH.mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return false;
            time = t.TimeOfDay;
            return true;
        }

        public static bool On(RuleDays days, DayOfWeek day) => days switch
        {
            RuleDays.Weekdays => day is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            RuleDays.Weekend => day is DayOfWeek.Saturday or DayOfWeek.Sunday,
            _ => true,
        };

        /// <summary>The next time a rule for a time of day is due, after <paramref name="now"/>; null for the other rules.</summary>
        public static DateTime? Next(AutomationRule rule, DateTime now)
        {
            if (rule is not { Enabled: true, When: RuleTrigger.Time } || !TryTime(rule.Value, out var time)) return null;
            for (int i = 0; i <= 7; i++)
                if (now.Date.AddDays(i) + time is var at && at > now && On(rule.Days, at.DayOfWeek)) return at;
            return null;
        }

        /// <summary>A time that passed while the PC slept is gone: nobody wants last night's rule in the morning.</summary>
        public static bool StillInTime(DateTime due, DateTime now) => now >= due && now - due < TimeSpan.FromMinutes(2);
    }

    internal enum RuleVerdict { Run, TooSoon, ItsOwnDoing, Paused }

    /// <summary>
    /// Keeps rules from setting themselves or each other off for ever. A rule does not hear what happens while it runs and just after, runs once in a
    /// few seconds at most, and is paused when it has run suspiciously often. Times come from a clock that only runs forward. Plain C# for the tests.
    /// </summary>
    internal sealed class RuleGuard
    {
        public static readonly TimeSpan Between = TimeSpan.FromSeconds(5), Echo = TimeSpan.FromSeconds(3);
        public const int MostInAMinute = 5, MostInAnHour = 40;

        private sealed class State { public bool Running, Paused; public TimeSpan? Started, Ended; public readonly Queue<TimeSpan> Starts = new(); }

        private readonly Dictionary<string, State> _states = new();

        private State Of(string id) => _states.TryGetValue(id, out var s) ? s : _states[id] = new();

        public RuleVerdict Ask(string id, TimeSpan now)
        {
            var s = Of(id);
            if (s.Paused) return RuleVerdict.Paused;
            if (s.Running || s.Ended is { } end && now - end < Echo) return RuleVerdict.ItsOwnDoing;
            if (s.Started is { } start && now - start < Between) return RuleVerdict.TooSoon;
            while (s.Starts.Count > 0 && now - s.Starts.Peek() > TimeSpan.FromHours(1)) s.Starts.Dequeue();
            if (s.Starts.Count >= MostInAnHour || s.Starts.Count(t => now - t < TimeSpan.FromMinutes(1)) >= MostInAMinute)
            {
                s.Paused = true;
                return RuleVerdict.Paused;
            }
            return RuleVerdict.Run;
        }

        public void Started(string id, TimeSpan now) { var s = Of(id); (s.Running, s.Started) = (true, now); s.Starts.Enqueue(now); }
        public void Ended(string id, TimeSpan now) { var s = Of(id); (s.Running, s.Ended) = (false, now); }
        public bool IsPaused(string id) => _states.TryGetValue(id, out var s) && s.Paused;
        /// <summary>The user has changed the rule, or switched it off and on.</summary>
        public void Forget(string id) => _states.Remove(id);
    }

    /// <summary>Says when a call began and when it is really over: apps let go of the microphone for a moment now and then.</summary>
    internal sealed class CallEdge
    {
        public static readonly TimeSpan Over = TimeSpan.FromSeconds(10);
        private bool _call;
        private TimeSpan? _quietSince;

        public CallEdge(bool call) => _call = call;

        /// <returns>The news, if any, and how long until it has to be asked again.</returns>
        public (RuleTrigger News, TimeSpan? Again) Step(bool call, TimeSpan now)
        {
            if (call)
            {
                _quietSince = null;
                if (_call) return default;
                _call = true;
                return (RuleTrigger.CallStarts, null);
            }
            if (!_call) return default;
            _quietSince ??= now;
            if (now - _quietSince.Value < Over) return (RuleTrigger.None, Over - (now - _quietSince.Value));
            (_call, _quietSince) = (false, null);
            return (RuleTrigger.CallEnds, null);
        }
    }

    /// <summary>One line of the log: when, which rule, and why it failed (null: it went well).</summary>
    internal readonly record struct RuleRun(DateTime At, string Rule, string Problem);
}
