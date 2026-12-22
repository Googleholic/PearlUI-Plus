using System.Diagnostics;
using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

public class FolderSizesTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pearui-sizes-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly List<string> _links = new();

    public void Dispose()
    {
        foreach (string link in _links) if (Directory.Exists(link)) Directory.Delete(link);   // first, so that deleting never goes through one
        TestFolder.Delete(_root);
    }

    private string Put(string name, int size)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        _links.Add(link);
        Assert.True(Directory.Exists(link));
    }

    private static async Task<Dictionary<string, FolderSizes.Total>> Run(FolderSizes sizes, params string[] folders)
    {
        var found = new Dictionary<string, FolderSizes.Total>();
        await sizes.Run("test", folders, batch => { foreach (var f in batch) if (f.Done) found[f.Path] = f.Total; }, aside: false, default);
        return found;
    }

    [Fact]
    public async Task Everything_below_counts_and_every_level_is_remembered()
    {
        Put(@"a\1.bin", 100);
        Put(@"a\b\2.bin", 20);
        Put(@"a\b\c\d\e\3.bin", 3);
        Directory.CreateDirectory(Path.Combine(_root, @"a\empty"));
        var sizes = new FolderSizes();
        string a = Path.Combine(_root, "a");
        Assert.Equal(new FolderSizes.Total(123, 0, false), (await Run(sizes, a))[a]);
        Assert.Equal(23, sizes.Known(Path.Combine(a, "b"))?.Size);
        Assert.Equal(0, sizes.Known(Path.Combine(a, "empty") + "\\")?.Size);
        Assert.Null(sizes.Known(Path.Combine(a, @"b\c\d\e")));   // too deep to be kept
    }

    [Fact]
    public async Task Links_are_not_followed()
    {
        Put(@"real\big.bin", 5000);
        Put(@"a\small.bin", 7);
        string link = Path.Combine(_root, @"a\link"), loop = Path.Combine(_root, @"a\loop"), a = Path.Combine(_root, "a");
        Junction(link, Path.Combine(_root, "real"));
        Junction(loop, _root);
        var found = await Run(new FolderSizes(), a, link);
        Assert.Equal(7, found[a].Size);
        Assert.False(found[a].Partial);
        Assert.False(found.ContainsKey(link));
        Assert.Equal(new[] { "link", "loop" }, FolderSizes.List(a).Where(c => c.IsLink).Select(c => c.Name).Order());
    }

    [Fact]
    public async Task Files_that_are_only_in_the_cloud_count_apart()
    {
        File.SetAttributes(Put(@"a\far.bin", 400), FileAttributes.Offline);
        Put(@"a\near.bin", 10);
        string a = Path.Combine(_root, "a");
        Assert.Equal(new FolderSizes.Total(410, 400, false), (await Run(new FolderSizes(), a))[a]);
        Assert.True(FolderSizes.List(a).Single(c => c.Name == "far.bin").Online);
    }

    [Fact]
    public async Task A_total_goes_out_of_date()
    {
        Put(@"a\b\1.bin", 1);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var sizes = new FolderSizes(now: () => now);
        string a = Path.Combine(_root, "a");
        await Run(sizes, a);
        now = now.AddSeconds(20);
        Assert.NotNull(sizes.Known(a, now));   // a folder that changes all the time is not walked all the time
        now = now.AddSeconds(20);
        Assert.Null(sizes.Known(a, now));
        Assert.NotNull(sizes.Known(a));
        now = now.AddMinutes(10);
        Assert.Null(sizes.Known(a));
        Put(@"a\b\2.bin", 1);
        Assert.Equal(2, (await Run(sizes, a))[a].Size);   // asked again: counted again
        sizes.Forget(Path.Combine(a, "b"));
        Assert.Null(sizes.Known(a));   // what holds it is wrong too
    }

    [Fact]
    public async Task The_memory_has_a_limit()
    {
        for (int i = 0; i < 40; i++) Put($@"a\{i}\x.bin", 1);
        var sizes = new FolderSizes(most: 20);
        await Run(sizes, Path.Combine(_root, "a"));
        Assert.InRange(sizes.Count, 1, 20);
    }

    [Fact]
    public async Task One_walk_at_a_time_on_a_drive_and_a_stopped_one_says_nothing_more()
    {
        Put(@"a\1.bin", 1);
        Put(@"b\1.bin", 1);
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b");
        var sizes = new FolderSizes();
        using var hold = new ManualResetEventSlim();
        using var inside = new ManualResetEventSlim();
        var first = sizes.Run("test", new[] { a }, _ => { inside.Set(); hold.Wait(); }, false, default);
        Assert.True(inside.Wait(5000));
        bool second = false, third = false;
        using var stop = new CancellationTokenSource();
        var waiting = sizes.Run("test", new[] { b }, _ => second = true, false, stop.Token);
        await sizes.Run("other", new[] { b }, _ => third = true, false, default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(third);
        Assert.False(second);
        stop.Cancel();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        hold.Set();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(second);
        await sizes.Run("test", new[] { b }, _ => second = true, false, default).WaitAsync(TimeSpan.FromSeconds(5));   // the drive is free again
        Assert.True(second);
    }

    [Fact]
    public async Task A_folder_that_is_gone_is_left_out() =>
        Assert.Empty(await Run(new FolderSizes(), Path.Combine(_root, "nothing here")));

    [Theory]
    [InlineData(DriveType.Fixed, "NTFS", "Data", true)]
    [InlineData(DriveType.Removable, "exFAT", "", true)]
    [InlineData(DriveType.Fixed, "FAT32", "name@example.com - Google Drive", false)]
    [InlineData(DriveType.Fixed, "FUSE-rclone", "remote", false)]
    [InlineData(DriveType.Network, "NTFS", "share", false)]
    [InlineData(DriveType.CDRom, "UDF", "disc", false)]
    public void Only_drives_of_this_PC_are_walked_unasked(DriveType type, string format, string label, bool local) => Assert.Equal(local, CloudFiles.IsLocal(type, format, label));

    [Fact]
    public void The_drive_is_the_one_a_link_leads_to()
    {
        string link = Path.Combine(_root, "link");
        Junction(link, Directory.CreateDirectory(Path.Combine(_root, "real")).FullName);
        Assert.Equal(CloudFiles.LocalDrive(_root), CloudFiles.LocalDrive(link));
        Assert.Null(CloudFiles.LocalDrive(@"\\server\share\folder"));
        Assert.True(CloudFiles.IsLink(link, File.GetAttributes(link)));
    }

    [Theory]
    [InlineData(0x9000001A, true)]
    [InlineData(0x9000701A, true)]
    [InlineData(0xA0000003, false)]   // a junction
    [InlineData(0xA000000C, false)]   // a symbolic link
    public void Cloud_folders_are_not_links(uint tag, bool cloud) => Assert.Equal(cloud, CloudFiles.IsCloudTag(tag));
}
