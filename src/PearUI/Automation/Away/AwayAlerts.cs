using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using PearUI.Core;
using PearUI.MenuBar;

namespace PearUI.Automation.Away;

/// <summary>
/// Sends chosen notifications to the user's own Telegram bot while nobody is at the PC. Off until it is switched on, and it only looks how long
/// the user has been away when a notification comes, so it costs nothing in between. UI thread.
/// </summary>
internal static class AwayAlerts
{
    /// <summary>PearlUI+'s own alerts: a timer that is over, Claude waiting for an answer.</summary>
    public const string Own = "PearlUI+";
    private const int MostWaiting = 10;

    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    private static readonly DispatcherTimer Look = new(DispatcherPriority.Background);
    private static readonly List<AwayAlert> Waiting = new();
    private static readonly HourCap Cap = new(AwayLogic.MostInAnHour);
    private static TimeSpan? _locked;
    private static bool _on, _sending;
    private static int _failures;
    private static string _problem;

    private static AppSettings S => SettingsStore.Current;
    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>Why nothing is sent at the moment, translated; null when all is well.</summary>
    public static string Problem { get => _problem; private set { if (_problem == value) return; _problem = value; Changed?.Invoke(); } }
    public static event Action Changed;

    public static void Start()
    {
        Look.Tick += (_, _) => { Look.Stop(); Send(); };
        SettingsStore.Changed += Apply;
        Apply();
    }

    private static void Apply()
    {
        if (S.AwayAlertsOn == _on) return;
        _on = S.AwayAlertsOn;
        if (_on)
        {
            NotificationService.Instance.Arrived += OnNotification;
            NotificationBanners.OwnShown += OnOwn;
            SystemEvents.SessionSwitch += OnSession;
            return;
        }
        NotificationService.Instance.Arrived -= OnNotification;
        NotificationBanners.OwnShown -= OnOwn;
        SystemEvents.SessionSwitch -= OnSession;
        Look.Stop();
        Waiting.Clear();
        _locked = null;
        Problem = null;
    }

    /// <summary>The bot, the chat or the switch was changed: what went wrong before no longer counts.</summary>
    public static void AccountChanged() { _failures = 0; Problem = null; }

    private static void OnSession(object sender, SessionSwitchEventArgs e)
    {
        var at = Now;
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        Look.Dispatcher.BeginInvoke(() => _locked = e.Reason == SessionSwitchReason.SessionLock ? at : null);
    }

    public static string KeyOf(NotificationItem n) => string.IsNullOrEmpty(n.Aumid) ? n.AppName : n.Aumid;

    private static void OnNotification(NotificationItem n) => Heard(KeyOf(n), n.AppName, n.Title, n.Body);
    private static void OnOwn(string title, string body) => Heard(Own, Own, title, body);

    private static void Heard(string key, string app, string title, string body)
    {
        if (key == null || S.AwayApps?.Any(a => a?.Key == key) != true) return;
        Waiting.Add(new(app, title, body, Now, key));
        if (Waiting.Count > MostWaiting) Waiting.RemoveAt(0);
        if (!Look.IsEnabled) Send();
    }

    /// <summary>When the user last touched the PC, on the same clock as <see cref="Now"/>.</summary>
    private static TimeSpan LastInput()
    {
        var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? Now - TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime)) : Now;
    }

    private static async void Send()
    {
        if (_sending) return;
        _sending = true;
        try
        {
            var after = TimeSpan.FromMinutes(Math.Clamp(S.AwayAfterMinutes, 1, 240));
            while (_on && Waiting.Count > 0)
            {
                var (now, input) = (Now, LastInput());
                Waiting.RemoveAll(a => AwayLogic.Decide(a.At, input, _locked, now, after) == AwayMove.Drop);
                if (Waiting.Count == 0) return;
                var alert = Waiting[0];
                if (AwayLogic.Decide(alert.At, input, _locked, now, after) == AwayMove.Wait)
                {
                    var since = _locked is { } l && l < input ? l : input;
                    LookIn(since + after - now + TimeSpan.FromSeconds(1));
                    return;
                }
                int left = Cap.Left(now);
                if (left <= 0) { Waiting.Clear(); return; }   // the last message said so
                if (await Task.Run(TelegramAccount.Read) is not { } account)
                {
                    Waiting.Clear();
                    Problem = Loc.T("No bot is saved yet.");
                    return;
                }
                var named = alert.Key == Own ? alert : alert with { App = await Task.Run(() => AwayNames.Of(alert.Key, alert.App)) };
                string text = AwayLogic.Message(named, S.AwaySendText, app => Loc.F("{0} sent a notification to your PC.", app));
                if (left == 1) text += "\n\n" + Loc.T("That was the last one for this hour. Anything more waits on the PC.");
                var reply = await TelegramSender.SendAsync(account.Token, account.Chat, text);
                if (!_on) return;
                Cap.Sent(Now);   // a failed one counts too: Telegram may have had it
                if (reply.End == TelegramEnd.Sent)
                {
                    _failures = 0;
                    Problem = null;
                    Waiting.Remove(alert);
                    continue;
                }
                Problem = Describe(reply.End);
                var wait = reply.End switch
                {
                    TelegramEnd.SlowDown => reply.Wait,
                    TelegramEnd.NoAnswer => AwayLogic.Retry(++_failures),
                    _ => null,   // asking again won't help
                };
                if (wait is { } w) LookIn(w);
                else { _failures = 0; Waiting.Clear(); }
                return;
            }
        }
        catch (Exception ex) { ErrorLog.Note(ex); }
        finally { _sending = false; }
    }

    private static void LookIn(TimeSpan wait)
    {
        Look.Stop();
        Look.Interval = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait;
        Look.Start();
    }

    /// <summary>"Send a Test Message". What came of it, for the user.</summary>
    public static async Task<string> TestAsync()
    {
        if (await Task.Run(TelegramAccount.Read) is not { } account) return Loc.T("No bot is saved yet.");
        if (Cap.Left(Now) <= 0) return Loc.T("That is enough messages for this hour.");
        Cap.Sent(Now);
        var reply = await TelegramSender.SendAsync(account.Token, account.Chat, Loc.T("This is a test from PearlUI+. Alerts will arrive here."));
        if (reply.End != TelegramEnd.Sent) return Describe(reply.End);
        AccountChanged();
        return Loc.T("Sent. Look at Telegram.");
    }

    private static string Describe(TelegramEnd end) => Loc.T(end switch
    {
        TelegramEnd.WrongToken => "Telegram doesn't know this bot. Check the token.",
        TelegramEnd.WrongChat => "Telegram didn't accept the chat. Check the chat number, and write to your bot once first.",
        TelegramEnd.SlowDown => "Telegram asks to wait a while.",
        _ => "Telegram can't be reached.",
    });
}
