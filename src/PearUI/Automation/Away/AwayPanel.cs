using System.Windows;
using System.Windows.Controls;
using PearUI.Core;
using static PearUI.Automation.PanelParts;

namespace PearUI.Automation.Away;

/// <summary>Settings → General: notifications to Telegram while the user is away.</summary>
internal static class AwayPanel
{
    private static AppSettings S => SettingsStore.Current;

    public static FrameworkElement Create()
    {
        var panel = new StackPanel();
        var main = new StackPanel();
        var apps = new StackPanel();
        var state = Hint("");
        bool? saved = null;   // not looked yet

        panel.Children.Add(Label(Loc.T("ALERTS WHEN YOU ARE AWAY")));
        panel.Children.Add(Card(main));
        panel.Children.Add(state);
        panel.Children.Add(Label(Loc.T("SEND ALERTS FROM")));
        panel.Children.Add(Card(apps));
        panel.Children.Add(Hint(Loc.T("What leaves this PC: the message goes to Telegram's servers, which can read it, and from there to your chat. By default it only says which app sent a notification. With the text included, that can be private messages and sign-in codes. Nothing is sent while you use the PC, and 20 messages an hour at most.")));
        panel.Children.Add(Hint(Loc.T("Your bot's token is encrypted by Windows for your account on this PC. It is not in the settings file or in any log. To make a bot, write to @BotFather in Telegram, then send your new bot a message.")));

        void Say(string text) { state.Text = text ?? ""; state.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible; }

        static Border Plate(Control box)
        {
            var plate = new Border { Child = box, Width = 240, Height = 34, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
            plate.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
            return plate;
        }

        void FillMain()
        {
            main.Children.Clear();
            main.Children.Add(Row(Loc.T("Send alerts to Telegram"), Loc.T("When nobody has used the PC for a while, or it is locked."),
                Switch(S.AwayAlertsOn, Loc.T("Send alerts to Telegram"), on => { S.AwayAlertsOn = on; SettingsStore.Save(); })));
            main.Children.Add(new Separator());
            if (saved == true)
            {
                var test = Button(Loc.T("Send a Test Message"), () => { });
                test.Click += async (_, _) =>
                {
                    test.IsEnabled = false;
                    Say(Loc.T("Sending…"));
                    Say(await AwayAlerts.TestAsync());
                    test.IsEnabled = true;
                };
                main.Children.Add(Row(Loc.T("Your bot"), Loc.T("Saved"), Beside(test, Button(Loc.T("Remove"), async () =>
                {
                    if (!await Task.Run(TelegramAccount.Forget)) { Say(Loc.T("That could not be saved.")); return; }
                    saved = false;
                    S.AwayAlertsOn = false;
                    SettingsStore.Save();
                    Say(null);
                    FillMain();
                }))));
            }
            else if (saved == false)
            {
                var token = new PasswordBox { VerticalAlignment = VerticalAlignment.Center };
                var chat = new TextBox { VerticalAlignment = VerticalAlignment.Center };
                foreach (Control box in new Control[] { token, chat })
                {
                    box.Padding = new Thickness(8, 5, 8, 5);
                    box.BorderThickness = new Thickness(0);
                    box.Background = System.Windows.Media.Brushes.Transparent;
                    box.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
                }
                token.SetResourceReference(PasswordBox.CaretBrushProperty, "Brush.Text");
                chat.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
                System.Windows.Automation.AutomationProperties.SetName(token, Loc.T("Bot token"));
                System.Windows.Automation.AutomationProperties.SetName(chat, Loc.T("Chat number"));
                main.Children.Add(Row(Loc.T("Bot token"), Loc.T("From @BotFather"), Plate(token)));
                main.Children.Add(new Separator());
                main.Children.Add(Row(Loc.T("Chat number"), Loc.T("Your own number in Telegram, or a group's (starts with a minus sign)"), Plate(chat)));
                main.Children.Add(new Separator());
                main.Children.Add(Row("", null, Button(Loc.T("Save"), async () =>
                {
                    string t = token.Password.Trim(), c = chat.Text.Trim();
                    if (!AwayLogic.LooksLikeToken(t)) { Say(Loc.T("That doesn't look like a bot token.")); return; }
                    if (!AwayLogic.LooksLikeChat(c)) { Say(Loc.T("That doesn't look like a chat number.")); return; }
                    if (!await Task.Run(() => TelegramAccount.Write(t, c))) { Say(Loc.T("That could not be saved.")); return; }
                    token.Clear();
                    saved = true;
                    AwayAlerts.AccountChanged();
                    Say(null);
                    FillMain();
                })));
            }
            main.Children.Add(new Separator());
            var minutes = new[] { 1, 5, 10, 15, 30, 60 }.Append(S.AwayAfterMinutes).Distinct().Order().Select(m => (m, m == 1 ? Loc.T("1 minute") : Loc.F("{0} minutes", m)));
            main.Children.Add(Row(Loc.T("Away after"), null, Combo(Loc.T("Away after"), minutes, S.AwayAfterMinutes, m => { S.AwayAfterMinutes = m; SettingsStore.Save(raiseEvent: false); })));
            main.Children.Add(new Separator());
            main.Children.Add(Row(Loc.T("Include the title and the text"), Loc.T("Off: only the name of the app is sent."),
                Switch(S.AwaySendText, Loc.T("Include the title and the text"), on => { S.AwaySendText = on; SettingsStore.Save(raiseEvent: false); })));
        }

        int filling = 0;
        async void FillApps()
        {
            int mine = ++filling;
            var chosen = S.AwayApps ??= new();
            var known = chosen.Concat(NotificationService.Instance.Items.Select(n => new AwayApp { Key = AwayAlerts.KeyOf(n), Name = n.AppName })).Where(a => a?.Key != AwayAlerts.Own).ToList();
            var named = await Task.Run(() => AwayLogic.Listed(known, AwayNames.Of));
            if (mine != filling) return;   // asked again meanwhile
            apps.Children.Clear();
            foreach (var app in named.Prepend(new AwayApp { Key = AwayAlerts.Own, Name = AwayAlerts.Own }))
            {
                if (apps.Children.Count > 0) apps.Children.Add(new Separator());
                apps.Children.Add(Row(app.Name, app.Key == AwayAlerts.Own ? Loc.T("Its own alerts: a timer that is over, Claude waiting for you") : null, Switch(chosen.Any(a => a?.Key == app.Key), app.Name, on =>
                {
                    chosen.RemoveAll(a => a == null || a.Key == app.Key);
                    if (on) chosen.Add(app);
                    SettingsStore.Save(raiseEvent: false);
                })));
            }
            apps.Children.Add(new Separator());
            apps.Children.Add(Row(Loc.T(S.CustomNotifications ? "An app shows up here once it has sent a notification." : "Other apps need PearUI's own notifications switched on."), null));
        }

        FillMain();
        Say(AwayAlerts.Problem);
        Keep(panel, FillApps, a => { NotificationService.Instance.Changed += a; AppCatalog.Instance.Loaded += a; }, a => { NotificationService.Instance.Changed -= a; AppCatalog.Instance.Loaded -= a; });
        Action problem = () => Say(AwayAlerts.Problem);
        panel.Loaded += async (_, _) =>
        {
            AwayAlerts.Changed -= problem;
            AwayAlerts.Changed += problem;
            if (saved != null) return;
            saved = await Task.Run(TelegramAccount.Read) != null;
            FillMain();
        };
        panel.Unloaded += (_, _) => AwayAlerts.Changed -= problem;
        return panel;
    }
}
