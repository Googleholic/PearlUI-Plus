using System.Diagnostics;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Automation;

/// <summary>
/// "When this happens, do that": runs the user's rules. <see cref="RuleSources"/> brings the news, <see cref="RuleGuard"/> keeps rules from
/// setting each other off for ever, and the steps are those of shortcuts. Listens to nothing while there is no rule. UI thread.
/// </summary>
internal static class AutomationHost
{
    private const int KeepRuns = 30, MostWaiting = 10;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly RuleGuard Guard = new();
    private static readonly List<AutomationRule> Waiting = new();
    private static readonly List<RuleRun> Log = new();
    private static RuleSources _sources;
    private static string _listening = "";
    private static bool _started, _working;

    /// <summary>A rule has run, was paused or was changed.</summary>
    public static event Action Changed;

    /// <summary>The last runs since PearlUI+ started, newest first. Not kept on the drive.</summary>
    public static IReadOnlyList<RuleRun> Runs => Log;

    public static List<AutomationRule> Rules => SettingsStore.Current.AutomationRules ??= new();

    public static bool IsPaused(AutomationRule rule) => Guard.IsPaused(rule.Id);

    public static void Start()
    {
        if (_started) return;
        _started = true;
        SettingsStore.Changed += Listen;
        Listen();
        Away.AwayAlerts.Start();
    }

    /// <summary>Listens for what the rules need. Settings change often for other reasons: then nothing is done.</summary>
    private static void Listen()
    {
        Rules.RemoveAll(r => r == null);
        string now = string.Join("|", Rules.Where(r => r.Enabled).Select(r => $"{r.Id},{r.When},{r.Value},{r.Days}"));
        if (now == _listening) return;
        _listening = now;
        try { (_sources ??= new RuleSources(Happened)).Listen(Rules); }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>The user changed, made or switched a rule.</summary>
    public static void Edited(AutomationRule rule)
    {
        Guard.Forget(rule.Id);
        SettingsStore.Save();
        Listen();
        Changed?.Invoke();
    }

    public static void Remove(AutomationRule rule)
    {
        Rules.Remove(rule);
        Waiting.Remove(rule);
        Edited(rule);
    }

    private static void Happened(RuleTrigger what, string value)
    {
        // A time is for the rules that asked for it, by their id.
        foreach (var rule in Rules.Where(r => what == RuleTrigger.Time ? r.Enabled && r.Id == value : RuleLogic.Matches(r, what, value)).ToList())
        {
            bool before = Guard.IsPaused(rule.Id);
            var verdict = Guard.Ask(rule.Id, Clock.Elapsed);
            if (verdict == RuleVerdict.Run) Queue(rule);
            else if (verdict == RuleVerdict.Paused && !before)
            {
                string why = Loc.T("Paused: it ran too often. Switch it off and on to use it again.");
                Note(rule, why);
                ShortcutToast.Show("", NameOf(rule) + ": " + why, longer: true);
            }
        }
    }

    /// <summary>"Run Now" in Settings.</summary>
    public static void RunNow(AutomationRule rule) => Queue(rule);

    private static void Queue(AutomationRule rule)
    {
        if (Waiting.Contains(rule) || Waiting.Count >= MostWaiting) return;
        Waiting.Add(rule);
        if (!_working) Work();
    }

    private static async void Work()
    {
        _working = true;
        try
        {
            while (Waiting.Count > 0)
            {
                var rule = Waiting[0];
                Waiting.RemoveAt(0);
                try { await Run(rule); }
                catch (Exception ex) { ErrorLog.Note(ex); }
            }
        }
        finally { _working = false; }
    }

    private static async Task Run(AutomationRule rule)
    {
        var steps = RuleLogic.StepsOf(rule);
        if (steps.Count == 0) return;
        if (RuleLogic.ShutsTheUserOut(rule)) { Note(rule, Loc.T(ShutOut)); return; }   // written into the file by hand
        Guard.Started(rule.Id, Clock.Elapsed);
        try
        {
            if (!steps.Any(s => s.Action is "copytext" or "screenshot")) ShortcutToast.Show("", NameOf(rule));   // the popup would be in the picture
            (int FailedAt, string Why)? end;
            while ((end = await ShortcutChain.RunSteps(steps)) == null) await ShortcutChain.Idle;   // a shortcut of the user's is at work
            string problem = end.Value.FailedAt < 0 ? null
                : Loc.F("Stopped at step {0}, {1}: {2}", end.Value.FailedAt + 1, ShortcutActions.Describe(steps[end.Value.FailedAt].Action, steps[end.Value.FailedAt].Arg), end.Value.Why);
            Note(rule, problem);
            if (problem != null) ShortcutToast.Show("", problem, longer: true);
        }
        finally { Guard.Ended(rule.Id, Clock.Elapsed); }
    }

    private static void Note(AutomationRule rule, string problem)
    {
        Log.Insert(0, new(DateTime.Now, NameOf(rule), problem));
        if (Log.Count > KeepRuns) Log.RemoveAt(Log.Count - 1);
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- in words
    public const string ShutOut = "This would lock the PC or put it to sleep each time you come back to it.";

    public static string NameOf(AutomationRule rule) => string.IsNullOrWhiteSpace(rule.Name) ? Describe(rule) : rule.Name;

    public static string Describe(AutomationRule rule)
    {
        string value = rule.Value?.Trim() ?? "";
        return rule.When switch
        {
            RuleTrigger.AppOpens => Loc.F("When {0} opens", ShortcutActions.AppName(value)),
            RuleTrigger.AppQuits => Loc.F("When {0} quits", ShortcutActions.AppName(value)),
            RuleTrigger.WifiJoined when value.Length > 0 => Loc.F("When the PC joins the Wi-Fi network {0}", value),
            RuleTrigger.WifiLeft when value.Length > 0 => Loc.F("When the PC leaves the Wi-Fi network {0}", value),
            RuleTrigger.Time => Loc.F(rule.Days switch { RuleDays.Weekdays => "Monday to Friday at {0}", RuleDays.Weekend => "Saturday and Sunday at {0}", _ => "Every day at {0}" }, value),
            _ => Loc.T(Title(rule.When)),
        };
    }

    /// <summary>For the list to choose from, in English.</summary>
    public static string Title(RuleTrigger what) => what switch
    {
        RuleTrigger.AppOpens => "When an app opens",
        RuleTrigger.AppQuits => "When an app quits",
        RuleTrigger.DisplayConnected => "When a display is connected",
        RuleTrigger.DisplayDisconnected => "When a display is disconnected",
        RuleTrigger.WifiJoined => "When the PC joins a Wi-Fi network",
        RuleTrigger.WifiLeft => "When the PC leaves a Wi-Fi network",
        RuleTrigger.Locked => "When the PC is locked",
        RuleTrigger.Unlocked => "When the PC is unlocked",
        RuleTrigger.Wakes => "When the PC wakes up",
        RuleTrigger.Time => "At a time of day",
        RuleTrigger.CallStarts => "When a call starts",
        RuleTrigger.CallEnds => "When a call ends",
        RuleTrigger.VpnConnects => "When the VPN connects",
        RuleTrigger.VpnDisconnects => "When the VPN disconnects",
        _ => "",
    };
}
