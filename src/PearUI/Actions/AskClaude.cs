using System.Diagnostics;
using Microsoft.Win32;
using PearUI.Actions;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>"Start Claude Here" in Finder's menu and in search.</summary>
        public bool ClaudeActions { get; set; } = true;
    }
}

namespace PearUI.Actions
{
    using PearUI.Core;

    /// <summary>Hands something to the Claude app. Only offered when it is installed.</summary>
    internal static class AskClaude
    {
        private static readonly Lazy<bool> There = new(() =>
        {
            try { using var k = Registry.ClassesRoot.OpenSubKey(@"claude\shell\open\command"); return k?.GetValue(null) is string { Length: > 0 }; }
            catch { return false; }
        });

        public static bool Offered => SettingsStore.Current.ClaudeActions && There.Value;
        public static bool Installed => There.Value;

        public static void Here(string folder, string text = null) => Open(ClaudeLinks.Code(folder, text));
        public static void Chat(string text) => Open(ClaudeLinks.Chat(text));

        // Not through Launch.Open, which takes some targets for files. Starting a link can wait for the app: not on the UI thread.
        private static void Open(string link) => Task.Run(() =>
        {
            try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { ErrorLog.Note(ex); }
        });
    }
}
