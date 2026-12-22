using System.IO;
using PearUI.Native;
using Xunit;

namespace PearUI.Tests;

public class QuietWatcherTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pear-watch").FullName;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private int _calls;

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private QuietWatcher Watch(int pause, Action ended = null) => new(_folder, true, NotifyFilters.FileName | NotifyFilters.DirectoryName, TimeSpan.FromMilliseconds(pause),
        names => { lock (_seen) { _calls++; _seen.UnionWith(names); } }, ended: ended);

    private bool Wait(Func<bool> until)
    {
        for (int i = 0; i < 200; i++) { lock (_seen) if (until()) return true; Thread.Sleep(25); }
        return false;
    }

    [Fact]
    public void Tells_what_was_made_renamed_and_deleted_also_in_subfolders()
    {
        using var w = Watch(10);
        string sub = Path.Combine(_folder, "sub"), a = Path.Combine(sub, "ä 1.txt"), b = Path.Combine(sub, "b.txt");
        Directory.CreateDirectory(sub);
        File.WriteAllText(a, "x");
        Assert.True(Wait(() => _seen.Contains(sub) && _seen.Contains(a)));
        File.Move(a, b);
        Assert.True(Wait(() => _seen.Contains(b)));
        lock (_seen) _seen.Clear();
        File.Delete(b);
        Assert.True(Wait(() => _seen.Contains(b)));
    }

    [Fact]
    public void Many_changes_come_in_few_batches_and_none_is_lost()
    {
        using var w = Watch(300);
        for (int i = 0; i < 400; i++) File.WriteAllText(Path.Combine(_folder, i + ".tmp"), "");
        Assert.True(Wait(() => _seen.Count == 400));
        Assert.InRange(_calls, 1, 20);
    }

    [Fact]
    public void Says_nothing_after_it_was_closed()
    {
        bool ended = false;
        var w = Watch(10, () => ended = true);
        w.Dispose();
        Thread.Sleep(150);
        File.WriteAllText(Path.Combine(_folder, "late.txt"), "");
        Thread.Sleep(150);
        Assert.Empty(_seen);
        Assert.False(ended);
    }

    [Fact]
    public void Goes_on_when_the_thread_that_made_it_ends()
    {
        QuietWatcher w = null;
        bool ended = false;
        var maker = new Thread(() => w = Watch(10, () => ended = true));
        maker.Start();
        maker.Join();
        Thread.Sleep(100);
        string late = Path.Combine(_folder, "late.txt");
        File.WriteAllText(late, "");
        Assert.True(Wait(() => _seen.Contains(late)));
        Assert.False(ended);
        w.Dispose();
    }

    [Fact]
    public void A_folder_that_is_not_there_is_an_error() =>
        Assert.Throws<System.ComponentModel.Win32Exception>(() => new QuietWatcher(Path.Combine(_folder, "no"), false, NotifyFilters.FileName, TimeSpan.Zero, _ => { }));

    [Fact]
    public void A_damaged_answer_ends_the_reading()
    {
        var into = new HashSet<string>();
        QuietWatcher.Read(new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 200, 0, 0, 0, 65, 0 }, @"C:\", into);
        QuietWatcher.Read(new byte[5], @"C:\", into);
        Assert.Empty(into);
    }
}
