using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>
/// Puts what was typed into the user's own actions. Typed (or pasted) text is only ever data here: it is escaped for a web address
/// and kept as one quoted argument of a command, so it cannot become a command of its own.
/// </summary>
internal static class ActionTemplate
{
    public const string Query = "{query}";

    public static bool NeedsQuery(UserAction a) =>
        a.Kind is UserActionKind.Web or UserActionKind.Command or UserActionKind.Server or UserActionKind.Text && (a.Target ?? "").Contains(Query, StringComparison.OrdinalIgnoreCase);

    private static string Put(string template, string value) => template.Replace(Query, value, StringComparison.OrdinalIgnoreCase);
    private static string OneLine(string s) => new((s ?? "").Where(c => !char.IsControl(c)).ToArray());

    /// <summary>The address to open, or null when the template is not a web address.</summary>
    public static string WebUrl(string template, string query)
    {
        string t = (template ?? "").Trim();
        if (t.Length == 0) return null;
        if (!t.Contains("://")) t = "https://" + t;
        string url = Put(t, Uri.EscapeDataString(OneLine(query)));
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? url : null;
    }

    public static string MailTo(string to, string subject, string query)
    {
        query = OneLine(query).Trim();
        string address = Uri.EscapeDataString(Put(to ?? "", query).Trim()).Replace("%40", "@").Replace("%2C", ",");
        string about = Put(subject ?? "", query).Trim();
        return "mailto:" + address + (about.Length > 0 ? "?subject=" + Uri.EscapeDataString(about) : "");
    }

    // Programs that read their arguments as commands or code, whatever way those are quoted.
    private static readonly Regex Host = new(
        @"^(cmd|powershell(_ise)?|pwsh(-preview)?|[wc]script|mshta|((git|r)-?)?bash|git-cmd|sh|ash|dash|zsh|fish|t?csh|[mp]?ksh(93)?|nu|xonsh|elvish|busybox|wsl[g]?|ubuntu[\d.]*|debian|kali|mintty|cygstart|wt|conhost|openconsole|forfiles|pcalua|wmic|schtasks|rundll32|regsvr32|runas|psexec(64)?|ssh|plink|putty|eval|su|tmux|iex|invoke-expression|start-process)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // The same, but also ordinary words ("docker start x"), so only as the program.
    private static readonly Regex HostFirst = new("^(start|watch|screen)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // These run a file as a rule, which is fine, but with an option like -c or -e the text itself.
    private static readonly Regex Interpreter = new(@"^(pythonw?[\d.]*|pyw?|node|nodejs|deno|bun|perl[\d.]*|rubyw?[\d.]*|php[\d.]*|lua[\d.]*|tclsh[\d.]*|[gmn]?awk|osascript)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RunsText = new(@"^(-[A-Za-z]*[cerpBRE]|--?(eval|print|command|run|process-code)(=.*)?|eval)$", RegexOptions.Compiled);

    /// <summary>
    /// Whether {query} goes to a shell, or a program that starts one: there what is typed would be read as a command, and each has its own
    /// rules, so no quoting is safe. Every word counts, not only the first: "sudo bash -c {query}" is no better.
    /// </summary>
    public static bool ReadsTypedText(string template)
    {
        if (template?.Contains(Query, StringComparison.OrdinalIgnoreCase) != true) return false;
        var words = Regex.Split(Put(Environment.ExpandEnvironmentVariables(template), " "), @"[\s""'`;|&()<>=,{}$]+").Where(w => w.Length > 0).ToList();
        var names = words.Select(w => Regex.Replace(w[(w.LastIndexOfAny(new[] { '/', '\\', ':' }) + 1)..].TrimEnd('.'), @"\.(exe|com|cmd|bat)$", "", RegexOptions.IgnoreCase)).ToList();
        if (names.Any(Host.IsMatch) || names.SkipWhile(n => n.Equals("sudo", StringComparison.OrdinalIgnoreCase)).Take(1).Any(HostFirst.IsMatch)) return true;
        return names.Any(n => Regex.IsMatch(n, "^[gmn]?awk$", RegexOptions.IgnoreCase)) || names.Any(Interpreter.IsMatch) && words.Any(RunsText.IsMatch);
    }

    /// <summary>A command as its program and arguments, each with the typed text filled in. Null when there is no program.</summary>
    public static List<string> Command(string template, string query)
    {
        var parts = SplitCommand(template);
        if (parts.Count == 0 || parts[0].Contains(Query, StringComparison.OrdinalIgnoreCase)) return null;   // what is typed must not choose the program
        if (ReadsTypedText(template)) return null;
        string typed = OneLine(query);
        // Windows hands a batch file its arguments through cmd, which acts on these even inside quotes.
        if (parts.Any(p => Regex.IsMatch(p, @"\.(bat|cmd)$", RegexOptions.IgnoreCase))) typed = Regex.Replace(typed, "[\"%&|<>^!]", "");
        return parts.Select(p => Put(p, typed)).ToList();
    }

    /// <summary>Splits on spaces outside double quotes. A backslash is an ordinary character, as in Windows paths.</summary>
    public static List<string> SplitCommand(string line)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, any = false;
        foreach (char c in line ?? "")
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) parts.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else { current.Append(c); any = true; }
        }
        if (any) parts.Add(current.ToString());
        return parts;
    }

