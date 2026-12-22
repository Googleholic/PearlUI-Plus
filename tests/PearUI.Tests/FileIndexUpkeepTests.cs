using System.Diagnostics;
using PearUI.Launcher;
using Xunit;

namespace PearUI.Tests;

/// <summary>The index of names after a lot has come and gone, and changes that arrive many at a time.</summary>
public class FileIndexUpkeepTests
{
    private static (string, bool, DateTime, bool, bool) Item(string name, bool folder = false) => (name, folder, DateTime.UtcNow, false, false);
    private static string[] Find(FileIndexStore s, string word, int most = 100_000) => s.Search(new[] { word }, most, DateTime.UtcNow, default).Select(h => h.Path).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The same changes to the store and to a plain list of paths, in no order: they must go on saying the same.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Says_the_same_as_a_plain_list(int seed)
    {
        var random = new Random(seed);
        var s = new FileIndexStore(@"F:\");
        var plain = new Dictionary<string, bool> { [@"F:"] = true };   // path -> folder
        string[] words = { "plan", "Reel", "café", "x", "日本", "Ünit", "a.b" };
        for (int step = 0; step < 4000; step++)
        {
            var folders = plain.Where(p => p.Value).Select(p => p.Key).ToList();
            string at = folders[random.Next(folders.Count)];
            if (random.Next(5) > 0)
            {
                var items = Enumerable.Range(0, random.Next(1, 5)).Select(i => Item($"{words[random.Next(words.Length)]} {step}-{i}", random.Next(4) == 0)).ToArray();
                Assert.DoesNotContain(-1, s.Add(s.Find(at + "\\", out _), items));
                foreach (var i in items) plain[at + "\\" + i.Item1] = i.Item2;
            }
            else if (at != "F:")
            {
                s.Remove(s.Find(at, out _));
                foreach (string gone in plain.Keys.Where(p => p == at || p.StartsWith(at + "\\")).ToList()) plain.Remove(gone);
            }
        }
        s.Trim();
        Assert.Equal(plain.Count - 1, s.Count);
        foreach (string p in plain.Keys.Skip(1)) Assert.True(s.Find(p.ToUpperInvariant(), out _) > 0, p);
        foreach (string w in new[] { "plan", "REEL", "café", "日本", "ünit", "9-1", "a.b" })
            Assert.Equal(plain.Keys.Skip(1).Where(p => Path.GetFileName(p).Contains(w, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal), Find(s, w));
    }

    [Fact]
    public void Takes_little_room()
    {
        var s = new FileIndexStore(@"F:\");
        int[] folders = s.Add(0, Enumerable.Range(0, 1000).Select(i => Item($"Folder number {i:0000}", true)).ToList());
        foreach (int f in folders) s.Add(f, Enumerable.Range(0, 100).Select(i => Item($"some photo {i:000}.jpg")).ToList());
        s.Trim();
        Assert.Equal(101_000, s.Count);
        // 19 letters and the byte after them, and not much else.
        Assert.InRange(s.Bytes / (double)s.Count, 20, 25);
        Assert.Equal(1000, Find(s, "photo 042").Length);
    }

    [Fact]
    public void One_folder_can_hold_more_than_a_page()
    {
        var s = new FileIndexStore(@"F:\");
        s.Add(0, Enumerable.Range(0, 20_000).Select(i => Item($"file {i:00000}.txt")).ToList());
        Assert.True(s.Find(@"F:\file 19999.txt", out _) > 0);
        s.Remove(s.Find(@"F:\file 10000.txt", out _));
        Assert.Equal(-1, s.Find(@"F:\file 10000.txt", out _));
        Assert.Equal(19_999, Find(s, "file").Length);
        Assert.Equal(new[] { -1 }, s.Add(0, new[] { Item(new string('a', 70_000)) }));   // not a name Windows can have
    }

    // ---------------------------------------------------------------- batches
    private static void Until(Func<bool> so) => Assert.True(SpinWait.SpinUntil(so, 15_000));

    [Fact]
    public void Many_changes_come_in_together_and_none_is_lost()
    {
        string dir = Directory.CreateTempSubdirectory("pearui-batch").FullName;
        using var index = new FileIndex(dir, Array.Empty<string>(), pause: 1200);
        try
        {
            index.Refresh();
            Until(() => index.Ready && !index.Building);
            Assert.True(index.Watched);
            File.WriteAllText(Path.Combine(dir, "first.txt"), "");   // after a quiet time: told at once
            Until(() => index.Count == 1);
            var since = Stopwatch.StartNew();
            for (int i = 0; i < 400; i++)
            {
                File.WriteAllText(Path.Combine(dir, $"kept {i}.txt"), "");
                File.WriteAllText(Path.Combine(dir, $"brief {i}.tmp"), "");
                File.Delete(Path.Combine(dir, $"brief {i}.tmp"));
            }
            // Within the pause nothing has been looked at yet.
            if (since.ElapsedMilliseconds < 800) Assert.Equal(1, index.Count);
            Until(() => index.Count == 401);
            Assert.Empty(index.Search(new[] { "brief" }, 10, default));
        }
        finally { index.Dispose(); for (int i = 0; i < 20; i++) try { Directory.Delete(dir, true); break; } catch { Thread.Sleep(50); } }
    }

    [Fact]
    public void Changes_while_the_folder_is_gone_through_are_taken_in_after()
    {
        string dir = Directory.CreateTempSubdirectory("pearui-while").FullName;
        for (int i = 0; i < 300; i++) File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(dir, $"d{i}")).FullName, "old.txt"), "");
        using var index = new FileIndex(dir, Array.Empty<string>(), pause: 50);
        try
        {
            index.Refresh();
            for (int i = 0; i < 300; i++) File.Move(Path.Combine(dir, $"d{i}", "old.txt"), Path.Combine(dir, $"d{i}", "new.txt"));
            Until(() => !index.Building && index.Search(new[] { "new" }, 1000, default).Count == 300 && index.Search(new[] { "old" }, 1000, default).Count == 0);
        }
        finally { index.Dispose(); for (int i = 0; i < 20; i++) try { Directory.Delete(dir, true); break; } catch { Thread.Sleep(50); } }
    }
}
