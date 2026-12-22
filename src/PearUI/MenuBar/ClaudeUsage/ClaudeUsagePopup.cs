using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.MenuBar.ClaudeUsage;

/// <summary>Claude's limits: who is signed in, the week, the month and the session, and how old the numbers are.</summary>
public sealed class ClaudeUsagePopup : BarPopup
{
    private const string UsagePage = "https://claude.ai/settings/usage";

    private sealed class Limit
    {
        public readonly StackPanel Root = new() { Margin = new Thickness(0, 16, 0, 0) };
        private readonly TextBlock _sub = Soft(), _percent = new() { FontSize = 13, FontWeight = FontWeights.SemiBold }, _below = Soft();
        private readonly ClaudeUsageBar _bar = new() { Margin = new Thickness(0, 8, 0, 0) };
        private readonly string _name;

        public Limit(string name)
        {
            _name = name;
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 9, 0) });
            _sub.VerticalAlignment = VerticalAlignment.Bottom;
            left.Children.Add(_sub);
            _below.Margin = new Thickness(0, 6, 0, 0);
            Root.Children.Add(PopupParts.Line(left, _percent));
            Root.Children.Add(_bar);
            Root.Children.Add(_below);
        }

        public void Show(double? percent, double? pace, string sub, string below = null)
        {
            Root.Visibility = percent == null ? Visibility.Collapsed : Visibility.Visible;
            if (percent == null) return;
            _sub.Text = sub;
            _percent.Text = UsageText.Percent(percent);
            _bar.Show(percent, pace);
            _bar.ToolTip = pace == null ? null : Loc.T("The mark is where even use would be by now.");
            _below.Text = below ?? "";
            _below.Visibility = string.IsNullOrEmpty(below) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(_bar, $"{Loc.T(_name)} {_percent.Text}, {sub}");
        }
    }

    /// <summary>One session: a dot for its state, its name and folder, and for how long.</summary>
    private sealed class SessionRow
    {
        public readonly Border Root;
        private readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 5, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        private readonly TextBlock _title = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis }, _place = Soft(), _state = Soft();
        private ClaudeSession _session;

        public SessionRow(Action<ClaudeSession> open)
        {
            _place.TextTrimming = TextTrimming.CharacterEllipsis;
            _state.Margin = new Thickness(10, 0, 0, 0);
            var texts = new StackPanel();
            texts.Children.Add(_title);
            texts.Children.Add(_place);
            var line = new DockPanel();
            DockPanel.SetDock(_state, System.Windows.Controls.Dock.Right);
            line.Children.Add(_dot);
            line.Children.Add(_state);
            line.Children.Add(texts);
            Root = PopupParts.Row(line, () => open(_session));
            var mute = new MenuItem();
            mute.Click += (_, _) => ClaudeSessionsService.Instance.Mute(_session, !ClaudeMutes.Has(_session));
            Root.ContextMenu = new ContextMenu();
            Root.ContextMenu.Items.Add(mute);
            Root.ContextMenu.Opened += (_, _) => mute.Header = ClaudeMutes.Has(_session) ? "Unmute This Session" : "Mute This Session";
        }

        public void Show(ClaudeSession session, bool needsYou, DateTimeOffset now)
        {
            if (session != _session)
            {
                _title.Text = session.Name;
                _place.Text = session.Place;
                _place.Visibility = _place.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Root.ToolTip = session.Folder.Length > 0 ? session.Folder : null;
                _session = session;
            }
            string state = Loc.T(session.State switch { SessionState.Working => "Working", SessionState.Waiting => "Waiting for you", _ => needsYou ? "Finished" : "Idle" });
            _state.Text = state + " " + UsageText.Ago(now - session.Since);
            if (ClaudeMutes.Has(session)) _state.Text += " · " + Loc.T("Muted");
            if (needsYou) _dot.Fill = ClaudeLook.Amber;
            else _dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, session.State == SessionState.Working ? "Brush.Text" : "Brush.SliderTrack");
            AutomationProperties.SetName(Root, $"{session.Name}, {session.Place}, {_state.Text}");
        }
    }

    private readonly StackPanel _sessions = new() { Margin = new Thickness(0, 16, 0, 0) }, _sessionRows = new();
    private readonly TextBlock _working = Soft();
    private readonly Dictionary<int, SessionRow> _rows = new();
    private readonly TextBlock _name = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, _mail = Soft(), _plan = Soft();
    private readonly Limit _week = new("Weekly"), _month = new("Monthly"), _session = new("Session");
    private readonly TextBlock _note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap }, _synced = Soft();
    private readonly Button _refresh, _signIn;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };   // "Synced 4s ago", only while the card is open

    public ClaudeUsagePopup() : base(340)
    {
        var usage = ClaudeUsageService.Instance;
        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };

        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _mail.TextTrimming = TextTrimming.CharacterEllipsis;
        who.Children.Add(_name);
        who.Children.Add(_mail);
        var head = new DockPanel();
        // The round badge of Control Center's rows, with the mark for its symbol.
        var badge = new Grid { Width = 34, Height = 34, Margin = new Thickness(0, 0, 10, 0) };
        var circle = new System.Windows.Shapes.Ellipse();
        circle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.TileIcon");
        badge.Children.Add(circle);
        badge.Children.Add(new ClaudeMark(20) { HorizontalAlignment = HorizontalAlignment.Center });
        _plan.Margin = new Thickness(10, 0, 0, 0);
        _plan.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_plan, System.Windows.Controls.Dock.Right);
        head.Children.Add(badge);
        head.Children.Add(_plan);
        head.Children.Add(who);
        root.Children.Add(head);

        foreach (var limit in new[] { _week, _month, _session }) root.Children.Add(limit.Root);
        _note.Margin = new Thickness(0, 16, 0, 0);
        root.Children.Add(_note);
        // The signing in happens there, between the user and Claude Code: PearUI only opens the terminal.
        _signIn = new Button { Content = "Open Claude in a Terminal", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        _signIn.SetResourceReference(StyleProperty, "AccentButton");
        _signIn.Click += (_, _) => { CloseMenu(); RunClaude(); };
        root.Children.Add(_signIn);

        _sessions.Children.Add(PopupParts.Line(new TextBlock { Text = "Sessions", FontSize = 13, FontWeight = FontWeights.SemiBold }, _working));
        // The rows' hover reaches past the text on both sides, so names line up with the rest of the card. About six rows show at once.
        _sessions.Children.Add(new ScrollViewer { Content = _sessionRows, MaxHeight = 294, Margin = new Thickness(-8, 4, -8, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        root.Children.Add(_sessions);

        _synced.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _refresh = Tool("\uE72C", "Refresh", usage.Refresh);
        buttons.Children.Add(_refresh);
        buttons.Children.Add(Tool("\uE8A7", "Open the usage page on claude.ai", () => { CloseMenu(); Launch.Open(UsagePage); }));
        buttons.Children.Add(Tool("\uE713", "Settings", () => { CloseMenu(); App.Instance.ShowSettings("MenuBar"); }));
        var foot = PopupParts.Line(_synced, buttons);
        foot.Margin = new Thickness(0, 16, 0, 2);   // the glass rim takes 2 of the height: from here, not from the round buttons
        root.Children.Add(foot);
        Content = root;

        Fill();
        _clock.Tick += (_, _) => Fill();
        usage.Changed += Update;
        ClaudeSessionsService.Instance.Changed += Update;
        Closed += (_, _) => { _clock.Stop(); usage.Changed -= Update; ClaudeSessionsService.Instance.Changed -= Update; };
    }

    protected override void OnShown()
    {
        _clock.Start();
        ClaudeUsageService.Instance.CardOpened();
        ClaudeSessionsService.Instance.CardOpened();
    }

    private void Update()
    {
        Fill();
        if (!IsLoaded || Content is not UIElement content) return;
        content.Measure(new Size(Width, double.PositiveInfinity));
        double height = Math.Ceiling(content.DesiredSize.Height);
        if (Math.Abs(height - Height) >= 1) Height = height;   // a limit or a note came or went
    }

    private void FillSessions(DateTimeOffset now)
    {
        var service = ClaudeSessionsService.Instance;
        var all = service.Sessions;
        _sessions.Visibility = all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _working.Text = Loc.F("{0} working", service.Working);
        foreach (int gone in _rows.Keys.Except(all.Select(s => s.Pid)).ToList()) _rows.Remove(gone);
        foreach (var s in all)
        {
            if (!_rows.TryGetValue(s.Pid, out var row)) _rows[s.Pid] = row = new(OpenSession);
            row.Show(s, service.NeedsYou(s), now);
        }
        var order = all.Select(s => _rows[s.Pid].Root).ToList();
        if (order.SequenceEqual(_sessionRows.Children.Cast<Border>())) return;
        _sessionRows.Children.Clear();
        foreach (var row in order) _sessionRows.Children.Add(row);
    }

    private void OpenSession(ClaudeSession session)
    {
        if (ClaudeSessionsService.Instance.Open(session)) CloseMenu();
    }

    private void Fill()
    {
        FillSessions(DateTimeOffset.Now);
        var usage = ClaudeUsageService.Instance;
        var view = usage.View;
        var now = DateTimeOffset.Now;

        _name.Text = usage.Account?.Name ?? usage.Account?.Email ?? "Claude";
        _mail.Text = usage.Account?.Name == null ? "" : usage.Account.Email ?? "";
        _mail.Visibility = _mail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _plan.Text = usage.Account?.Plan ?? "";

        string Resets(DateTimeOffset? at) => at is { } t ? Loc.F("Resets in {0}", UsageText.Left(t - now)) : "";
        string week = Resets(view?.WeeklyResets);
        if (view?.WeeklyEstimated == true) week = Loc.T("Estimate") + (week.Length > 0 ? " · " + week : "");
        _week.Show(view?.Weekly, view?.WeeklyPace, week, view == null ? null : string.Join("  ·  ", view.Models.Where(m => m.Percent > 0).Take(3).Select(m => m.Name + " " + UsageText.Percent(m.Percent))));
        _month.Show(view?.Monthly, view?.MonthlyPace, view?.MonthlySince is { } since ? Loc.F("Estimate since {0}", since.ToString("d MMM", CultureInfo.CurrentCulture)) : Loc.T("Estimate"));
        _session.Show(view?.Session, view?.SessionPace, Resets(view?.SessionResets));

        _note.Text = usage.State switch
        {
            UsageState.NotSignedIn => Loc.T("Claude Code isn't signed in on this PC, so the limits can't be read. Run claude in a terminal and type /login."),
            UsageState.SignInExpired => Loc.T("Claude Code's sign-in has run out. Run claude in a terminal to renew it."),
            UsageState.Refused => Loc.T("Anthropic didn't accept Claude Code's sign-in. Run claude in a terminal and type /login."),
            UsageState.RateLimited => Loc.T("Anthropic asked to wait a while before the next check."),
            UsageState.Offline => Loc.T("Anthropic couldn't be reached."),
            UsageState.Unreadable => Loc.T("Anthropic's answer wasn't understood."),
            _ => "",
        };
        _note.Visibility = _note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _signIn.Visibility = usage.State is UsageState.NotSignedIn or UsageState.SignInExpired or UsageState.Refused ? Visibility.Visible : Visibility.Collapsed;

        // Without a sign-in there is nothing to sync, and the note above says what to do. An older reading still says how old it is when the sign-in ran out.
        _synced.Text = usage.State == UsageState.NotSignedIn || _signIn.Visibility == Visibility.Visible && view?.SyncedAt == null ? ""
            : usage.Syncing ? Loc.T("Syncing…") : view?.SyncedAt is { } at ? Loc.F("Synced {0} ago", UsageText.Ago(now - at)) : Loc.T("Not synced yet");
        _refresh.Opacity = usage.Syncing ? 0.4 : 1;
    }

    private static async void RunClaude()
    {
        try
        {
            await Terminal.ShellCatalog.LookAsync();
            Terminal.TerminalWindow.RunLine(Terminal.ShellCatalog.Default(), "claude");
        }
        catch (Exception ex) { ErrorLog.Note(ex); Launch.Terminal(); }
    }

    private static TextBlock Soft()
    {
        var text = new TextBlock { FontSize = 12 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.SecondaryText");
        return text;
    }

    private static Button Tool(string glyph, string name, Action click)
    {
        var button = new Button { Content = new GlassIcon { Text = glyph, Size = 16 }, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = Loc.T(name) };
        button.SetResourceReference(StyleProperty, "RoundButton");
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, Loc.T(name));
        return button;
    }
}
