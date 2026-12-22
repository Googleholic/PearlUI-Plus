using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.MenuBar;
using PearUI.Native;
using PearUI.Shell;
using Forms = System.Windows.Forms;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Apps whose notifications don't pop up as usual. Made with a right-click on a notification.</summary>
        public List<NotificationRule> NotificationRules { get; set; } = new();
        /// <summary>Notifications with one of these words, separated by commas, pop up during Do Not Disturb too.</summary>
        public string NotificationWords { get; set; } = "";
        /// <summary>One card afterwards with what came during Do Not Disturb or while nobody was at the PC.</summary>
        public bool NotificationSummary { get; set; }
    }
}

namespace PearUI.MenuBar
{
    /// <summary>Keeps what is to be told later and tells it in one banner: when Do Not Disturb ends, when you are back, or for "summary only" apps within the hour. Use it on the UI thread.</summary>
    internal static class NotificationDigest
    {
        private const int Most = 300;
        private static readonly TimeSpan AwayAfter = TimeSpan.FromMinutes(5);

        private static readonly List<NotificationItem> Held = new();
        private static DispatcherTimer _hour;
        private static bool _focus, _away;

        public static NotificationMode ModeOf(string app) => NotificationRules.ModeOf(SettingsStore.Current.NotificationRules, app);

        /// <summary>A notification arrived. Says whether it is to pop up now.</summary>
        public static bool Take(NotificationItem n, bool focus)
        {
            var s = SettingsStore.Current;
            bool away = s.NotificationSummary && Idle() >= AwayAfter;
            var what = NotificationRules.Decide(ModeOf(n.Aumid), focus, away, s.NotificationSummary, focus && NotificationRules.HasWord(s.NotificationWords, n.AppName, n.Title, n.Body));
            if (what.Hold) Hold(n, away);
            return what.Banner;
        }

        private static void Hold(NotificationItem n, bool away)
        {
            Held.Add(n);
            if (Held.Count > Most) Held.RemoveAt(0);
            if (away && !_away) { _away = true; PointerWatch.Start(Back); }
            if (_hour == null)
            {
                _hour = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
                _hour.Tick += (_, _) => Tell();
            }
            if (!_hour.IsEnabled) _hour.Start();
        }

        /// <summary>With every look at the status of the bar.</summary>
        public static void Focus(bool on)
        {
            if (_focus == on) return;
            _focus = on;
            if (!on) Tell();
        }

        private static void Back()
        {
            PointerWatch.Stop(Back);
            _away = false;
            Tell();
        }

        private static void Tell()
        {
            _hour?.Stop();
            if (Held.Count == 0) return;
            if (_focus || _away || GameDetector.IsGameInFront()) { _hour?.Start(); return; }   // later, then
            var still = NotificationService.Instance.Items.Select(i => i.Id).ToHashSet();
            var items = Held.Where(n => still.Contains(n.Id)).Reverse().ToList();   // not those you have dealt with; the newest first
            Held.Clear();
            if (items.Count == 0) return;
            string title = items.Count == 1 ? Loc.T("1 notification while you were busy") : Loc.F("{0} notifications while you were busy", items.Count);
            NotificationBanners.ShowInPlace("summary", title, NotificationRules.Counts(items.Select(i => i.AppName)), () =>
            {
                var area = Forms.Screen.PrimaryScreen.WorkingArea;
                new NotificationSummaryPopup(items).ShowAt(area.Right - 1, area.Top + 8);
            });
        }

        /// <summary>A rule was made or changed from a notification's menu. Comes on the UI thread.</summary>
        public static event Action RulesChanged;

        private static readonly (string Text, NotificationMode Mode)[] Choices =
        {
            ("Show Banners", NotificationMode.Show), ("Only in the Summary", NotificationMode.Summary), ("Quiet (Only in the List)", NotificationMode.Quiet),
        };

        /// <summary>The app's rule in words, or null when its notifications show as usual.</summary>
        public static string RuleText(string app) => ModeOf(app) is var mode && mode == NotificationMode.Show ? null : Loc.T(Choices.First(c => c.Mode == mode).Text);

        private static void Choose(NotificationItem n, NotificationMode to)
        {
            SettingsStore.Current.NotificationRules = NotificationRules.With(SettingsStore.Current.NotificationRules, n.Aumid, n.AppName, to);
            SettingsStore.Save(raiseEvent: false);
            RulesChanged?.Invoke();
        }

        /// <summary>The menu of a notification, for its banner: what is to happen with this app's from now on.</summary>
        public static void ShowMenu(NotificationItem n)
        {
            var mode = ModeOf(n.Aumid);
            Win32.GetCursorPos(out var p);
            new GlassMenu(Choices.Select(c => new GlassMenu.Entry(c.Text, Checked: mode == c.Mode, Action: () => Choose(n, c.Mode)))
                .Prepend(new GlassMenu.Entry(n.AppName, Enabled: false))).ShowAt(p.X, p.Y);
        }

