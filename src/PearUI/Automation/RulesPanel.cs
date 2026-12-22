using System.Windows;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.Shell;
using static PearUI.Automation.PanelParts;

namespace PearUI.Automation;

/// <summary>Settings → Shortcuts: the rules, each with its switch, and what they did last.</summary>
internal static class RulesPanel
{
    private const int Shown = 8;

    public static FrameworkElement Create()
    {
        var panel = new StackPanel();
        var rules = new StackPanel();
        var log = new StackPanel();
        var logLabel = Label(Loc.T("LAST RUNS"));
        var logCard = Card(log);
        panel.Children.Add(Label(Loc.T("WHEN THIS HAPPENS, DO THAT")));
        panel.Children.Add(Card(rules));
        panel.Children.Add(Hint(Loc.T("A rule does what a shortcut can do, by itself. It doesn't start itself again, runs once in five seconds at most, and is paused when it runs too often. A time that passes while the PC sleeps is skipped.")));
        panel.Children.Add(logLabel);
        panel.Children.Add(logCard);

        void Edit(AutomationRule rule)
        {
            var dialog = new RuleDialog(rule) { Owner = Window.GetWindow(panel) };
            if (dialog.ShowDialog() != true) return;
            if (rule == null) AutomationHost.Rules.Add(dialog.Result);
            else if (AutomationHost.Rules.IndexOf(rule) is >= 0 and var i) AutomationHost.Rules[i] = dialog.Result;
            AutomationHost.Edited(dialog.Result);
        }

        void Fill()
        {
            rules.Children.Clear();
            foreach (var rule in AutomationHost.Rules.ToList())
            {
                string name = AutomationHost.NameOf(rule);
                var steps = RuleLogic.StepsOf(rule);
                string does = string.Join(" → ", steps.Select(s => ShortcutActions.Describe(s.Action, s.Arg)));
                if (!string.IsNullOrWhiteSpace(rule.Name)) does = AutomationHost.Describe(rule) + ": " + does;
                if (AutomationHost.IsPaused(rule)) does = Loc.T("Paused: it ran too often. Switch it off and on to use it again.");
                else if (rule.Enabled && rule.When is RuleTrigger.VpnConnects or RuleTrigger.VpnDisconnects && !MenuBar.Vpn.VpnService.Instance.On)
                    does = Loc.T("Needs the VPN item in the menu bar, for Private Internet Access.");
                rules.Children.Add(Row(name, does, Beside(
                    Button(Loc.T("Run Now"), () => AutomationHost.RunNow(rule)),
                    Button(Loc.T("Edit"), () => Edit(rule)),
                    Button(Loc.T("Remove"), () => AutomationHost.Remove(rule)),
                    Switch(rule.Enabled, name, on => { rule.Enabled = on; AutomationHost.Edited(rule); }))));
                rules.Children.Add(new Separator());
            }
            rules.Children.Add(Row(Loc.T("Make a rule"), Loc.T("For example: when a call starts, pause the music."), Button(Loc.T("New Rule…"), () => Edit(null))));

            log.Children.Clear();
            foreach (var run in AutomationHost.Runs.Take(Shown))
            {
                if (log.Children.Count > 0) log.Children.Add(new Separator());
                log.Children.Add(Row(run.Rule, run.Problem ?? Loc.T("Done"), new TextBlock { Text = run.At.ToString("t"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 }));
            }
            logLabel.Visibility = logCard.Visibility = log.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        Keep(panel, Fill, a => AutomationHost.Changed += a, a => AutomationHost.Changed -= a);
        return panel;
    }
}
