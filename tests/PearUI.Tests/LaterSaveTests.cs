using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class LaterSaveTests
{
    private readonly List<string> _written = new();
    private readonly List<Exception> _failed = new();

    [Fact]
    public void Saves_in_quick_succession_are_written_once_with_the_newest()
    {
        var save = new LaterSave(_written.Add, _failed.Add, delayMs: 60_000);
        save.Save("a"); save.Save("b"); save.Save("c");
        Assert.Empty(_written);
        save.Flush();
        save.Flush();
        Assert.Equal(new[] { "c" }, _written);
    }

    [Fact]
    public void Writes_by_itself_after_a_moment()
    {
        using var done = new ManualResetEventSlim();
        new LaterSave(_ => done.Set(), _failed.Add, delayMs: 1).Save("a");
        Assert.True(done.Wait(10_000));
    }

    [Fact]
    public void A_flush_waits_for_the_write_that_is_under_way_and_adds_what_came_since()
    {
        using var started = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        var save = new LaterSave(t => { started.Set(); goOn.Wait(10_000); lock (_written) _written.Add(t); }, _failed.Add, delayMs: 1);
        save.Save("a");
        Assert.True(started.Wait(10_000));
        save.Save("b");
        var flush = Task.Run(save.Flush);
        Assert.False(flush.Wait(50));
        goOn.Set();
        Assert.True(flush.Wait(10_000));
        Assert.Equal(new[] { "a", "b" }, _written);
    }

    [Fact]
    public void A_failed_write_is_kept_for_the_next_flush()
    {
        bool busy = true;
        var save = new LaterSave(t => { if (busy) throw new IOException("busy"); _written.Add(t); }, _failed.Add, delayMs: 60_000);
        save.Save("a");
        save.Flush();
        Assert.Single(_failed);
        busy = false;
        save.Flush();
        Assert.Equal(new[] { "a" }, _written);
    }
}
