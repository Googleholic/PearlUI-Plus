using System.Runtime.CompilerServices;

namespace PearUI.Tests
{
    internal static class TestFolder
    {
        /// <summary>Where the linked SettingsStore and ErrorLog keep their files during a run: never the real %APPDATA%\PearUI.</summary>
        public static readonly string Data = Path.Combine(Path.GetTempPath(), "pearui-tests-" + Guid.NewGuid().ToString("N"));

        [ModuleInitializer]
        internal static void Use()
        {
            Environment.SetEnvironmentVariable("PEARUI_DATA", Data);   // read once, by SettingsStore, before any test can touch it
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Delete(Data);
        }

        /// <summary>Deletes a test's folder. An antivirus or the search indexer can hold a fresh file for a moment, which is no reason to fail.</summary>
        public static void Delete(string folder)
        {
            for (int i = 0; i < 5; i++)
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }
}

// What the linked Settings.cs needs from files that use WPF: the same names, and only what a settings file holds.
namespace PearUI.Native
{
    public static class ShellIcons { public static bool Exists(string parsingName) => false; }
}

namespace PearUI.Shell
{
    public static class Shortcuts { public static List<ShortcutBinding> Defaults() => new(); }
}

namespace PearUI.Dock
{
    public class DockFolder
    {
        public string Path { get; set; } = "";
        public bool ByName { get; set; }
    }
}
