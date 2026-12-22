using System.Text;
using PearUI.Terminal;
using Xunit;

#pragma warning disable xUnit1031   // these tests are about threads that wait

namespace PearUI.Tests;

public class TerminalShellTests
{
    // ================= what the shell prints =================
    [Fact]
    public void A_full_output_queue_makes_the_reader_wait()
    {
        var q = new OutputQueue(limit: 10);
        Assert.True(q.Add("123456"));
        Assert.True(q.Add("789012"));   // over the limit only by the last piece
        var third = Task.Run(() => q.Add("x"));
        Assert.False(third.Wait(150));
        Assert.True(q.TryTake(out string text));
        Assert.Equal("123456", text);
        Assert.True(third.Wait(5000) && third.Result);
        Assert.True(q.TryTake(out text) && text == "789012");
        Assert.True(q.TryTake(out text) && text == "x");
        Assert.True(q.IsEmpty);
        Assert.False(q.TryTake(out _));
    }

    [Fact]
    public void Closing_lets_a_waiting_reader_go_and_every_later_one()
    {
        var q = new OutputQueue(limit: 1);
        q.Add("a");
        var waiting = Task.Run(() => q.Add("b"));
        Assert.False(waiting.Wait(150));
        q.Close();
        Assert.True(waiting.Wait(5000));
        Assert.False(waiting.Result);
        Assert.False(q.Add("c"));
        Assert.True(q.IsEmpty);
    }

    [Fact]
    public void Nothing_is_lost_or_mixed_up_with_a_slow_screen()
    {
        var q = new OutputQueue(limit: 50);
        var read = Task.Run(() => { for (int i = 0; i < 20000; i++) q.Add(i + ","); });
        var seen = new StringBuilder();
        while (!read.IsCompleted || !q.IsEmpty) if (q.TryTake(out string text)) seen.Append(text);
        Assert.Equal(string.Concat(Enumerable.Range(0, 20000).Select(i => i + ",")), seen.ToString());
    }

    // ================= what is typed =================
    /// <summary>A shell that does not read until it is told to.</summary>
    private sealed class StuckShell : MemoryStream
    {
        public readonly ManualResetEventSlim Reads = new(false), Written = new(false);
        public bool Gone;
        public override void Write(ReadOnlySpan<byte> bytes) => Write(bytes.ToArray(), 0, bytes.Length);
        public override void Write(byte[] buffer, int offset, int count) { Written.Set(); Reads.Wait(); if (Gone) throw new IOException("gone"); base.Write(buffer, offset, count); }
    }

    [Fact]
    public void Keys_arrive_in_order_and_typing_never_waits()
    {
        var shell = new StuckShell();
        var q = new InputQueue(shell);
        for (int i = 0; i < 5000; i++) Assert.True(q.Add(i + "é "));   // would hang here
        Assert.Equal(0, shell.Length);
        shell.Reads.Set();
        string all = string.Concat(Enumerable.Range(0, 5000).Select(i => i + "é "));
        Assert.True(SpinWait.SpinUntil(() => shell.Length == Encoding.UTF8.GetByteCount(all), 5000));
        q.Close();
        Assert.True(q.WaitForEnd(5000));
        Assert.Equal(all, Encoding.UTF8.GetString(shell.ToArray()));
    }

    [Fact]
    public void A_stuck_shell_gets_only_so_much()
    {
        var shell = new StuckShell();
        var q = new InputQueue(shell, limit: 100);
        Assert.True(q.Add(new string('a', 500)));    // on its own any length is fine
        Assert.False(q.Add("b"));                    // whole or not at all
        shell.Reads.Set();
        Assert.True(SpinWait.SpinUntil(() => q.Add("c"), 5000));   // room again
        Assert.True(SpinWait.SpinUntil(() => shell.Length == 501, 5000));
        q.Close();
        Assert.False(q.Add("d"));
        Assert.True(q.WaitForEnd(5000));
    }

    [Fact]
    public void Closing_does_not_wait_and_the_thread_ends_with_the_shell()
    {
        var shell = new StuckShell { Gone = true };
        var q = new InputQueue(shell);
        q.Add("a");
        q.Add("b");
        Assert.True(shell.Written.Wait(5000));
        q.Close();
        Assert.False(q.WaitForEnd(100));   // still held up by the shell
        shell.Reads.Set();                 // its pseudo console closes: the write fails
        Assert.True(q.WaitForEnd(5000));
        Assert.False(shell.CanWrite);      // closed
    }

