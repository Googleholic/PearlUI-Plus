using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class AppMergeTests
{
    private static string[] Merge(params (string Name, string Path, int Score)[] apps) =>
        AppMerge.Merge(apps, a => a.Path, a => a.Name, a => a.Score).Select(a => a.Name).Order().ToArray();

    [Fact]
    public void Different_programs_with_the_same_file_name_both_stay() => Assert.Equal(new[] { "Adobe Lightroom", "Adobe Lightroom Classic" }, Merge(
        ("Adobe Lightroom", @"F:\Program Files\Adobe\Adobe Lightroom CC\lightroom.exe", 0),
        ("Adobe Lightroom Classic", @"F:\Program Files\Adobe\Adobe Lightroom Classic\Lightroom.exe", 0)));

    [Fact]
    public void Editions_of_one_program_become_the_main_one() => Assert.Equal(new[] { "Windows PowerShell" }, Merge(
        ("Windows PowerShell (x86)", @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe", 2),
        ("Developer PowerShell for VS 2022", @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe", 4),
        ("Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", 0)));

    [Fact]
    public void Shortcuts_to_one_file_become_one_whatever_the_case() => Assert.Equal(new[] { "VLC" }, Merge(
        ("VLC skinned", @"C:\VLC\vlc.exe", 6), ("VLC", @"c:\vlc\VLC.exe", 0)));

    [Fact]
    public void Entries_without_a_program_are_never_merged() => Assert.Equal(2, Merge(("A", null, 0), ("B", null, 0)).Length);
}

public sealed class SafeFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pearui-test").FullName;
    private string Path => System.IO.Path.Combine(_dir, "settings.json");
    public void Dispose() => Directory.Delete(_dir, true);

    private string Read(out SafeFileState state) => SafeFile.Read(Path, t => t.StartsWith("ok") ? t : throw new FormatException(), out state);

    [Fact]
    public void Writes_and_keeps_the_one_before()
    {
        SafeFile.Write(Path, "ok 1");
        SafeFile.Write(Path, "ok 2");
        Assert.Equal("ok 2", Read(out var state));
        Assert.Equal(SafeFileState.Read, state);
        Assert.Equal("ok 1", File.ReadAllText(SafeFile.BackupOf(Path)));
        Assert.False(File.Exists(Path + ".tmp"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0")]   // what a power cut can leave
    [InlineData("{ half")]
    public void A_damaged_file_gives_the_backup_and_is_put_aside(string damaged)
    {
        SafeFile.Write(Path, "ok 1");
        SafeFile.Write(Path, "ok 2");
        File.WriteAllText(Path, damaged);
        Assert.Equal("ok 1", Read(out var state));
        Assert.Equal(SafeFileState.FromBackup, state);
        Assert.Equal(damaged, File.ReadAllText(SafeFile.DamagedCopyOf(Path)));
    }

    [Fact]
    public void Saving_after_a_restore_keeps_working()
    {
        SafeFile.Write(Path, "ok 1");
        SafeFile.Write(Path, "ok 2");
        File.WriteAllText(Path, "broken");
        Read(out _);
        SafeFile.Write(Path, "ok 3");
        Assert.Equal("ok 1", File.ReadAllText(SafeFile.BackupOf(Path)));   // not the broken one
        Assert.Equal("ok 3", Read(out var state));
        Assert.Equal(SafeFileState.Read, state);
    }

    [Fact]
    public void A_save_cut_short_between_its_steps_gives_the_backup()
    {
        File.WriteAllText(Path + ".tmp", "ok 2");
        File.WriteAllText(SafeFile.BackupOf(Path), "ok 1");
        Assert.Equal("ok 1", Read(out var state));
        Assert.Equal(SafeFileState.FromBackup, state);
    }

    [Fact]
    public void A_deleted_file_is_a_fresh_start()
    {
        SafeFile.Write(Path, "ok 1");
        SafeFile.Write(Path, "ok 2");
        File.Delete(Path);
        Assert.Null(Read(out var state));
        Assert.Equal(SafeFileState.Missing, state);
    }

    [Fact]
    public void A_locked_file_is_left_alone()
    {
        SafeFile.Write(Path, "ok 1");
        SafeFile.Write(Path, "ok 2");
        using (new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal("ok 1", Read(out var state));
            Assert.Equal(SafeFileState.Locked, state);
        }
        Assert.False(File.Exists(SafeFile.DamagedCopyOf(Path)));
    }
}

public class TrimPolicyTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Never_while_the_pc_is_in_use()
    {
        var p = new TrimPolicy();
        for (int t = 0; t < 36000; t += 5) Assert.False(p.ShouldTrim(S(t), S(t % 8)));
    }

    [Fact]
    public void Once_per_break()
    {
        var p = new TrimPolicy();
        Assert.False(p.ShouldTrim(S(20), S(15)));    // still starting
        Assert.True(p.ShouldTrim(S(50), S(45)));     // the first one comes after a short pause
        Assert.False(p.ShouldTrim(S(400), S(395)));
        Assert.False(p.ShouldTrim(S(405), S(1)));    // back
        Assert.False(p.ShouldTrim(S(500), S(96)));   // a short pause is not a break
        Assert.True(p.ShouldTrim(S(530), S(126)));
        Assert.False(p.ShouldTrim(S(900), S(496)));
    }
}
