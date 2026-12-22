using PearUI.Core;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>The Claude sessions that are not to say anything, as "process:start time". Gone from here once they end.</summary>
        public List<string> ClaudeMutedSessions { get; set; } = new();
    }
}

namespace PearUI.MenuBar.ClaudeUsage
{
    /// <summary>Which sessions say nothing: no banner, and the mark in the bar doesn't turn amber for them.</summary>
    internal static class ClaudeMutes
    {
        private static string Key(ClaudeSession s) => s.Pid + ":" + s.Started;
        private static List<string> Keys => SettingsStore.Current.ClaudeMutedSessions ??= new();

        public static bool Has(ClaudeSession s) => Keys.Count > 0 && Keys.Contains(Key(s));

        public static void Set(ClaudeSession s, bool muted)
        {
            Keys.Remove(Key(s));
            if (muted) Keys.Add(Key(s));
            SettingsStore.Save(raiseEvent: false);
        }

        /// <summary>Forgets the ones that ended.</summary>
        public static void Keep(IEnumerable<ClaudeSession> running)
        {
            if (Keys.Count == 0) return;
            var there = running.Select(Key).ToHashSet();
            if (Keys.RemoveAll(k => !there.Contains(k)) > 0) SettingsStore.Save(raiseEvent: false);
        }
    }
}
