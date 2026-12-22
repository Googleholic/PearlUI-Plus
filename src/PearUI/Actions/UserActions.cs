using System.Diagnostics;
using PearUI.Actions;
using PearUI.Shell;
using PearUI.Terminal;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>The user's own search actions; see <see cref="PearUI.Actions.UserActions"/>.</summary>
        public List<UserAction> UserActions { get; set; }
        /// <summary>The examples were added once, so deleting them is for good.</summary>
        public bool UserActionsSeeded { get; set; }
    }
}

namespace PearUI.Actions
{
    using PearUI.Core;

    /// <summary>The actions the user made, and what each kind does.</summary>
    internal static class UserActions
    {
        public static List<UserAction> All
        {
            get
            {
                var s = SettingsStore.Current;
                s.UserActions ??= new();
                if (s.UserActionsSeeded) return s.UserActions;
                s.UserActionsSeeded = true;
                if (s.UserActions.Count == 0)
                {
                    s.UserActions.Add(new() { Name = "Email Client", Key = "em", Kind = UserActionKind.Email, Target = "{query}" });
                    s.UserActions.Add(new() { Name = "Search Google", Key = "g", Kind = UserActionKind.Web, Target = "https://www.google.com/search?q={query}" });
                    // Only an example until its owner has looked at it and turned it on.
                    s.UserActions.Add(new() { Name = "Restart Server", Kind = UserActionKind.Server, Extra = "server", Target = "sudo reboot", Ask = true, Enabled = false });
                }
                SettingsStore.Save(raiseEvent: false);
                return s.UserActions;
            }
        }

        public static string Glyph(UserActionKind kind) => kind switch
        {
            UserActionKind.Web => "\uE774",
            UserActionKind.Email => "\uE715",
            UserActionKind.Command => "\uE756",
            UserActionKind.Server => "\uE968",
            UserActionKind.File => "\uE8A5",
            UserActionKind.Text => "\uE8D2",
            _ => "\uE8A7",
        };

        /// <summary>What it does, for the line under its name.</summary>
        public static string Describe(UserAction a) => a.Kind switch
        {
            UserActionKind.Server => $"{a.Extra}: {a.Target}",
            UserActionKind.Email => Loc.T("New email"),
            UserActionKind.File => Loc.T(FileActions.All.FirstOrDefault(k => k.Id == a.Target)?.Name ?? ""),
            UserActionKind.Text => SnippetText.Line(a.Target),
            _ => a.Target,
        };

        /// <summary>Why it can't be saved or run as it is, or null.</summary>
        public static string Problem(UserAction a)
        {
            if (string.IsNullOrWhiteSpace(a.Name)) return Loc.T("Give it a name.");
            switch (a.Kind)
            {
                case UserActionKind.Email: return null;
                case UserActionKind.File: return FileActions.All.Any(k => k.Id == a.Target) ? null : Loc.T("Choose what it does.");
                case UserActionKind.Web: return ActionTemplate.WebUrl(a.Target, "x") != null ? null : Loc.T("That isn't a web address.");
                case UserActionKind.Command:
                    if (string.IsNullOrWhiteSpace(a.Target)) return Loc.T("Type the command.");
                    if (ActionTemplate.ReadsTypedText(a.Target)) return Loc.T("{query} can't be used with a program that runs what it is given, such as cmd, PowerShell or ssh: what you type could then run as a command. Start the program itself instead.");
                    return !ActionTemplate.NeedsQuery(a) || ActionTemplate.Command(a.Target, "x") != null ? null : Loc.T("{query} can't be the program itself.");
                case UserActionKind.Server:
                    if (!ActionTemplate.IsHost(a.Extra)) return Loc.T("Type the server as you would after ssh, such as user@address.");
                    if (string.IsNullOrWhiteSpace(a.Target)) return Loc.T("Type the command.");
                    if (ActionTemplate.ReadsTypedText(a.Target)) return Loc.T("{query} can't be used with a shell such as bash or sh: what you type could then run as a command. Start the program itself instead.");
                    return ActionTemplate.Remote(a.Target, "x") != null ? null : Loc.T("{query} has to stand by itself, not inside quotes with other text.");
                case UserActionKind.Text: return string.IsNullOrWhiteSpace(a.Target) ? Loc.T("Type the text to paste.") : null;
                default: return string.IsNullOrWhiteSpace(a.Target) ? Loc.T("Choose what to open.") : null;
            }
        }

        /// <summary>Does it. File actions are run by search, which knows the files.</summary>
        /// <param name="window">Where a text is pasted.</param>
        public static void Run(UserAction a, string query, IntPtr window = default)
        {
            if (Problem(a) is { } wrong) { ShortcutToast.Show(null, wrong); return; }
            switch (a.Kind)
            {
                case UserActionKind.Text: Snippets.Paste(a, query, window); break;
                case UserActionKind.Open: Launch.Open(Environment.ExpandEnvironmentVariables(a.Target.Trim().Trim('"'))); break;
                case UserActionKind.Web: Launch.Open(ActionTemplate.WebUrl(a.Target, query)); break;
                case UserActionKind.Email: Launch.Open(ActionTemplate.MailTo(a.Target, a.Extra, query)); break;
                case UserActionKind.Server: InTerminal(new[] { "ssh", "-t", a.Extra, ActionTemplate.Remote(a.Target, query) }); break;
                case UserActionKind.Command when !a.InTerminal: Quietly(a, query); break;
                case UserActionKind.Command:
                    if (ActionTemplate.NeedsQuery(a)) InTerminal(ActionTemplate.Command(a.Target, query));
                    else InTerminal(a.Target.Trim());
                    break;
            }
        }

        private static async void InTerminal(IReadOnlyList<string> args)
        {
            await ShellCatalog.LookAsync();
            // Quoting is different in every shell, so it has to be one whose rules are known here: the user's own when it is.
            var shell = ShellCatalog.Default();
            if (shell.Kind is not ("posix" or "zsh" or "sh")) shell = ShellCatalog.Find("bash") ?? ShellCatalog.Find("powershell") ?? shell;
            TerminalWindow.RunLine(shell, ActionTemplate.Line(args, shell.IsPosix));
        }

        private static async void InTerminal(string line)
        {
            await ShellCatalog.LookAsync();
            TerminalWindow.RunLine(ShellCatalog.Default(), line);
        }

        private static void Quietly(UserAction a, string query)
        {
            var psi = new ProcessStartInfo("cmd.exe") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            if (ActionTemplate.NeedsQuery(a))
            {
                // Straight to the program, without cmd in between that would read meaning into what was typed.
                var args = ActionTemplate.Command(a.Target, query);
                psi.FileName = Environment.ExpandEnvironmentVariables(args[0]);
                foreach (string arg in args.Skip(1)) psi.ArgumentList.Add(arg);
            }
            else psi.Arguments = "/s /c \"" + a.Target + "\"";   // /s: only these two quotes are taken off, not the first and the last of the command itself
            try { using var p = Process.Start(psi); ShortcutToast.Show(null, a.Name); }
            catch (Exception ex) { Outcome.Failed(null, a.Name, Glyph(a.Kind), ex.Message); }
        }
    }
}