        /// <summary>The same menu for the list. A <see cref="GlassMenu"/> is a window that takes the focus, which closes the popup under it; this one leaves it open.</summary>
        public static ContextMenu MenuInPopup(NotificationItem n)
        {
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = n.AppName }, IsEnabled = false });
            foreach (var (text, to) in Choices)
            {
                var item = new MenuItem { Header = text, Tag = to };
                item.Click += (_, _) => Choose(n, to);
                menu.Items.Add(item);
            }
            menu.Opened += (_, _) =>
            {
                var mode = ModeOf(n.Aumid);
                foreach (MenuItem item in menu.Items) item.IsChecked = item.Tag is NotificationMode own && own == mode;
            };
            return menu;
        }

        [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        private static TimeSpan Idle()
        {
            var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
            return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime)) : TimeSpan.Zero;
        }
    }

    /// <summary>What came meanwhile, by app: how many, and the latest few. A click on an app opens its latest.</summary>
    internal sealed class NotificationSummaryPopup : BarPopup
    {
        private const int Lines = 3;

        public NotificationSummaryPopup(List<NotificationItem> items) : base(370)
        {
            var root = new StackPanel { Margin = new Thickness(10, 12, 10, 10) };
            var title = PopupParts.Title("While you were busy");
            title.Margin = new Thickness(8, 0, 0, 6);
            root.Children.Add(title);
            var list = new StackPanel();
            foreach (var app in items.GroupBy(i => i.AppName).OrderByDescending(g => g.Count()))
            {
                var latest = app.First();
                var texts = new StackPanel();
                var count = PopupParts.Small(app.Count().ToString());
                texts.Children.Add(PopupParts.Line(new TextBlock { Text = app.Key, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }, count));
                foreach (var n in app.Take(Lines))
                {
                    var line = PopupParts.Small(string.IsNullOrWhiteSpace(n.Title) ? n.Body : string.IsNullOrWhiteSpace(n.Body) ? n.Title : n.Title + ": " + n.Body);
                    line.TextWrapping = TextWrapping.NoWrap;
                    line.TextTrimming = TextTrimming.CharacterEllipsis;
                    line.Text = line.Text.ReplaceLineEndings(" ");
                    texts.Children.Add(line);
                }
                var row = new DockPanel();
                if (!string.IsNullOrEmpty(latest.IconSource))
                {
                    var icon = new Image { Width = 28, Height = 28, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top };
                    ShellIcons.LoadInto(icon, latest.IconSource, 96);
                    row.Children.Add(icon);
                }
                row.Children.Add(texts);
                list.Children.Add(PopupParts.Row(row, () => { CloseMenu(); NotificationCards.Open(latest); NotificationService.Instance.Dismiss(latest.Id, clicked: true); }));
            }
            root.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            Content = root;
        }
    }

    /// <summary>The rules' part of Settings → Menu Bar.</summary>
    internal static class NotificationRulesPanel
    {
        public static FrameworkElement Create()
        {
            var s = SettingsStore.Current;
            var rules = new StackPanel();
            void Fill()
            {
                rules.Children.Clear();
                foreach (var rule in s.NotificationRules ?? new())
                {
                    var r = rule;
                    var pick = new ComboBox { Width = 200 };
                    pick.SetResourceReference(FrameworkElement.StyleProperty, "MacCombo");
                    foreach (string text in new[] { "Show Banners", "Quiet (Only in the List)", "Only in the Summary" }) pick.Items.Add(Loc.T(text));   // as in NotificationMode
                    pick.SelectedIndex = (int)r.Mode;
                    pick.SelectionChanged += (_, _) =>
                    {
                        s.NotificationRules = NotificationRules.With(s.NotificationRules, r.App, r.Name, (NotificationMode)pick.SelectedIndex);
                        SettingsStore.Save();
                    };
                    var line = PopupParts.Line(new TextBlock { Text = r.Name.Length > 0 ? r.Name : r.App, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, pick);
                    line.Margin = new Thickness(0, 8, 0, 0);
                    rules.Children.Add(line);
                }
            }
            void Later() => rules.Dispatcher.BeginInvoke(Fill);   // not while the list of a rule that goes is still closing
            var all = PanelParts.Section("NOTIFICATION RULES",
                PanelParts.Check("Show a summary after Do Not Disturb or time away", s.NotificationSummary, on => s.NotificationSummary = on, first: true),
                PanelParts.Hint("One banner with what came meanwhile, by app."),
                PanelParts.Field("Always show", s.NotificationWords, v => s.NotificationWords = v),
                PanelParts.Hint("Notifications with one of these words, separated by commas, pop up during Do Not Disturb too."),
                rules,
                PanelParts.Hint("Right-click a notification to choose what its app may do."));
            all.Loaded += (_, _) => { SettingsStore.Changed += Later; NotificationDigest.RulesChanged += Later; Fill(); };
            all.Unloaded += (_, _) => { SettingsStore.Changed -= Later; NotificationDigest.RulesChanged -= Later; };
            return all;
        }
    }
}
