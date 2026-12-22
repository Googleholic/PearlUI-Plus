using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Finder;

internal enum GitMark { None, New, Changed, Conflict }

/// <summary>What git says about a repository: its branch and which files are changed. Plain C# so the tests can link it.</summary>
internal sealed class GitStatus
{
    public string Branch { get; private set; } = "";
    /// <summary>Not on a branch: <see cref="Branch"/> is then the short name of the commit.</summary>
    public bool Detached { get; private set; }
    public string Upstream { get; private set; }
    public int Count { get; private set; }
    /// <summary>The page on GitHub, or null.</summary>
    public string Web { get; internal set; }

    private readonly Dictionary<string, GitMark> _marks = new(StringComparer.OrdinalIgnoreCase);   // by path in the repository, with the folders they are in
    private readonly HashSet<string> _newFolders = new(StringComparer.OrdinalIgnoreCase);          // everything in these is new

    /// <summary>The mark for something in the repository, by its path from the top.</summary>
    public GitMark Of(string path)
    {
        path = path.Replace('\\', '/').Trim('/');
        if (path.Length == 0) return GitMark.None;
        if (_marks.TryGetValue(path, out var mark)) return mark;
        if (_newFolders.Count > 0)
            for (int cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1))
                if (_newFolders.Contains(path[..cut])) return GitMark.New;
        return GitMark.None;
    }

    /// <summary>Reads what "git status --porcelain=v2 --branch -z" wrote. Lines it does not know are left alone.</summary>
    public static GitStatus Parse(string text)
    {
        var s = new GitStatus();
        string commit = "";
        var lines = text.Split('\0');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith("# branch.oid ")) commit = line[13..];
            else if (line.StartsWith("# branch.head ")) s.Branch = line[14..];
            else if (line.StartsWith("# branch.upstream ")) s.Upstream = line[18..];
            else if (line.Length > 2 && line[1] == ' ')
                switch (line[0])
                {
                    case '1': s.Add(Field(line, 8), GitMark.Changed, line[2] == 'A'); break;
                    case '2': s.Add(Field(line, 9), GitMark.Changed, false); i++; break;   // the next one is the name it had
                    case 'u': s.Add(Field(line, 10), GitMark.Conflict, false); break;
                    case '?': s.Add(line[2..], GitMark.New, true); break;
                }
        }
        if (s.Branch == "(detached)") (s.Detached, s.Branch) = (true, commit.Length >= 7 ? commit[..7] : commit);
        return s;
    }

    /// <summary>What comes after so many spaces: a name can have spaces itself.</summary>
    private static string Field(string line, int spaces)
    {
        int at = -1;
        for (int n = 0; n < spaces; n++) if ((at = line.IndexOf(' ', at + 1)) < 0) return null;
        return line[(at + 1)..];
    }

    private void Add(string path, GitMark mark, bool isNew)
    {
        if (string.IsNullOrEmpty(path)) return;
        Count++;
        if (isNew) mark = GitMark.New;
        if (path.EndsWith('/')) _newFolders.Add(path = path.TrimEnd('/'));   // a new folder is named once, not its files
        Put(path, mark);
        // The folders it is in have changed, unless they are new themselves.
        for (int cut = path.LastIndexOf('/'); cut > 0; cut = path.LastIndexOf('/', cut - 1)) Put(path[..cut], mark == GitMark.Conflict ? mark : GitMark.Changed);
    }

    private void Put(string path, GitMark mark) { if (!_marks.TryGetValue(path, out var had) || had < mark) _marks[path] = mark; }

    // ---------------------------------------------------------------- the page on GitHub
    private static readonly Regex GitHub = new(
        @"^(?:(?:https?|git)://(?:[^/@\s]*@)?(?:www\.)?github\.com(?::\d+)?/|ssh://(?:[^/@\s]*@)?(?:ssh\.)?github\.com(?::\d+)?/|(?:[^/@:\s]+@)?github\.com:/?)" +
        @"(?<owner>[A-Za-z0-9][A-Za-z0-9-]*)/(?<repo>[A-Za-z0-9._-]+?)(?:\.git)?/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The https address of a github.com remote; null for any other. Made anew from the two names in it, so nothing else (a password, another host) comes along.</summary>
    public static string WebAddress(string remote)
    {
        if (string.IsNullOrEmpty(remote) || remote.Length > 500 || GitHub.Match(remote) is not { Success: true } m) return null;
        string repo = m.Groups["repo"].Value;
        return repo is "." or ".." or "" ? null : $"https://github.com/{m.Groups["owner"].Value}/{repo}";
    }

    /// <summary>The remote of the branch, or else origin, or else the first there is.</summary>
    public static string RemoteOf(IReadOnlyList<(string Key, string Value)> config, string upstream)
    {
        var urls = new List<(string Name, string Url)>();
        foreach (var (key, value) in config)
            if (key.StartsWith("remote.") && key.EndsWith(".url") && key.Length > 11) urls.Add((key[7..^4], value));
        return urls.Where(u => upstream != null && upstream.StartsWith(u.Name + "/")).Concat(urls.Where(u => u.Name == "origin")).Concat(urls).Select(u => u.Url).FirstOrDefault();
    }

    /// <summary>What "git config --list -z" wrote: "key\nvalue", or only the key.</summary>
    public static List<(string Key, string Value)> ParseConfig(string text) =>
        text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(e => e.IndexOf('\n') is var cut and >= 0 ? (e[..cut], e[(cut + 1)..]) : (e, "")).ToList();
}

