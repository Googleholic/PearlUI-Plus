using System.Globalization;
using PearUI.Actions;
using PearUI.Launcher;
using Xunit;

namespace PearUI.Tests;

/// <summary>Sums, the web address, links to Claude, and the names of files: what is kept, what is found, and in which order.</summary>
public class SearchFilesTests
{
    // ---------------------------------------------------------------- sums
    [Theory]
    [InlineData("1+2", 3)]
    [InlineData("12*(3+4)", 84)]
    [InlineData("2^3^2", 512)]          // from the right
    [InlineData("(2^3)^2", 64)]
    [InlineData("-2^2", -4)]
    [InlineData("2^-1", 0.5)]
    [InlineData("7/2", 3.5)]
    [InlineData("10%3", 1)]
    [InlineData("0.1+0.2", 0.3)]
    [InlineData("100000*100000", 10000000000)]
    [InlineData("1,000 x 2", 2000)]
    [InlineData("8 ÷ 2 × 3", 12)]
    [InlineData("8-3-2", 3)]
    [InlineData("--3+1", 4)]
    [InlineData("0*-1", 0)]
    public void Sums(string typed, double answer) =>
        Assert.Equal(answer.ToString("#,0.##########", CultureInfo.CurrentCulture), Calculator.TryCalculate(typed));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("5")]                   // nothing to work out
    [InlineData("1/0")]
    [InlineData("2(3)")]
    [InlineData("(1+2")]
    [InlineData("1+2)")]
    [InlineData("1+")]
    [InlineData("1.2.3+1")]
    [InlineData("1e5+1")]
    [InlineData("3+a")]
    public void NotASum(string typed) => Assert.Null(Calculator.TryCalculate(typed));

    [Fact]
    public void Very_deep_brackets_do_not_run_out_of_stack()
    {
        Assert.Null(Calculator.TryCalculate(new string('(', 400) + "1+1"));
        Assert.Null(Calculator.TryCalculate(new string('-', 400) + "1"));
    }

    // ---------------------------------------------------------------- the web and Claude
    [Fact]
    public void Web_address_for_each_engine()
    {
        Assert.Equal("https://www.google.com/search?q=a%26b%20c", WebSearch.For("a&b c", "Google", ""));
        Assert.StartsWith("https://www.bing.com/", WebSearch.For("x", "Bing", ""));
        Assert.StartsWith("https://duckduckgo.com/", WebSearch.For("x", "DuckDuckGo", ""));
        Assert.Equal("https://find.example.com/?s=caf%C3%A9", WebSearch.For("café", "Custom", " https://find.example.com/?s=%s "));
        Assert.StartsWith("https://www.google.com/", WebSearch.For("x", "Something old", null));
    }

    [Theory]
    [InlineData("https://example.com/?q={q}", true)]
    [InlineData("http://example.com/%s", true)]
    [InlineData("https://example.com/", false)]        // nowhere for the words
    [InlineData("file:///C:/{q}", false)]
    [InlineData("calc.exe {q}", false)]
    [InlineData("{q}", false)]
    [InlineData("https://{q}", false)]                 // the words would choose the site
    [InlineData(null, false)]
    public void Custom_address(string address, bool works)
    {
        Assert.Equal(works, WebSearch.Works(address));
        if (!works) Assert.StartsWith("https://www.google.com/", WebSearch.For("x", "Custom", address));
    }

    [Fact]
    public void Claude_links_keep_the_folder_and_the_words_apart()
    {
        Assert.Equal(@"claude://code/new?folder=F%3A%5CMy%20%26%20Co", ClaudeLinks.Code(@"F:\My & Co"));
        Assert.Equal("claude://code/new?folder=F%3A%5Ca&q=why%3F%26folder%3DC", ClaudeLinks.Code(@"F:\a", "why?&folder=C"));
        Assert.Equal("claude://claude.ai/new?q=two%20words", ClaudeLinks.Chat("two words"));
        Assert.Equal("claude://claude.ai/new", ClaudeLinks.Chat(" "));
        Assert.True(ClaudeLinks.Chat(new string('a', 100_000)).Length < 5000);
        ClaudeLinks.Chat(string.Concat(Enumerable.Repeat("😀", 5000)));   // not cut through the middle of a character
        var (folder, text) = ClaudeLinks.ForFiles(new[] { @"F:\a\one.txt", @"F:\a\two.txt" });
        Assert.Equal(@"F:\a", folder);
        Assert.Equal("\"one.txt\", \"two.txt\": ", text);
    }

    // ---------------------------------------------------------------- noise
    [Theory]
    [InlineData("node_modules", true)]
    [InlineData("NODE_MODULES", true)]
    [InlineData(".git", true)]
    [InlineData("obj", true)]
    [InlineData("MyCache", true)]
    [InlineData("$RECYCLE.BIN", true)]
    [InlineData("Photos", false)]
    [InlineData("target", false)]       // an ordinary word, unless there is a project beside it
    [InlineData("Cached letters", false)]
    public void Noise_by_name(string folder, bool noise) => Assert.Equal(noise, FileNoise.Is(folder));

    [Fact]
    public void Build_output_is_noise_beside_its_project_only()
    {
        Assert.True(FileNoise.Is("target", "app", n => n == "Cargo.toml"));
        Assert.False(FileNoise.Is("target", "Marketing", n => n == "Plan.docx"));
        Assert.True(FileNoise.Is("build", "site", n => n == "package.json"));
        Assert.True(FileNoise.Is("worktrees", ".claude", _ => false));
        Assert.False(FileNoise.Is("worktrees", "Dev", _ => false));
    }

    [Fact]
    public void Inside_noise_and_folders_left_alone()
    {
        Assert.True(FileNoise.Inside(@"F:\", @"F:\a\node_modules\x\y.js"));
        Assert.False(FileNoise.Inside(@"F:\", @"F:\a\node_modules"));   // the folder itself, not something in it
        Assert.False(FileNoise.Inside(@"F:\", @"F:\a\b.txt"));
        var alone = new[] { @"E:\Private" };
        Assert.True(FileNoise.LeftAlone(@"E:\Private", alone));
        Assert.True(FileNoise.LeftAlone(@"e:\private\assets\a.png", alone));
        Assert.False(FileNoise.LeftAlone(@"E:\Private Dev\a.png", alone));
    }

    // ---------------------------------------------------------------- order
    private static double Score(string name, string typed, bool folder = false, int days = 1000, int depth = 3, Func<string, bool> above = null) =>
        FileRank.Score(name, FileRank.Words(typed), folder, days, depth, above);

    [Fact]
    public void Better_names_come_first()
    {
        double[] order =
        {
            Score("invoice.pdf", "invoice"), Score("invoice 12.pdf", "invoice"), Score("invoices.pdf", "invoice"), Score("May invoice.pdf", "invoice"), Score("reinvoiced.pdf", "invoice"),
        };
        Assert.Equal(order.OrderByDescending(s => s), order);
        Assert.True(Score("MyReel.mp4", "reel") > Score("careels.mp4", "reel"));       // a capital starts a word
        Assert.True(Score("a plan.txt", "plan", days: 2) > Score("a plan.txt", "plan", days: 900));
        Assert.True(Score("plan.txt", "plan", depth: 1) > Score("plan.txt", "plan", depth: 9));
        Assert.True(Score("plan.docx", "plan") > Score("plan.dll", "plan"));
    }

    [Fact]
    public void Every_word_must_be_somewhere()
    {
        Assert.Equal(0, Score("reel 5.mp4", "reel travel"));
        Assert.Equal(0, Score("reel 5.mp4", "reel travel", above: _ => false));
        Assert.True(Score("reel 5.mp4", "reel travel", above: w => w == "travel") > 0);
        Assert.Equal(0, Score("other.mp4", "reel travel", above: _ => true));            // the name must have one itself
        Assert.Equal(0, Score("anything", ""));
    }

    [Fact]
    public void Words_can_not_change_the_question() => Assert.Equal(new[] { "a", "OR", "b" }, FileRank.Words("a\" OR 'b*"));

    [Fact]
    public void Merge_keeps_each_file_once_and_the_best()
    {
        var merged = FileRank.Merge(new FileHit[] { new(@"F:\b.txt", false, 5), new(@"f:\B.TXT", false, 9), new(@"F:\a", true, 7), new(@"F:\c", true, 1) }, 2);
        Assert.Equal(new[] { @"f:\B.TXT", @"F:\a" }, merged.Select(m => m.Path));
        Assert.Equal("B.TXT", merged[0].Name);
    }

    // ---------------------------------------------------------------- the names kept
    private static (string, bool, DateTime, bool, bool) Item(string name, bool folder = false, bool closed = false, bool unseen = false) => (name, folder, DateTime.UtcNow, closed, unseen);
    private static List<string> Find(FileIndexStore s, string typed, int most = 50) => s.Search(FileRank.Words(typed), most, DateTime.UtcNow, default).Select(h => h.Path).ToList();

    private static FileIndexStore Filled()
    {
        var s = new FileIndexStore(@"F:\");
        var top = s.Add(0, new[] { Item("Work", true), Item("node_modules", true, true, true), Item("readme.txt") });
        var work = s.Add(top[0], new[] { Item("Reel plan.docx"), Item("Travel", true) });
        s.Add(work[1], new[] { Item("reel 1.mp4"), Item("Café menü.pdf"), Item("banana.txt") });
        return s;
    }

    [Fact]
    public void Finds_by_any_part_and_says_where()
    {
        var s = Filled();
        Assert.Equal(8, s.Count);
        Assert.Equal(new[] { @"F:\Work\Reel plan.docx", @"F:\Work\Travel\reel 1.mp4" }, Find(s, "REEL").Order());
        Assert.Equal(new[] { @"F:\Work\Travel\reel 1.mp4" }, Find(s, "travel reel"));
        Assert.Equal(new[] { @"F:\Work\Travel\banana.txt" }, Find(s, "an a").Where(p => p.EndsWith("banana.txt")));   // twice in one name: once in the list
        Assert.Single(Find(s, "café"));
        Assert.Single(Find(s, "MENÜ"));
        Assert.Empty(Find(s, "node"));
        Assert.Empty(Find(s, "docxTravel"));   // not across two names
        Assert.Single(Find(s, "reel", most: 1));
    }

    [Fact]
    public void Finds_an_entry_by_its_path()
    {
        var s = Filled();
        Assert.Equal(0, s.Find(@"F:\", out _));
        Assert.True(s.Find(@"f:\work\TRAVEL\Banana.txt", out bool closed) > 0 && !closed);
        Assert.Equal(-1, s.Find(@"F:\Work\nothing", out closed));
        Assert.False(closed);
        Assert.Equal(-1, s.Find(@"F:\node_modules\a\b.js", out closed));
        Assert.True(closed);
        Assert.Equal(-1, s.Find(@"G:\Work", out _));
    }

    [Fact]
    public void Taking_out_a_folder_takes_out_what_is_in_it()
    {
        var s = Filled();
        int work = s.Find(@"F:\Work", out _);
        s.Remove(work);
        s.Remove(work);   // twice does no harm
        s.Remove(0);      // nor does the drive itself
        Assert.Empty(Find(s, "reel"));
        Assert.Equal(new[] { @"F:\readme.txt" }, Find(s, "read"));
        Assert.Equal(6, s.Gone);
        Assert.Equal(new[] { -1 }, s.Add(work, new[] { Item("late.txt") }));
        Assert.True(s.Add(0, new[] { Item("Work", true) })[0] > 0);
    }

    [Fact]
    public void Grows_and_stops_when_full()
    {
        var s = new FileIndexStore(@"F:\", most: 5000);
        var ids = s.Add(0, Enumerable.Range(0, 6000).Select(i => Item($"file number {i}.txt")).ToList());
        Assert.True(s.Full);
        Assert.Equal(5000, s.Count);
        Assert.Equal(-1, ids[^1]);
        Assert.Equal(@"F:\file number 4321.txt", Find(s, "4321").Single());
    }

    [Fact]
    public async Task Can_be_searched_while_it_is_filled()
    {
        var s = new FileIndexStore(@"F:\");
        var fill = Task.Run(() => { for (int i = 0; i < 300; i++) s.Add(0, Enumerable.Range(0, 50).Select(n => Item($"name {i} {n}")).ToList()); });
        while (!fill.IsCompleted) Assert.True(Find(s, "name").Count <= 50);
        await fill;
        Assert.Equal(15000, s.Count);
    }
}

/// <summary>The index of a real folder: built, and following what changes in it.</summary>
public sealed class FileIndexTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pearui-index").FullName;
    private readonly FileIndex _index;

    public FileIndexTests()
    {
        Directory.CreateDirectory(In(@"Papers\2026"));
        File.WriteAllText(In(@"Papers\2026\lease.pdf"), "");
        Directory.CreateDirectory(In(@"node_modules\left"));
        File.WriteAllText(In(@"node_modules\left\leftpad.js"), "");
        Directory.CreateDirectory(In("Private"));
        File.WriteAllText(In(@"Private\secretplan.txt"), "");
        _index = new FileIndex(_dir, new[] { In("Private") }, settle: 50);
        _index.Refresh();
        Until(() => _index.Ready && !_index.Building);
    }

    public void Dispose()
    {
        _index.Dispose();
        for (int i = 0; i < 20; i++) try { Directory.Delete(_dir, true); return; } catch { Thread.Sleep(50); }
    }

    private string In(string path) => Path.Combine(_dir, path);
    private string[] Find(string word) => _index.Search(new[] { word }, 20, default).Select(h => h.Path).ToArray();
    private static void Until(Func<bool> so) => Assert.True(SpinWait.SpinUntil(so, 10_000));

    [Fact]
    public void Has_the_files_but_not_noise_or_folders_left_alone()
    {
        Assert.Equal(new[] { In(@"Papers\2026\lease.pdf") }, Find("lease"));
        Assert.Empty(Find("leftpad"));
        Assert.Empty(Find("secretplan"));
        Assert.Empty(Find("Private"));
    }

    [Fact]
    public void Follows_new_renamed_moved_and_deleted()
    {
        Directory.CreateDirectory(In(@"New\Deep"));
        File.WriteAllText(In(@"New\Deep\quote.docx"), "");
        Until(() => Find("quote").SequenceEqual(new[] { In(@"New\Deep\quote.docx") }));
        File.Move(In(@"New\Deep\quote.docx"), In(@"New\Deep\signed.docx"));
        Until(() => Find("signed").Length == 1 && Find("quote").Length == 0);
        Directory.Move(In("New"), In("Old"));
        Until(() => Find("signed").SequenceEqual(new[] { In(@"Old\Deep\signed.docx") }));
        Directory.Delete(In("Old"), true);
        Until(() => Find("signed").Length == 0);
        File.WriteAllText(In(@"node_modules\left\rightpad.js"), "");
        File.WriteAllText(In(@"Private\another.txt"), "");
        File.WriteAllText(In("last.txt"), "");
        Until(() => Find("last").Length == 1);
        Assert.Empty(Find("rightpad"));
        Assert.Empty(Find("another"));
    }
}
