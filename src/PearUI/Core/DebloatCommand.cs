using System.Diagnostics;
using System.IO;

namespace PearUI.Core;

/// <summary>
/// Runs a command line from debloat.json: a program of Windows itself, and the rest exactly as it is written there. Not through cmd.exe, which
/// has quoting rules of its own: commands with quotes in them used to reach it broken, and did nothing without a word. Plain C# so the tests can link it.
/// </summary>
internal static class DebloatCommand
{
    /// <summary>The program, always the one in Windows' own folder (this runs as administrator), and its arguments.</summary>
    public static (string Program, string Arguments) Split(string command)
    {
        command = command.Trim();
        int space = command.IndexOf(' ');
        string name = space < 0 ? command : command[..space], arguments = space < 0 ? "" : command[(space + 1)..].TrimStart();
        if (name.IndexOfAny(['\\', '/', ':', '"', '%']) >= 0) throw new ArgumentException("Only programs of Windows, by name: " + name);
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (name.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)) system = Path.Combine(system, "WindowsPowerShell", "v1.0");
        return (Path.Combine(system, name), arguments);
    }

    /// <summary>Waits for it and returns its exit code; null when it is still busy after <paramref name="wait"/>.</summary>
    public static int? Run(string command, TimeSpan wait)
    {
        var (program, arguments) = Split(command);
        using var p = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true, UseShellExecute = false });
        return p.WaitForExit((int)wait.TotalMilliseconds) ? p.ExitCode : null;
    }
}