/// <summary>A folder with a .git in it.</summary>
/// <param name="Folder">Where the files are.</param>
/// <param name="Git">Where its index and HEAD are: elsewhere for a worktree.</param>
internal sealed record GitRepo(string Folder, string Git)
{
    /// <summary>The repository a folder is in, or null. Asks the disk.</summary>
    public static GitRepo Of(string folder)
    {
        try
        {
            if (folder.Split('\\').Contains(".git", StringComparer.OrdinalIgnoreCase)) return null;
            for (var d = new DirectoryInfo(folder); d != null; d = d.Parent)
            {
                string git = Path.Combine(d.FullName, ".git");
                if (Directory.Exists(git)) return File.Exists(Path.Combine(git, "HEAD")) ? new(d.FullName, git) : null;
                if (!File.Exists(git)) continue;
                // A worktree or a submodule: a file that says where the rest is.
                string line = Head(git)?.Split('\n')[0].Trim();
                if (line == null || !line.StartsWith("gitdir:")) return null;
                string at = Path.GetFullPath(line[7..].Trim(), d.FullName);
                return !FarAway(at) && File.Exists(Path.Combine(at, "HEAD")) ? new(d.FullName, at) : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
        return null;
    }

    // A place on another computer, however it is quoted; and settings from other files, which could say the same.
    private static readonly Regex FarSetting = new(@"\b(path|worktree|excludesfile|attributesfile)\s*=[\s""\\]*[\\/][\s""\\]*[\\/]|\[\s*include", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The repository would send git to another computer just by being looked at, which gives that one the name and a proof of the password
    /// of whoever is signed in.
    /// </summary>
    public bool PointsAway()
    {
        try
        {
            string common = Head(Path.Combine(Git, "commondir"))?.Trim();
            string main = common == null ? Git : Path.GetFullPath(common, Git);
            if (FarAway(main)) return true;
            foreach (string file in new[] { Path.Combine(main, "config"), Path.Combine(Git, "config.worktree") })
                if (File.Exists(file) && (Head(file) is not { } text || FarSetting.IsMatch(text))) return true;
            return Borrows(Path.Combine(main, "objects"), 0);
        }
        catch { return true; }
    }

    /// <summary>A repository can take what it lacks from others, and those from others again.</summary>
    private static bool Borrows(string objects, int depth)
    {
        string list = Path.Combine(objects, @"info\alternates");
        if (!File.Exists(list)) return false;
        if (depth > 5 || Head(list) is not { } text) return true;
        foreach (string line in text.Split('\n').Select(l => l.Trim().Trim('"')).Where(l => l.Length > 0 && l[0] != '#'))
            if (FarAway(line) || Path.GetFullPath(line, objects) is var at && (FarAway(at) || Borrows(at, depth + 1))) return true;
        return false;
    }

    private static bool FarAway(string path) => path.Length > 1 && path[0] is '\\' or '/' && path[1] is '\\' or '/';

    /// <summary>A small text file; null when it is not there or not small.</summary>
    private static string Head(string file)
    {
        var f = new FileInfo(file);
        return f.Exists && f.Length < 1 << 20 ? File.ReadAllText(file) : null;
    }
}

/// <summary>
/// Runs git, only to read. A folder may hold somebody else's repository, and opening it must not run anything that is in there: git's hooks,
/// file system monitor, filters and submodules are all switched off, it may not fetch anything, and where git itself does not trust the owner of a repository,
/// it is left alone.
/// </summary>
internal static class GitRunner
{
    public const int Patience = 2000;
    private const int MostText = 16 * 1024 * 1024;

    private static string _exe;

    /// <summary>git.exe, or null. Asks the disk.</summary>
    public static string Exe()
    {
        if (_exe != null && File.Exists(_exe)) return _exe;
        string Known(Environment.SpecialFolder f, string rest) => Environment.GetFolderPath(f) is { Length: > 0 } p ? Path.Combine(p, rest) : null;
        return _exe = Find(Environment.GetEnvironmentVariable("PATH"), new[]
        {
            Known(Environment.SpecialFolder.ProgramFiles, @"Git\cmd"), Known(Environment.SpecialFolder.LocalApplicationData, @"Programs\Git\cmd"), Known(Environment.SpecialFolder.ProgramFilesX86, @"Git\cmd"),
        });
    }

    /// <summary>In the folders of PATH that are written out in full and on this PC, then in the usual ones. Never in the folder that happens to be the current one.</summary>
    internal static string Find(string path, IEnumerable<string> usual)
    {
        foreach (string entry in (path ?? "").Split(';').Concat(usual))
        {
            string folder = entry?.Trim().Trim('"');
            if (string.IsNullOrEmpty(folder) || folder.StartsWith(@"\\") || folder.StartsWith("//") || !Path.IsPathFullyQualified(folder)) continue;
            try { if (Path.Combine(folder, "git.exe") is var exe && File.Exists(exe)) return exe; } catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>The state of a repository; null when git does not say, takes too long or should not be asked.</summary>
    public static async Task<(GitStatus Status, bool TooSlow)> Read(string exe, GitRepo repo, CancellationToken stop, int patience = Patience)
    {
        // A git that lies in the repository is not the one that was installed.
        if ((exe + "\\").StartsWith(repo.Folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || repo.PointsAway()) return default;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(patience);
        try
        {
            if (await Run(exe, repo, new[] { "config", "--list", "--includes", "-z" }, limit.Token).ConfigureAwait(false) is not { } list) return default;
            var config = GitStatus.ParseConfig(list);
            if (Filters(config) is not { } off) return default;
            if (await Run(exe, repo, off.Concat(new[] { "status", "--porcelain=v2", "--branch", "-z", "--ignore-submodules=all", "--no-renames" }), limit.Token).ConfigureAwait(false) is not { } text) return default;
            var status = GitStatus.Parse(text);
            status.Web = GitStatus.WebAddress(GitStatus.RemoteOf(config, status.Upstream));
            return (status, false);
        }
        catch (OperationCanceledException) { return (null, !stop.IsCancellationRequested); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return default; }
    }

    /// <summary>
    /// Switches off every filter in the settings: programs git runs over a file to compare it, and a repository can bring its own. Null when
    /// one has a name that can't be passed on: then git is not asked at all.
    /// </summary>
    internal static List<string> Filters(IEnumerable<(string Key, string Value)> config)
    {
        var off = new List<string>();
        foreach (string name in config.Select(c => c.Key).Where(k => k.StartsWith("filter.", StringComparison.OrdinalIgnoreCase) && k.LastIndexOf('.') > 7).Select(k => k[7..k.LastIndexOf('.')]).Distinct())
        {
            if (name.IndexOfAny(new[] { '=', '\n', '\r', '\0', '"' }) >= 0) return null;
            foreach (string part in new[] { "clean=", "smudge=", "process=", "required=false" }) { off.Add("-c"); off.Add($"filter.{name}.{part}"); }
        }
        return off;
    }

    /// <summary>What it wrote; null when it ended with an error, such as a repository that is somebody else's.</summary>
    private static async Task<string> Run(string exe, GitRepo repo, IEnumerable<string> args, CancellationToken stop)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Environment.SystemDirectory,
        };
        foreach (string arg in new[] { "--no-optional-locks", "--no-pager", "-C", repo.Folder, "-c", "core.fsmonitor=false", "-c", "core.hooksPath=NUL", "-c", "protocol.allow=never" }.Concat(args)) psi.ArgumentList.Add(arg);
        // Nothing from around us, such as another repository's place, except where the user's own settings are.
        foreach (string name in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) && k.ToUpperInvariant() is not ("GIT_CONFIG_GLOBAL" or "GIT_CONFIG_SYSTEM" or "GIT_CONFIG_NOSYSTEM")).ToList()) psi.Environment.Remove(name);
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_NO_LAZY_FETCH"] = "1";         // a file git does not have stays missing
        psi.Environment["GIT_ALLOW_PROTOCOL"] = "none";     // the same for a git too old to know that one
        psi.Environment["NoDefaultCurrentDirectoryInExePath"] = "1";
        if (Path.GetDirectoryName(repo.Folder.TrimEnd('\\')) is { Length: > 0 } above) psi.Environment["GIT_CEILING_DIRECTORIES"] = above;   // this repository or none

        stop.ThrowIfCancellationRequested();
        using var p = Process.Start(psi);
        // Also when it is given up on: git.exe is a small program that starts the real one, so both have to go.
        void End() { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { } }
        try
        {
            p.StandardInput.Close();
            var errors = p.StandardError.BaseStream.CopyToAsync(Stream.Null, stop);
            _ = errors.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // given up on: nobody waits for it
            var text = new StringBuilder();
            var part = new char[16 * 1024];
            for (int n; (n = await p.StandardOutput.ReadAsync(part.AsMemory(), stop).ConfigureAwait(false)) > 0;)
            {
                if (text.Length + n > MostText) return null;
                text.Append(part, 0, n);
            }
            await errors.ConfigureAwait(false);
            await p.WaitForExitAsync(stop).ConfigureAwait(false);
            return p.ExitCode == 0 ? text.ToString() : null;
        }
        finally { End(); }
    }
}
