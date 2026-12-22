using System.IO;

namespace PearUI.Core;

/// <summary>
/// Whether two program files belong to one app. An app's Start menu entry often points at its updater or launcher (Update.exe, Discord.exe)
/// while the program that runs is somewhere in the same folder tree. But the folders that many apps share say nothing.
/// </summary>
internal static class SameProgram
{
    private static readonly HashSet<string> Shared = new(new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonApplicationData,
        Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
    }.Select(f => Environment.GetFolderPath(f)).Concat(new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"scoop\shims"),
    }).Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);

    public static bool Is(string running, string wanted)
    {
        if (string.IsNullOrEmpty(running) || string.IsNullOrEmpty(wanted)) return false;
        if (running.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        try { return Holds(Path.GetDirectoryName(running), Path.GetDirectoryName(wanted)) || Holds(Path.GetDirectoryName(wanted), Path.GetDirectoryName(running)); }
        catch { return false; }
    }

    /// <summary>The folder is the other one or holds it, and it is one app's own.</summary>
    private static bool Holds(string folder, string other)
    {
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(other) || Path.GetPathRoot(folder) == folder || Shared.Contains(folder)) return false;
        return other.Equals(folder, StringComparison.OrdinalIgnoreCase) || other.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