    // '{query}' and "{query}" mean the same as {query}: it gets its own quotes.
    private static readonly Regex Slot = new(@"(?<q>['""])\{query\}\k<q>|\{query\}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The command for the server's shell, with the typed text in it as one quoted word. Null when {query} is inside a longer quoted text
    /// or a `...`, where no way of quoting is safe.
    /// </summary>
    public static string Remote(string template, string query)
    {
        string t = (template ?? "").Trim();
        if (t.Length == 0 || t.Any(char.IsControl) || ReadsTypedText(t)) return null;
        foreach (Match slot in Slot.Matches(t))
        {
            char open = '\0';
            for (int i = 0; i < slot.Index; i++)
            {
                char c = t[i];
                if (c == '\\' && open != '\'') { if (++i >= slot.Index) return null; }
                else if (open == c) open = '\0';
                else if (open == '\0' && c is '"' or '\'' or '`') open = c;
            }
            if (open != '\0') return null;
        }
        return Slot.Replace(t, _ => Posix(OneLine(query)));
    }

    private static readonly Regex HostName = new(@"^[A-Za-z0-9_][A-Za-z0-9_.@:\-]*$", RegexOptions.Compiled);

    /// <summary>A name from the ssh configuration or user@address. Nothing that ssh could take for an option.</summary>
    public static bool IsHost(string host) => HostName.IsMatch(host ?? "");

    private static readonly Regex Destructive = new(
        @"\b(restart|reboot|shut\s*down|shutdown|poweroff|halt|reset|rm|rmdir|del|erase|rd|delete|remove|uninstall|purge|prune|drop|truncate|format|mkfs\w*|dd|wipe|kill|killall|pkill|taskkill|stop|down|Remove-Item|Stop-\w+|Restart-\w+|Clear-\w+)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Whether it looks as if it restarts, stops or deletes something.</summary>
    public static bool LooksDestructive(UserAction a) =>
        a.Kind is UserActionKind.Command or UserActionKind.Server && (Destructive.IsMatch(a.Target ?? "") || Destructive.IsMatch(a.Name ?? ""))
        || a.Kind == UserActionKind.Open && Regex.IsMatch(a.Target ?? "", @"\.(bat|cmd|ps1|vbs)$", RegexOptions.IgnoreCase) && Destructive.IsMatch(a.Name ?? "");

    public static bool AsksFirst(UserAction a) => a.Ask || LooksDestructive(a);

    // ---------- one line for a shell ----------
    public static string Posix(string arg) => "'" + arg.Replace("'", "'\\''") + "'";

    /// <summary>For Windows PowerShell running a program: it drops double quotes inside an argument unless they have a backslash.</summary>
    public static string PowerShell(string arg)
    {
        string a = Regex.Replace(arg, @"(\\*)""", m => m.Groups[1].Value + m.Groups[1].Value + "\\\"");
        if (a.Contains(' ')) a = Regex.Replace(a, @"(\\+)$", "$1$1");
        // PowerShell also takes the typographic quotes for quotes.
        return "'" + Regex.Replace(a, "['\u2018\u2019\u201A\u201B]", "$0$0") + "'";
    }

    /// <summary>A program with its arguments, as typed into the shell.</summary>
    public static string Line(IReadOnlyList<string> args, bool posix) =>
        posix ? string.Join(' ', args.Select(Posix)) : "& " + string.Join(' ', args.Select(PowerShell));
}
