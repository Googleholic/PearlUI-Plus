using System.Text.Json;
using System.Text.RegularExpressions;
using PearUI.Automation.Away;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>Send notifications to the user's own Telegram bot while nobody is at the PC. The bot's token is not here: see TelegramAccount.</summary>
        public bool AwayAlertsOn { get; set; }
        public int AwayAfterMinutes { get; set; } = 10;
        /// <summary>The apps whose notifications are sent. None until the user picks them.</summary>
        public List<AwayApp> AwayApps { get; set; } = new();
        /// <summary>Send the title and the text too, not only which app it was.</summary>
        public bool AwaySendText { get; set; }
    }
}

namespace PearUI.Automation.Away
{
    public sealed class AwayApp
    {
        /// <summary>The app's id for Windows, or its name when it has none.</summary>
        public string Key { get; set; } = "";
        public string Name { get; set; } = "";
    }

    internal sealed record AwayAlert(string App, string Title, string Body, TimeSpan At, string Key = null);

    internal enum AwayMove { Wait, Send, Drop }

    /// <summary>What is sent, when, and how often at most. Plain C# so the tests can link it.</summary>
    internal static class AwayLogic
    {
        public const int MostInAnHour = 20, MostText = 1000;

        /// <summary>
        /// An alert that comes just after the user left waits until they have been away long enough. When they touch the PC after it came, they
        /// can see it here and it is dropped.
        /// </summary>
        /// <param name="lastInput">When the user last touched the PC.</param>
        /// <param name="locked">When the PC was locked, null when it isn't.</param>
        public static AwayMove Decide(TimeSpan arrived, TimeSpan lastInput, TimeSpan? locked, TimeSpan now, TimeSpan after)
        {
            // A lock counts from when it was locked: someone trying the keyboard of a locked PC isn't its user coming back.
            var since = locked is { } l && l < lastInput ? l : lastInput;
            if (since > arrived) return AwayMove.Drop;
            return now - since >= after ? AwayMove.Send : AwayMove.Wait;
        }

        /// <summary>What is shown for an app that has no other name: the end of its id ("mail" for "com.example.mail").</summary>
        public static string EndOfId(string key)
        {
            string end = (key ?? "").Split('!', '\\').Last().Split('.').Last();
            return string.IsNullOrWhiteSpace(end) ? key ?? "" : end;
        }

        /// <summary>The app's own name: from the installed apps, from what Windows has registered, or as it was <paramref name="given"/>; its id when there is none.</summary>
        public static string NameOf(string key, string given, Func<string, string> installed, Func<string, string> registered)
        {
            if (string.IsNullOrEmpty(key)) return given ?? "";
            foreach (var look in new[] { installed, registered })
                if (look(key) is { } name && !string.IsNullOrWhiteSpace(name)) return name.Trim();
            return string.IsNullOrWhiteSpace(given) ? EndOfId(key) : given;
        }

        /// <summary>Each app once, under its name, in the order of the names.</summary>
        public static List<AwayApp> Listed(IEnumerable<AwayApp> apps, Func<string, string, string> nameOf) => apps
            .Where(a => !string.IsNullOrEmpty(a?.Key)).DistinctBy(a => a.Key).Select(a => new AwayApp { Key = a.Key, Name = nameOf(a.Key, a.Name) })
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>The message. No formatting, so nothing in a notification can be taken for a command or a hidden link.</summary>
        public static string Message(AwayAlert a, bool withText, Func<string, string> onlyApp)
        {
            if (!withText) return onlyApp(a.App);
            var lines = new[] { a.App, a.Title, a.Body }.Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s));
            string text = string.Join("\n", lines);
            if (text.Length <= MostText) return text;
            int end = MostText - 1;
            if (char.IsHighSurrogate(text[end - 1])) end--;
            return text[..end] + "…";
        }

        public static bool LooksLikeToken(string token) => Regex.IsMatch(token ?? "", @"\A[0-9]{5,20}:[A-Za-z0-9_-]{30,80}\z");
        /// <summary>A number (negative for a group), or the @name of a channel.</summary>
        public static bool LooksLikeChat(string chat) => Regex.IsMatch(chat ?? "", @"\A(-?[0-9]{1,20}|@[A-Za-z][A-Za-z0-9_]{3,40})\z");

        /// <summary>How long to wait before trying again after this many failures, null to give up.</summary>
        public static TimeSpan? Retry(int failures) => failures switch { 1 => TimeSpan.FromSeconds(30), 2 => TimeSpan.FromMinutes(2), 3 => TimeSpan.FromMinutes(10), _ => null };
    }

    /// <summary>At most so many messages in any hour.</summary>
    internal sealed class HourCap
    {
        private readonly int _most;
        private readonly Queue<TimeSpan> _sent = new();

        public HourCap(int most) => _most = most;

        public int Left(TimeSpan now)
        {
            while (_sent.Count > 0 && now - _sent.Peek() >= TimeSpan.FromHours(1)) _sent.Dequeue();
            return _most - _sent.Count;
        }

        public void Sent(TimeSpan now) => _sent.Enqueue(now);
    }

    internal enum TelegramEnd { Sent, WrongToken, WrongChat, SlowDown, NoAnswer }

    /// <summary>What Telegram's answer means. The answer itself is never shown or logged.</summary>
    internal readonly record struct TelegramReply(TelegramEnd End, TimeSpan? Wait = null)
    {
        public static TelegramReply From(int status, string body)
        {
            switch (status)
            {
                case 200: return new(TelegramEnd.Sent);
                case 401 or 404: return new(TelegramEnd.WrongToken);
                case 400 or 403: return new(TelegramEnd.WrongChat);
                case 429:
                    int seconds = 60;
                    try
                    {
                        using var doc = JsonDocument.Parse(body ?? "");
                        if (doc.RootElement.TryGetProperty("parameters", out var p) && p.TryGetProperty("retry_after", out var r) && r.TryGetInt32(out int asked)) seconds = asked;
                    }
                    catch (Exception e) when (e is JsonException or InvalidOperationException) { }
                    return new(TelegramEnd.SlowDown, TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600)));
                default: return new(TelegramEnd.NoAnswer);
            }
        }
    }
}
