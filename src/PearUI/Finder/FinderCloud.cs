using System.IO;
using Microsoft.Win32;

namespace PearUI.Finder;

internal sealed partial class FinderWindow
{
    /// <summary>
    /// Work and school OneDrive folders, and SharePoint libraries synced by OneDrive, belong under Cloud beside the personal OneDrive.
    /// OneDrive puts each in File Explorer's side pane as a namespace entry ("OneDrive - Contoso", or the organisation's own folder
    /// that holds its synced libraries), so the same names and folders are used here.
    /// </summary>
    private static List<(string Name, string Path)> OtherOneDriveFolders(string personal)
    {
        var found = new List<(string Name, string Path)>();
        try
        {
            using var ns = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace");
            if (ns == null) return found;
            foreach (var id in ns.GetSubKeyNames())
            {
                using var clsid = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{id}");
                using var bag = clsid?.OpenSubKey(@"Instance\InitPropertyBag");
                var target = bag?.GetValue("TargetFolderPath") as string;
                var name = clsid?.GetValue("") as string;
                // OneDrive's entries all start with its own prefix; other apps' entries are left alone.
                if (!id.StartsWith("{04271989-", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(target) || string.IsNullOrEmpty(name) || !Directory.Exists(target)) continue;
                if (!string.IsNullOrEmpty(personal) && Path.GetFullPath(target).TrimEnd('\\').Equals(Path.GetFullPath(personal).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                found.Add((name, target));
            }
        }
        catch { }
        found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return found;
    }
}
