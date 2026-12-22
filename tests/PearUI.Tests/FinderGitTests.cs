using System.Diagnostics;
using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

public class FinderGitTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pearui-git-" + Guid.NewGuid().ToString("N"))).FullName;
    private static readonly string Exe = GitRunner.Exe();

    public void Dispose()
    {
        foreach (string f in Directory.GetFiles(_root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })) File.SetAttributes(f, FileAttributes.Normal);   // git's own are read-only
        TestFolder.Delete(_root);
    }

    // ---------------------------------------------------------------- what git writes
    private const string Id = "0123456789012345678901234567890123456789";

    [Fact]
    public void Reads_the_branch_and_every_kind_of_change()
    {
        var s = GitStatus.Parse(string.Join('\0',
            "# branch.oid " + Id, "# branch.head feature/one", "# branch.upstream origin/feature/one", "# branch.ab +1 -2",
            $"1 .M N... 100644 100644 100644 {Id} {Id} src/deep/a file.txt",
            $"1 A. N... 000000 100644 100644 {Id} {Id} src/added.txt",
            $"2 R. N... 100644 100644 100644 {Id} {Id} R100 new name.txt", "? old name.txt",
            $"u UU N... 100644 100644 100644 100644 {Id} {Id} {Id} docs/both.txt",
            "? fresh/", "! ignored.log", "x something new", ""));
        Assert.Equal(("feature/one", "origin/feature/one", false, 5), (s.Branch, s.Upstream, s.Detached, s.Count));
        Assert.Equal(GitMark.Changed, s.Of(@"src\deep\a file.txt"));
        Assert.Equal(GitMark.Changed, s.Of(@"src\deep"));
        Assert.Equal(GitMark.Changed, s.Of(@"\SRC"));
        Assert.Equal(GitMark.New, s.Of("src/added.txt"));
        Assert.Equal(GitMark.Changed, s.Of("new name.txt"));
        Assert.Equal(GitMark.None, s.Of("old name.txt"));   // the name it had, not an entry
        Assert.Equal(GitMark.Conflict, s.Of("docs"));
        Assert.Equal(GitMark.New, s.Of("fresh"));
        Assert.Equal(GitMark.New, s.Of(@"fresh\in\it.txt"));
        Assert.Equal(GitMark.None, s.Of("freshly.txt"));
        Assert.Equal(GitMark.None, s.Of("ignored.log"));
        Assert.Equal(GitMark.None, s.Of(""));
    }

    [Fact]
    public void Without_a_branch_it_is_the_commit()
    {
        var s = GitStatus.Parse($"# branch.oid {Id}\0# branch.head (detached)\0");
        Assert.True(s.Detached);
        Assert.Equal("0123456", s.Branch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 \0 2\0u\0?\0? \0")]
    [InlineData("2 R. N... 1")]
    public void Odd_text_does_no_harm(string text) => Assert.Equal(GitMark.None, GitStatus.Parse(text).Of("a"));

    // ---------------------------------------------------------------- the page on GitHub
    [Theory]
    [InlineData("https://github.com/some-one/a.repo.git", "https://github.com/some-one/a.repo")]
    [InlineData("https://user:secret@github.com/some-one/repo", "https://github.com/some-one/repo")]
    [InlineData("http://www.github.com/some-one/repo/", "https://github.com/some-one/repo")]
    [InlineData("git@github.com:some-one/repo.git", "https://github.com/some-one/repo")]
    [InlineData("ssh://git@github.com/some-one/repo.git", "https://github.com/some-one/repo")]
    [InlineData("ssh://git@ssh.github.com:443/some-one/repo.git", "https://github.com/some-one/repo")]
    [InlineData("https://github.com.example.com/some-one/repo", null)]
    [InlineData("https://example.com/github.com/some-one/repo", null)]
    [InlineData("https://github.com@example.com/some-one/repo", null)]
    [InlineData("https://github.com/some-one/repo/../../else", null)]
    [InlineData("https://github.com/some-one/..", null)]
    [InlineData("https://github.com/some-one/repo\" & calc", null)]
    [InlineData("https://github.com/some-one/repo\n", null)]
    [InlineData("file:///C:/github.com/some-one/repo", null)]
    [InlineData("javascript:alert(1)//github.com/a/b", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_github_and_only_https(string remote, string web) => Assert.Equal(web, GitStatus.WebAddress(remote));

    [Fact]
    public void The_remote_of_the_branch_comes_first()
    {
        var config = GitStatus.ParseConfig("remote.origin.url\none\0core.bare\nfalse\0remote.my.fork.url\ntwo\0alias.x\0");
        Assert.Equal("two", GitStatus.RemoteOf(config, "my.fork/main"));
        Assert.Equal("one", GitStatus.RemoteOf(config, null));
        Assert.Null(GitStatus.RemoteOf(GitStatus.ParseConfig(""), null));
    }

    // ---------------------------------------------------------------- finding git and repositories
    [Fact]
    public void Git_is_only_looked_for_in_full_paths_on_this_PC()
    {
        string real = Directory.CreateDirectory(Path.Combine(_root, "real")).FullName;
        File.WriteAllText(Path.Combine(real, "git.exe"), "");
        Assert.Null(GitRunner.Find(@".;;relative;\rooted;C:half;\\server\share", new string[] { null }));
        Assert.Equal(Path.Combine(real, "git.exe"), GitRunner.Find($".;\"{real}\"", Array.Empty<string>()));
        Assert.Equal(Path.Combine(real, "git.exe"), GitRunner.Find(null, new[] { real }));
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private string Fake(string name, string config = "", string alternates = null)
    {
        string git = Folder(name + @"\.git");
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(git, "config"), config);
        if (alternates != null) File.WriteAllText(Path.Combine(Folder(name + @"\.git\objects\info"), "alternates"), alternates);
        return Path.Combine(_root, name);
    }

    [Fact]
    public void Finds_the_repository_a_folder_is_in()
    {
        string repo = Fake("repo"), deep = Folder(@"repo\a\b"), tree = Folder("tree");
        Assert.Equal(repo, GitRepo.Of(deep).Folder);
        Assert.Null(GitRepo.Of(Folder(@"repo\.git\hooks")));
        File.WriteAllText(Path.Combine(Folder(@"repo\.git\worktrees\tree"), "HEAD"), "ref: refs/heads/other\n");
        File.WriteAllText(Path.Combine(tree, ".git"), "gitdir: ../repo/.git/worktrees/tree\n");
        Assert.Equal(new GitRepo(tree, Path.Combine(repo, @".git\worktrees\tree")), GitRepo.Of(tree));
        File.WriteAllText(Path.Combine(tree, ".git"), "gitdir: //server/share/.git\n");
        Assert.Null(GitRepo.Of(tree));
    }

    [Theory]
    [InlineData("[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://example.com//a/b.git\n", false)]
    [InlineData("[core]\n\tworktree = //server/share\n", true)]
    [InlineData("[core]\n\texcludesFile = \"\\\\\\\\server\\\\share\"\n", true)]
    [InlineData("[core]\n\tattributesfile = \"\"/\"/server/x\"\n", true)]
    [InlineData("[core]\n\tattributesfile = \\\n//server/x\n", true)]
    [InlineData("[include]\n\tpath = ../more\n", true)]
    [InlineData("[ includeIf \"gitdir:x\"]\n\tpath = more\n", true)]
    public void Settings_that_lead_to_another_computer_are_noticed(string config, bool away) => Assert.Equal(away, GitRepo.Of(Fake("repo", config)).PointsAway());

    [Fact]
    public void So_are_borrowed_objects()
    {
        Fake("far", alternates: "//server/share/objects\n");
        Assert.True(GitRepo.Of(Path.Combine(_root, "far")).PointsAway());
        Assert.True(GitRepo.Of(Fake("chain", alternates: "../../../far/.git/objects\n")).PointsAway());
        Assert.False(GitRepo.Of(Fake("near", alternates: "../../../repo/.git/objects\n")).PointsAway());
    }

    [Fact]
    public void Every_filter_is_switched_off()
    {
        var off = GitRunner.Filters(GitStatus.ParseConfig("filter.lfs.clean\nx\0filter.lfs.process\nx\0filter.a.b.smudge\nx\0core.x\ny\0"));
        Assert.Contains("filter.lfs.clean=", off);
        Assert.Contains("filter.lfs.process=", off);
        Assert.Contains("filter.a.b.smudge=", off);
        Assert.Equal(16, off.Count);
        Assert.Null(GitRunner.Filters(GitStatus.ParseConfig("filter.a=b.clean\nx\0")));
    }

    // ---------------------------------------------------------------- with git itself, where it is installed
    private void Git(string folder, params string[] args)
    {
        var psi = new ProcessStartInfo(Exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = folder };
        foreach (string a in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
    }

    private string Real()
    {
        string repo = Folder("real repo");
        Git(repo, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(repo, "one.txt"), "1");
        File.WriteAllText(Path.Combine(Folder(@"real repo\in side"), "two.txt"), "2");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "first");
        Git(repo, "remote", "add", "origin", "git@github.com:some-one/repo.git");
        return repo;
    }

    [Fact]
    public async Task Reads_a_real_repository_and_its_worktree()
    {
        if (Exe == null) return;
        string repo = Real(), tree = Path.Combine(_root, "tree");
        File.WriteAllText(Path.Combine(repo, @"in side\two.txt"), "changed");
        File.WriteAllText(Path.Combine(repo, "naïve ü.txt"), "new");
        byte[] index = File.ReadAllBytes(Path.Combine(repo, @".git\index"));
        var (s, slow) = await GitRunner.Read(Exe, GitRepo.Of(Path.Combine(repo, "in side")), default, 30_000);
        Assert.False(slow);
        Assert.Equal(("main", 2, "https://github.com/some-one/repo"), (s.Branch, s.Count, s.Web));
        Assert.Equal((GitMark.Changed, GitMark.New, GitMark.None), (s.Of(@"in side\two.txt"), s.Of("naïve ü.txt"), s.Of("one.txt")));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(repo, @".git\index")));   // only looked at

        Git(repo, "worktree", "add", "-q", "-b", "other", tree);
        (s, _) = await GitRunner.Read(Exe, GitRepo.Of(tree), default, 30_000);
        Assert.Equal(("other", 0), (s.Branch, s.Count));
    }

    [Fact]
    public async Task Nothing_in_the_repository_is_run()
    {
        if (Exe == null) return;
        string repo = Real(), trace = Path.Combine(_root, "ran").Replace('\\', '/');
        string run = $"echo ran >> '{trace}'; cat";
        Git(repo, "config", "core.fsmonitor", run);
        Git(repo, "config", "filter.bad.clean", run);
        Git(repo, "config", "filter.bad.process", run);
        Git(repo, "config", "filter.bad.required", "true");
        string hooks = Folder("hooks");
        foreach (string hook in new[] { "post-index-change", "fsmonitor-watchman" }) File.WriteAllText(Path.Combine(hooks, hook), "#!/bin/sh\n" + run + "\n");
        Git(repo, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        File.WriteAllText(Path.Combine(repo, ".gitattributes"), "* filter=bad\n");
        File.WriteAllText(Path.Combine(repo, "one.txt"), "2");   // the same length, so git has to compare what is in it
        File.Delete(trace);   // the commands above may have run some of it
        var (s, _) = await GitRunner.Read(Exe, GitRepo.Of(repo), default, 30_000);
        Assert.Equal(GitMark.Changed, s.Of("one.txt"));
        Assert.False(File.Exists(trace));
        try { Git(repo, "status"); } catch (Xunit.Sdk.XunitException) { }   // asked the plain way it does run: the test would notice
        Assert.True(File.Exists(trace));
    }

    [Fact]
    public async Task Gives_up_in_time_and_when_told_to()
    {
        if (Exe == null) return;
        var repo = GitRepo.Of(Real());
        Assert.Equal((null, true), await GitRunner.Read(Exe, repo, default, patience: 0));
        Assert.Equal((null, false), await GitRunner.Read(Exe, repo, new CancellationToken(true)));
    }

    [Fact]
    public async Task A_git_inside_the_repository_is_not_used()
    {
        string repo = Fake("repo");
        Assert.Equal(default, await GitRunner.Read(Path.Combine(repo, "git.exe"), GitRepo.Of(repo), default));
    }
}
