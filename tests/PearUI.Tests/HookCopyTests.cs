using PearUI.WindowControls;
using Xunit;

namespace PearUI.Tests;

public class HookCopyTests : IDisposable
{
    private static readonly byte[] Shipped = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
    private readonly string _folder = Directory.CreateTempSubdirectory("pearui-hook").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_copy_is_made_once_and_nothing_else_is_left()
    {
        string first = HookCopy.Prepare(Shipped, _folder);
        Assert.Equal(first, HookCopy.Prepare(Shipped, _folder));
        Assert.Equal(new[] { first }, Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_changed_or_cut_off_copy_is_replaced()
    {
        string path = HookCopy.Prepare(Shipped, _folder);
        File.WriteAllBytes(path, Shipped[..100]);
        Assert.Equal(Shipped, File.ReadAllBytes(HookCopy.Prepare(Shipped, _folder)));
        var changed = Shipped.ToArray();
        changed[4000] ^= 1;
        File.WriteAllBytes(path, changed);
        Assert.Equal(Shipped, File.ReadAllBytes(HookCopy.Prepare(Shipped, _folder)));
    }

    [Fact]
    public void A_damaged_copy_that_is_in_use_is_gone_round()
    {
        string path = HookCopy.Prepare(Shipped, _folder);
        File.WriteAllBytes(path, new byte[Shipped.Length]);
        using var inUse = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string other = HookCopy.Prepare(Shipped, _folder);
        Assert.NotEqual(path, other);
        Assert.Equal(Shipped, File.ReadAllBytes(other));
    }
}
