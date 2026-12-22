using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PearUI.Core;
using PearUI.MenuBar.ClaudeUsage;

namespace PearUI.MenuBar;

/// <summary>Claude's limits in the menu bar. Not there without Claude Code on this PC, or while it is switched off.</summary>
public partial class MenuBarWindow
{
    private Button _claudeButton;

    private Button MakeClaudeButton()
    {
        var item = new ClaudeBarItem();
        _claudeButton = new Button { Style = (Style)FindResource("BarButton"), Content = item };
        _claudeButton.Click += Claude_Click;

        void Show()
        {
            var usage = ClaudeUsageService.Instance;
            _claudeButton.Visibility = usage.On ? Visibility.Visible : Visibility.Collapsed;
            var view = usage.View;
            item.Show(view?.Weekly, view?.Monthly);
            var sessions = ClaudeSessionsService.Instance;
            item.ShowSessions(sessions.Working, sessions.AnyNeedsYou);
            string text = view?.Weekly == null ? Loc.T("Claude usage")
                : Loc.F("Claude usage: {0} of the week, about {1} of the month", UsageText.Percent(view.Weekly), UsageText.Percent(view.Monthly));
            if (sessions.Working > 0) text += "\n" + Loc.F("Sessions working: {0}", sessions.Working);
            var wanting = sessions.Sessions.Where(sessions.NeedsYou).Select(s => s.Name).ToList();
            if (wanting.Count > 0) text += "\n" + Loc.F("Needs you: {0}", string.Join(", ", wanting));
            _claudeButton.ToolTip = text;
            AutomationProperties.SetName(_claudeButton, text);
        }
        void Update()
        {
            var before = (_claudeButton.Visibility, item.Width);
            Show();
            if (before == (_claudeButton.Visibility, item.Width)) return;
            UpdateOverflowButton();
            FitMedia();
        }
        ClaudeUsageService.Instance.Start();
        Show();
        ClaudeUsageService.Instance.Changed += Update;
        ClaudeSessionsService.Instance.Changed += Update;
        Closed += (_, _) => { ClaudeUsageService.Instance.Changed -= Update; ClaudeSessionsService.Instance.Changed -= Update; };
        return _claudeButton;
    }

    private void Claude_Click(object sender, RoutedEventArgs e) => ToggleBarPopup(_claudeButton, () => new ClaudeUsagePopup());

    /// <summary>Opens the card on the display banners show on, under its item in the bar, or in the corner while that is not there to see.</summary>
    internal static void ShowClaudeUsage()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        var bar = Application.Current.Windows.OfType<MenuBarWindow>().FirstOrDefault(b => b._screen.DeviceName == screen.DeviceName && b.IsVisible && !b._autoHidden);
        if (bar?._popup is ClaudeUsagePopup) return;   // open already: a second click on its item would close it
        if (bar?._claudeButton.IsVisible == true) { bar.Claude_Click(bar._claudeButton, null); return; }
        var area = screen.WorkingArea;
        new ClaudeUsagePopup().ShowAt(area.Right - 1, area.Top + 8);   // moved in as far as it needs
    }
}
