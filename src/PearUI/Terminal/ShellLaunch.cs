using System.IO;
using System.Text;

namespace PearUI.Terminal;

/// <summary>One shell PearUI Terminal can run.</summary>
internal sealed record ShellDef(string Id, string Name, string Kind, string Exe)
{
    /// <summary>True for Linux-style shells (bash, zsh, fish, sh…).</summary>
    public bool IsPosix => Kind is "posix" or "zsh" or "fish" or "sh";
}

/// <summary>Works out how to start each shell with a Mac/Linux-style prompt. Plain C# so the tests can link it.</summary>
internal static class ShellLaunch
{
    /// <summary>Shell scripts must use Unix line endings, whatever this source file uses.</summary>
    private static string Lf(string s) => s.Replace("\r\n", "\n") + "\n";

    private static string Fwd(string p) => p.Replace('\\', '/');

    /// <summary>The command line to run and the environment variables to add, for a Linux-style (or Mac-style) prompt.</summary>
    /// <param name="initDir">Where the start-up files for the shells are written.</param>
    /// <param name="commandsDir">The folder with PearUI's own commands (wg, update).</param>
    public static (string CommandLine, Dictionary<string, string> Env) Build(ShellDef s, string initDir, string commandsDir)
    {
        string user = Environment.UserName, host = Environment.MachineName;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appDir = AppContext.BaseDirectory.TrimEnd('\\');
        string oldPath = Environment.GetEnvironmentVariable("PATH") ?? "";
        string shellDir = Path.GetDirectoryName(s.Exe);

        var env = new Dictionary<string, string> { ["TERM_PROGRAM"] = "PearUI", ["COLORTERM"] = "truecolor" };
        // "info" lives next to PearUI.exe; Linux shells also need their own tools (ls, grep…) on the path.
        // wg (winget shortcuts) and update (Windows Update) live in their own folder, written by Core/TerminalCommands.
        env["PATH"] = (s.IsPosix ? shellDir + ";" : "") + appDir + ";" + commandsDir + ";" + oldPath;

        if (s.IsPosix || s.Kind == "plain")
        {
            env["TERM"] = "xterm-256color";
            if (Environment.GetEnvironmentVariable("LANG") == null) env["LANG"] = "en_US.UTF-8";
            if (Environment.GetEnvironmentVariable("HOME") == null) env["HOME"] = home;
            env["CHERE_INVOKING"] = "1";
        }

        Directory.CreateDirectory(initDir);
        string q(string x) => "\"" + x + "\"";

        switch (s.Kind)
        {
            case "cmd":
                env["PROMPT"] = $"$E]0;$P$E\\$E[32m{user.Replace("$", "$$")}@{host.Replace("$", "$$")}$E[0m $E[34m$P$E[0m % ";
                return (q(s.Exe), env);

            case "ps":
            {
                // "user@host folder % ": the " % " lets the history recorder tell the prompt from what was typed.
                const string prompt = "function prompt { $e=[char]27; \"$e]0;$($PWD.Path)$e\\$e[32m$env:USERNAME@$env:COMPUTERNAME$e[0m $e[34m$($PWD.Path)$e[0m % \" }";
                return ($"{q(s.Exe)} -NoLogo -NoExit -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(prompt)), env);
            }

            case "posix":   // bash
            {
                string rc = Path.Combine(initDir, "bashrc");
                File.WriteAllText(rc, Lf(BashRc), new UTF8Encoding(false));
                return ($"{q(s.Exe)} --rcfile {q(Fwd(rc))} -i", env);
            }

            case "sh":      // sh, dash, ksh
            {
                string rc = Path.Combine(initDir, "shrc");
                File.WriteAllText(rc, Lf(ShRc), new UTF8Encoding(false));
                env["ENV"] = Fwd(rc);
                return ($"{q(s.Exe)} -i", env);
            }

            case "zsh":
            {
                string dir = Path.Combine(initDir, "zsh");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, ".zshrc"), Lf(ZshRc), new UTF8Encoding(false));
                env["ZDOTDIR"] = Fwd(dir);
                return ($"{q(s.Exe)} -i", env);
            }

            case "fish":
                return ($"{q(s.Exe)} -C {q(FishInit)}", env);

            case "wsl":
                return ($"{q(s.Exe)} --cd ~", env);

            default:        // nushell and anything else: its own prompt
                return (q(s.Exe), env);
        }
    }

    // user@host folder %   (green, blue, then a percent sign), with the folder in the window title.
    private const string BashRc = """
        [ -f /etc/profile ] && . /etc/profile
        [ -f ~/.bashrc ] && . ~/.bashrc
        alias ls='ls --color=auto' 2>/dev/null
        alias grep='grep --color=auto' 2>/dev/null
        alias ll='ls -la' 2>/dev/null
        PS1='\[\e]0;\w\a\]\[\e[1;32m\]\u@\h\[\e[0m\] \[\e[1;34m\]\w\[\e[0m\] % '
        """;

    private const string ShRc = """
        if [ -n "$BASH_VERSION" ]; then
          PS1='\[\e]0;\w\a\]\[\e[1;32m\]\u@\h\[\e[0m\] \[\e[1;34m\]\w\[\e[0m\] % '
        else
          PS1='$PWD % '
        fi
        """;

    private const string ZshRc = """
        [[ -f "$HOME/.zshrc" ]] && source "$HOME/.zshrc"
        precmd() { print -Pn '\e]0;%~\a' }
        PROMPT='%F{green}%B%n@%m%b%f %F{blue}%B%~%b%f %% '
        """;

    private const string FishInit =
        "set -g fish_greeting; " +
        "function fish_prompt; set_color -o green; printf '%s@%s' $USER (prompt_hostname); set_color normal; printf ' '; " +
        "set_color -o blue; printf '%s' (prompt_pwd); set_color normal; printf ' %% '; end; " +
        "function fish_title; prompt_pwd; end";
}
