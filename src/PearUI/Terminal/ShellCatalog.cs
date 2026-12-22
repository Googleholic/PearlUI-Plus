using System.IO;
using PearUI.Core;

namespace PearUI.Terminal;

/// <summary>
/// Finds the shells installed on this PC (Command Prompt, PowerShell, and Linux shells from Git for Windows, MSYS2,
/// Cygwin or WSL). Looking takes a while on a slow disk, so it is done on another thread; how each one is started is in <see cref="ShellLaunch"/>.
/// </summary>
internal static class ShellCatalog
{
    private static Task<IReadOnlyList<ShellDef>> _look;
    private static readonly object Gate = new();

    // id → (display name, kind)
    private static readonly (string Id, string Name, string Kind)[] Known =
    {
        ("bash", "Bash", "posix"),
        ("zsh", "Zsh", "zsh"),
        ("fish", "Fish", "fish"),
        ("sh", "sh", "sh"),
        ("dash", "Dash", "sh"),
        ("ksh", "Korn shell (ksh)", "sh"),
        ("nu", "Nushell", "plain"),
        ("pwsh", "PowerShell 7", "ps"),
    };

    /// <summary>Starts looking, if that was not done yet. On the UI thread: await this before anything below.</summary>
    public static Task<IReadOnlyList<ShellDef>> LookAsync()
    {
        lock (Gate) return _look ??= Task.Run(Detect);
    }

    /// <summary>True when the shells are known, so nothing below has to wait.</summary>
    public static bool Ready { get { lock (Gate) return _look is { IsCompleted: true }; } }

    /// <summary>The shells on this PC. Waits when they are still being looked for.</summary>
    public static IReadOnlyList<ShellDef> All() => LookAsync().GetAwaiter().GetResult();

    /// <summary>Looks again, for a shell that was installed just now.</summary>
    public static void Refresh() { lock (Gate) _look = Task.Run(Detect); }

    public static ShellDef Find(string id) => string.IsNullOrEmpty(id) ? null : All().FirstOrDefault(s => s.Id == id);

    /// <summary>The shell new tabs open with: the saved choice, else Bash if it is installed (a Linux-style start), else Command Prompt.</summary>
    public static ShellDef Default() => Find(SettingsStore.Current.TerminalShell) ?? Find("bash") ?? Find("cmd") ?? All()[0];

    public static void SaveDefault(string id)
    {
        if (SettingsStore.Current.TerminalShell == id) return;
        SettingsStore.Current.TerminalShell = id;
        SettingsStore.Save(raiseEvent: false);
    }

    /// <summary>
    /// If what the user typed is just the name of a shell ("zsh", "bash -l", "pwsh.exe"), returns that shell's id,
    /// so PearUI can open with it next time.
    /// </summary>
    public static string IdFromCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string word = command.Trim().Split(' ', '\t')[0].Trim('"').Replace('\\', '/');
        word = word[(word.LastIndexOf('/') + 1)..].ToLowerInvariant();
        if (word.EndsWith(".exe")) word = word[..^4];
        if (word == "nushell") word = "nu";
        if (word == "powershell" || word == "cmd" || word == "wsl" || Known.Any(k => k.Id == word)) return Find(word)?.Id;
        return null;
    }

    // ================= detection =================
    private static IReadOnlyList<ShellDef> Detect()
    {
        var list = new List<ShellDef>();
        var dirs = ShellPlaces.All().ToList();
        foreach (var (id, name, kind) in Known)
        {
            string exe = FindExe(id, dirs);
            if (exe != null) list.Add(new ShellDef(id, name, kind, exe));
        }

        string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string ps = Path.Combine(sys, @"WindowsPowerShell\v1.0\powershell.exe");
        if (File.Exists(ps)) list.Add(new ShellDef("powershell", "Windows PowerShell", "ps", ps));
        list.Add(new ShellDef("cmd", "Command Prompt", "cmd", Path.Combine(sys, "cmd.exe")));
        string wsl = Path.Combine(sys, "wsl.exe");
        if (File.Exists(wsl) && HasWslDistro(wsl)) list.Add(new ShellDef("wsl", "WSL (Linux)", "wsl", wsl));
        return list;
    }

    private static bool HasWslDistro(string wsl)
    {
        // Registered distributions are listed in the registry, so no process needs to be started.
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            return k != null && k.GetSubKeyNames().Length > 0;
        }
        catch { return false; }
    }

    private static string FindExe(string name, List<string> dirs)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var dir in dirs)
        {
            try
            {
                // C:\Windows\System32\bash.exe is only a launcher for WSL, not a shell of its own.
                if (dir.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;
                string file = Path.Combine(dir, name + ".exe");
                if (File.Exists(file)) return file;
            }
            catch { }
        }
        return null;
    }

    public static (string CommandLine, Dictionary<string, string> Env) BuildLaunch(ShellDef s)
    {
        TerminalCommands.Install();
        string initDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PearUI", "shell");
        return ShellLaunch.Build(s, initDir, TerminalCommands.Directory);
    }
}
