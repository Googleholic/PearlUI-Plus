using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
        private static ClaudeApp.Found _found;
        private static long _asked;

        public static bool Offered => SettingsStore.Current.ClaudeActions && Installed;

        /// <summary>A no is asked again after a while: the app can be installed, or be in the middle of an update, while PearUI runs. Only the registry is read.</summary>
        public static bool Installed
        {
            get
            {
                if (_found != null || _asked != 0 && Environment.TickCount64 - _asked < 10_000) return _found != null;
                _asked = Environment.TickCount64;
                return (_found = ClaudeApp.Look(Windows)) != null;
            }
        }

        private static readonly ClaudeApp.Windows Windows = new(
            (key, name) => Value(Registry.ClassesRoot, key, name),
            key => { using var k = Registry.ClassesRoot.OpenSubKey(key); return k?.GetSubKeyNames(); },
            (key, name) => Value(Registry.CurrentUser, key, name) ?? Value(Registry.LocalMachine, key, name),
            Handler, File.Exists, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        private static string Value(RegistryKey root, string key, string name) { using var k = root.OpenSubKey(key); return k?.GetValue(name) as string; }

        private static string Handler(string scheme)
        {
            var text = new StringBuilder(1024);
            uint length = (uint)text.Capacity;
            return AssocQueryString(0x1000 /* IS_PROTOCOL */, 21 /* APPID */, scheme, null, text, ref length) == 0 ? text.ToString() : null;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int AssocQueryString(int flags, int what, string scheme, string extra, StringBuilder text, ref uint length);

        public static void Here(string folder, string text = null) => Open(ClaudeLinks.Code(folder, text));
        public static void Chat(string text) => Open(ClaudeLinks.Chat(text));

        // Not through Launch.Open, which takes some targets for files. Starting a link can wait for the app: not on the UI thread.
        private static void Open(string link) => Task.Run(() =>
        {
            try
            {
                var start = _found?.Program is { } program ? new ProcessStartInfo(program) { ArgumentList = { "--", link } } : new ProcessStartInfo(link) { UseShellExecute = true };
                Process.Start(start)?.Dispose();
            }
            catch (Exception ex) { ErrorLog.Note(ex); }
        });
    }
}