    // ================= where shells are looked for =================
    [Fact]
    public void Shells_are_not_looked_for_at_the_top_of_a_drive()
    {
        var dirs = ShellPlaces.Usable(ShellPlaces.Candidates(@"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\me\AppData\Local", @"C:\Users\me", Array.Empty<string>(),
            @"C:\Windows;C:\;D:\;C:;.;;\tools;tools\bin;""C:\My Tools\bin"";E:\apps\")).ToList();
        Assert.DoesNotContain(dirs, d => d.Contains("msys64") || d.Contains("cygwin"));
        Assert.DoesNotContain(dirs, d => d.Length <= 3 || !Path.IsPathFullyQualified(d));
        Assert.Contains(@"C:\Program Files\Git\usr\bin", dirs);
        Assert.Contains(@"C:\Program Files\PowerShell\7", dirs);
        Assert.Contains(@"C:\Users\me\scoop\apps\msys2\current\usr\bin", dirs);
        Assert.Equal(new[] { @"C:\Windows", @"C:\My Tools\bin", @"E:\apps" }, dirs.TakeLast(3));
    }

    [Fact]
    public void An_installed_MSYS2_or_Cygwin_is_still_found_and_a_missing_folder_is_no_folder()
    {
        var dirs = ShellPlaces.Usable(ShellPlaces.Candidates(@"C:\Program Files", "", "", "", new[] { "C:/msys64" }, null)).ToList();
        Assert.Contains(@"C:\msys64\usr\bin", dirs);
        Assert.Contains(@"C:\msys64\ucrt64\bin", dirs);
        Assert.All(dirs, d => Assert.True(d.StartsWith(@"C:\Program Files\") || d.StartsWith(@"C:\msys64\"), d));
    }

    // ================= starting a shell =================
    private static void InFolder(Action<string> test)
    {
        string dir = Path.Combine(Path.GetTempPath(), "PearUI.Tests " + Guid.NewGuid().ToString("N"));
        try { test(dir); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    private const string Exe = @"C:\Program Files\Git\usr\bin\bash.exe";

    [Fact]
    public void Bash_starts_with_its_own_file_with_Unix_line_ends() => InFolder(dir =>
    {
        var (line, env) = ShellLaunch.Build(new ShellDef("bash", "Bash", "posix", Exe), dir, @"C:\cmds");
        string rc = Path.Combine(dir, "bashrc");
        Assert.Equal($"\"{Exe}\" --rcfile \"{rc.Replace('\\', '/')}\" -i", line);
        byte[] text = File.ReadAllBytes(rc);
        Assert.DoesNotContain((byte)'\r', text);
        Assert.NotEqual(0xEF, text[0]);   // no mark at the start: bash would read it as part of the first command
        Assert.Equal("xterm-256color", env["TERM"]);
        Assert.StartsWith(@"C:\Program Files\Git\usr\bin;", env["PATH"]);
        Assert.Contains(@";C:\cmds;", env["PATH"]);
    });

    [Fact]
    public void Every_kind_of_shell_has_a_line_that_starts_with_its_quoted_program() => InFolder(dir =>
    {
        foreach (string kind in new[] { "cmd", "ps", "posix", "sh", "zsh", "fish", "wsl", "plain" })
        {
            var (line, env) = ShellLaunch.Build(new ShellDef(kind, kind, kind, Exe), dir, @"C:\cmds");
            Assert.StartsWith("\"" + Exe + "\"", line);
            Assert.Equal(0, line.Count(c => c == '"') % 2);
            Assert.Equal("PearUI", env["TERM_PROGRAM"]);
        }
    });

    [Fact]
    public void PowerShell_and_cmd_show_the_prompt_the_history_looks_for() => InFolder(dir =>
    {
        var (line, _) = ShellLaunch.Build(new ShellDef("pwsh", "PowerShell 7", "ps", Exe), dir, "x");
        string script = Encoding.Unicode.GetString(Convert.FromBase64String(line[(line.LastIndexOf(' ') + 1)..]));
        Assert.StartsWith("function prompt", script);
        Assert.Contains("[0m % ", script);
        Assert.EndsWith(" % ", ShellLaunch.Build(new ShellDef("cmd", "Command Prompt", "cmd", Exe), dir, "x").Env["PROMPT"]);
    });
}
