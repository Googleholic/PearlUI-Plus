using System.IO;
using Microsoft.Win32;

namespace PearUI.Terminal;

/// <summary>
/// The folders where shells are looked for. Any account on the PC can make a folder at the top of a drive, so C:\msys64 and the like are only
/// used when MSYS2's or Cygwin's own setup says it installed there. Plain C# so the tests can link it.
/// </summary>
internal static class ShellPlaces
{
    public static IEnumerable<string> All() => Usable(Candidates(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Installed(),
        Environment.GetEnvironmentVariable("PATH")));

    /// <param name="unixRoots">Where MSYS2 and Cygwin say they are.</param>
    internal static IEnumerable<string> Candidates(string pf, string pf86, string local, string home, IEnumerable<string> unixRoots, string path)
    {
        foreach (var git in new[] { Path.Combine(pf, "Git"), Path.Combine(pf86, "Git"), Path.Combine(local, "Programs", "Git") })
        {
            yield return Path.Combine(git, "usr", "bin");
            yield return Path.Combine(git, "bin");
        }
        foreach (var root in unixRoots.Append(Path.Combine(home, "scoop", "apps", "msys2", "current")))
        {
            yield return Path.Combine(root, "usr", "bin");
            yield return Path.Combine(root, "bin");
            yield return Path.Combine(root, "ucrt64", "bin");
            yield return Path.Combine(root, "mingw64", "bin");
        }
        yield return Path.Combine(pf, "PowerShell", "7");
        yield return Path.Combine(local, "Programs", "nu", "bin");
        yield return Path.Combine(pf, "nu", "bin");
        foreach (var p in (path ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)) yield return p.Trim().Trim('"');
    }

    /// <summary>Only whole paths (not "." or a folder on "the current drive"), and not the top of a drive itself.</summary>
    internal static IEnumerable<string> Usable(IEnumerable<string> dirs)
    {
        foreach (string dir in dirs)
        {
            string full;
            try
            {
                if (!Path.IsPathFullyQualified(dir)) continue;
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
            }
            catch { continue; }   // PATH can hold anything
            if (Path.GetDirectoryName(full) != null) yield return full;
        }
    }

    /// <summary>MSYS2 and Cygwin as their setup programs wrote them down. Only this user and administrators can write there.</summary>
    private static List<string> Installed()
    {
        var found = new List<string>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using (var cygwin = root.OpenSubKey(@"SOFTWARE\Cygwin\setup")) Add(cygwin?.GetValue("rootdir"));
                    using var apps = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                    foreach (string id in apps?.GetSubKeyNames() ?? Array.Empty<string>())
                    {
                        using var app = apps.OpenSubKey(id);
                        if (app?.GetValue("DisplayName") is string name && name.StartsWith("MSYS2", StringComparison.OrdinalIgnoreCase)) Add(app.GetValue("InstallLocation"));
                    }
                }
                catch { }   // one that can't be read has nothing to say
            }
        return found;

        void Add(object value)
        {
            if (value is string dir && dir.Trim().Trim('"') is { Length: > 0 } clean && !found.Contains(clean, StringComparer.OrdinalIgnoreCase)) found.Add(clean);
        }
    }
}
