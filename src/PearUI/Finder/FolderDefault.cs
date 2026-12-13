using System.IO;
using Microsoft.Win32;

namespace PearUI.Finder;

/// <summary>
/// Makes Finder what opens folders and drives in Windows (Settings → General → "Open folders in Finder"), for this user only.
/// PearUI adds an action of its own next to Windows' and makes it the default one. Nothing of Windows' is changed, so taking the action
/// away again is all it takes to have File Explorer back. That happens when the setting is turned off and whenever PearUI quits.
/// </summary>
internal static class FolderDefault
{
    public const string Verb = "PearUI.Finder";
    /// <summary>What Windows starts PearUI with to open a folder (see FolderCommand).</summary>
    public const string Argument = "--open-folder";
    private const string Classes = @"Software\Classes";
    private const string Previous = "PreviousDefault";   // the default action before ours, when another program had set one
    private static readonly string[] Kinds = { "Directory", "Drive" };

    public static void Set(bool on, RegistryKey root = null)
    {
        using var classes = (root ?? Registry.CurrentUser).CreateSubKey(Classes);
        foreach (var kind in Kinds) { if (on) Add(classes, kind); else Remove(classes, kind); }
    }

    private static void Add(RegistryKey classes, string kind)
    {
        using var shell = classes.CreateSubKey(kind + @"\shell");
        using (var verb = shell.CreateSubKey(Verb))
        {
            verb.SetValue("MUIVerb", "Open in Finder");
            verb.SetValue("Icon", Environment.ProcessPath ?? "");
            using (var command = verb.CreateSubKey("command")) command.SetValue("", CommandLine(Environment.ProcessPath, typeof(FolderDefault).Assembly.Location));
            string now = shell.GetValue("") as string;
            if (now != Verb && !string.IsNullOrEmpty(now)) verb.SetValue(Previous, now);
        }
        shell.SetValue("", Verb);   // last: it must never point at an action that isn't there yet
    }

    private static void Remove(RegistryKey classes, string kind)
    {
        using (var shell = classes.OpenSubKey(kind + @"\shell", writable: true))
        {
            if (shell == null) return;
            string before = null;
            using (var verb = shell.OpenSubKey(Verb)) before = verb?.GetValue(Previous) as string;
            // Another program may have made itself the default since: that choice is left alone.
            if (shell.GetValue("") as string == Verb) { if (before != null) shell.SetValue("", before); else shell.DeleteValue("", false); }
            shell.DeleteSubKeyTree(Verb, false);
        }
        DeleteIfEmpty(classes, kind + @"\shell");
        DeleteIfEmpty(classes, kind);
    }

    private static void DeleteIfEmpty(RegistryKey classes, string path)
    {
        using (var k = classes.OpenSubKey(path)) if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0) return;
        classes.DeleteSubKey(path, false);
    }

    /// <summary>How Windows starts PearUI for a folder. Run through the .NET host (dotnet PearUI.dll), it is started the same way again.</summary>
    internal static string CommandLine(string exe, string dll) =>
        Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{dll}\" {Argument} \"%1\""
            : $"\"{exe}\" {Argument} \"%1\"";

    /// <summary>
    /// The folder in what Windows passed. A drive comes as "C:\", in which the backslash hides the closing quote, so it arrives as C:" here.
    /// Null for anything that isn't a full path.
    /// </summary>
    internal static string FolderFrom(string argument)
    {
        string path = argument?.Trim().TrimEnd('"');
        if (string.IsNullOrEmpty(path)) return null;
        if (path.EndsWith(':')) path += "\\";
        return Path.IsPathFullyQualified(path) ? path : null;
    }
}
