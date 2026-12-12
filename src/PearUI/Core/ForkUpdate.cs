using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace PearUI.Core;

/// <summary>
/// This fork's way of updating. The original project's installer would replace our changes, so an update merges their
/// release into our source and rebuilds it (fork\update.ps1). New releases are still found by <see cref="Updater"/>.
/// </summary>
internal static class ForkUpdate
{
    /// <summary>The update script in the source folder this copy was built from, or null when that folder is gone.</summary>
    private static string Script
    {
        get
        {
            string source = typeof(ForkUpdate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "PearUI.ForkSource")?.Value;
            if (string.IsNullOrEmpty(source)) return null;
            string script = Path.Combine(source, "fork", "update.ps1");
            return File.Exists(script) ? script : null;
        }
    }

    public static bool IsAvailable => Script != null;

    /// <summary>Runs the update in its own window, so a merge conflict or a build error can be read.</summary>
    public static void Start()
    {
        string script = Script ?? throw new FileNotFoundException("The PearUI source folder was not found.");
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Path.GetDirectoryName(script))! };
        foreach (string arg in new[] { "-NoProfile", "-NoExit", "-ExecutionPolicy", "Bypass", "-File", script }) psi.ArgumentList.Add(arg);
        Process.Start(psi);
    }
}
