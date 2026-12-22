using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

// These need NTFS, which the temporary folder of a Windows PC is on.
public sealed class WebMarkTests : IDisposable
{
    private const string Mark = "[ZoneTransfer]\r\nZoneId=3\r\n";
    private readonly string _dir = Directory.CreateTempSubdirectory("pearui-mark-").FullName;

    public void Dispose()
    {
        foreach (string f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private string Make(string name)
    {
        string path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "x");
        return path;
    }

    private static string MarkOf(string path) => File.Exists(path + ":Zone.Identifier") ? File.ReadAllText(path + ":Zone.Identifier") : null;

    [Fact]
    public void Everything_from_a_marked_archive_gets_its_mark_and_keeps_its_date()
    {
        string archive = Make("a.zip"), plain = Make(@"out\one.exe"), deep = Make(@"out\sub\two.exe"), hidden = Make(@"out\three.exe");
        File.WriteAllText(archive + ":Zone.Identifier", Mark);
        var date = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(plain, date);
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.ReadOnly);

        WebMark.Copy(archive, Path.Combine(_dir, "out"));

        Assert.All(new[] { plain, deep, hidden }, f => Assert.Equal(Mark, MarkOf(f)));
        Assert.Equal(date, File.GetLastWriteTimeUtc(plain));
        Assert.Equal(FileAttributes.Hidden | FileAttributes.ReadOnly, File.GetAttributes(hidden));
        Assert.Equal("x", File.ReadAllText(plain));
    }

    [Fact]
    public void Nothing_from_an_unmarked_archive_does()
    {
        string archive = Make("a.zip"), file = Make(@"out\one.exe");
        WebMark.Copy(archive, Path.Combine(_dir, "out"));
        Assert.Null(MarkOf(file));
    }

    [Fact]
    public void A_missing_archive_or_folder_does_no_harm()
    {
        WebMark.Copy(Path.Combine(_dir, "none.zip"), _dir);
        string archive = Make("a.zip");
        File.WriteAllText(archive + ":Zone.Identifier", Mark);
        WebMark.Copy(archive, Path.Combine(_dir, "none"));
        Assert.Equal(Mark, MarkOf(archive));
    }
}
