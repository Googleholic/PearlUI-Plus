using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class StampWatchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pearui-stamp-").FullName;
    public void Dispose() => TestFolder.Delete(_folder);

    [Fact]
    public void Tells_each_write_once_also_while_the_writer_keeps_the_file_open()
    {
        string file = Path.Combine(_folder, "log");
        using var open = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite, 0);
        open.Write(new byte[100]);
        var watch = new StampWatch(file, Path.Combine(_folder, "missing"));
        Assert.False(watch.Changed());
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(30);
            open.Position = 0;   // the size stays the same, as in the database's log
            open.WriteByte((byte)i);
            Assert.True(watch.Changed());
            Assert.False(watch.Changed());
        }
    }

    [Fact]
    public void A_file_that_appears_or_goes_is_a_change()
    {
        string file = Path.Combine(_folder, "later");
        var watch = new StampWatch(file);
        Assert.False(watch.Changed());
        File.WriteAllText(file, "x");
        Assert.True(watch.Changed());
        File.Delete(file);
        Assert.True(watch.Changed());
        Assert.False(watch.Changed());
    }
}
