using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PearUI.Core;

namespace PearUI.Automation.Away;

/// <summary>
/// The name of an app that sends notifications. The list of installed apps is read a while after PearUI starts, so a notification that was there
/// before still carries the end of its app's id: looked up again here. Windows' own senders (such as Security Center) are in the registry only.
/// </summary>
internal static class AwayNames
{
    /// <summary>Reads the registry: not on the UI thread.</summary>
    public static string Of(string key, string given) => AwayLogic.NameOf(key, given, k => AppCatalog.Instance.FindByAumid(k)?.Name, Registered);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder text, int size, IntPtr reserved);

    private static string Registered(string key)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            try
            {
                using var k = root.OpenSubKey(@"Software\Classes\AppUserModelId\" + key);
                if (k?.GetValue("DisplayName") is not string name || name.Length == 0) continue;
                if (name[0] != '@') return name;
                var text = new StringBuilder(260);   // "@file.dll,-1": a text in Windows' language
                if (SHLoadIndirectString(name, text, text.Capacity, IntPtr.Zero) == 0 && text.Length > 0) return text.ToString();
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        return null;
    }
}
