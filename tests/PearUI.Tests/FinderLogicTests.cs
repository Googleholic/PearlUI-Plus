using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

/// <summary>Finder's tags and renaming several files at once.</summary>
public sealed class FinderLogicTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pearui-finder-").FullName;
    private readonly string _journals = Directory.CreateTempSubdirectory("pearui-journals-").FullName;
    public void Dispose() { Directory.Delete(_dir, true); Directory.Delete(_journals, true); }
    private void Run(IReadOnlyList<(string From, string To)> steps) => RenameJournal.Run(_journals, steps).Close();

    private string At(string name) => Path.Combine(_dir, name);
    private string Make(string name, string text = null) { File.WriteAllText(At(name), text ?? name); return At(name); }
    private static readonly HashSet<string> Nothing = new();

    private static List<(string, bool)> Files(params string[] paths) => paths.Select(p => (p, false)).ToList();

    // ---------------------------------------------------------------- names
    [Fact]
    public void Replacing_text_ignores_capitals_and_leaves_the_extension()
    {
        var steps = RenamePlan.Make(Files(@"C:\x\IMG_jpg.jpg"), RenamePlan.Replace("img_JPG", "Beach"), Nothing);
        Assert.Equal("Beach.jpg", steps[0].NewName);
    }

    [Theory]
    [InlineData("001", "Wedding 001.arw", "Wedding 002.arw")]
    [InlineData("9", "Wedding 9.arw", "Wedding 10.arw")]
    [InlineData("", "Wedding 1.arw", "Wedding 2.arw")]
    [InlineData("x", "Wedding 1.arw", "Wedding 2.arw")]
    public void The_start_gives_the_digits(string start, string first, string second)
    {
        var steps = RenamePlan.Make(Files(@"C:\x\a.arw", @"C:\x\b.arw"), RenamePlan.Number("Wedding ", start, before: false), Nothing);
        Assert.Equal(new[] { first, second }, steps.Select(s => s.NewName));
    }

    [Fact]
    public void A_folder_has_no_extension()
    {
        var steps = RenamePlan.Make(new[] { (@"C:\x\Shoot 1.2", true) }, RenamePlan.Add(" raw", before: false), Nothing);
        Assert.Equal("Shoot 1.2 raw", steps[0].NewName);
    }

    [Fact]
    public void Clashes_are_found()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\x\a1.jpg", @"C:\x\a2.jpg", @"C:\x\b.jpg" };
        Assert.All(RenamePlan.Make(Files(@"C:\x\a1.jpg", @"C:\x\a2.jpg"), (_, _) => "c", taken), s => Assert.Equal(RenamePlan.Problem.SameAsAnother, s.Problem));
        Assert.Equal(RenamePlan.Problem.Exists, RenamePlan.Make(Files(@"C:\x\a1.jpg"), (_, _) => "B", taken)[0].Problem);
        // The name of a file that gets another name itself is free.
        Assert.All(RenamePlan.Make(Files(@"C:\x\a1.jpg", @"C:\x\a2.jpg"), (n, _) => n == "a1" ? "a2" : "a3", taken), s => Assert.Equal(RenamePlan.Problem.None, s.Problem));
        // One that keeps its name is in the way of another that wants it.
        Assert.Equal(RenamePlan.Problem.SameAsAnother, RenamePlan.Make(Files(@"C:\x\a1.jpg", @"C:\x\a2.jpg"), (_, _) => "a2", taken)[0].Problem);
    }

    [Theory]
    [InlineData("a:b")] [InlineData("a\\b")] [InlineData("con")] [InlineData("a?")]
    public void Names_Windows_cannot_store_are_refused(string name) =>
        Assert.Equal(RenamePlan.Problem.Invalid, RenamePlan.Make(Files(@"C:\x\a.jpg"), (_, _) => name, Nothing)[0].Problem);

    [Fact]
    public void An_empty_name_is_refused() =>
        Assert.Equal(RenamePlan.Problem.Empty, RenamePlan.Make(Files(@"C:\x\a.jpg"), RenamePlan.Replace("a", ""), Nothing)[0].Problem);

    // ---------------------------------------------------------------- renaming
    [Fact]
    public void Files_can_take_each_others_names_and_go_back()
    {
        var steps = new List<(string From, string To)> { (Make("1.txt"), At("2.txt")), (Make("2.txt"), At("3.txt")), (Make("3.txt"), At("1.txt")) };
        Run(steps);
        Assert.Equal("1.txt", File.ReadAllText(At("2.txt")));
        Assert.Equal("3.txt", File.ReadAllText(At("1.txt")));
        Run(steps.Select(s => (s.To, s.From)).ToList());
        Assert.All(new[] { "1.txt", "2.txt", "3.txt" }, n => Assert.Equal(n, File.ReadAllText(At(n))));
        Assert.Equal(3, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void Only_the_capitals_can_change()
    {
        Run(new[] { (Make("photo.JPG"), At("Photo.jpg")) });
        Assert.Equal("Photo.jpg", Path.GetFileName(Directory.GetFiles(_dir).Single()));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void When_one_fails_all_keep_their_names_and_nothing_is_overwritten(bool swapping)
    {
        Make("taken.txt", "precious");
        var steps = new List<(string, string)> { (Make("a.txt"), At(swapping ? "b.txt" : "c.txt")), (Make("b.txt"), At("taken.txt")) };
        Assert.ThrowsAny<IOException>(() => Run(steps));
        Assert.Equal(new[] { "a.txt", "b.txt", "taken.txt" }, Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
        Assert.Equal("precious", File.ReadAllText(At("taken.txt")));
        Assert.Equal("a.txt", File.ReadAllText(At("a.txt")));
    }

    // ---------------------------------------------------------------- tags
    [Fact]
    public void Tags_and_their_names_survive_a_restart()
    {
        var book = new TagBook(At("tags.json"));
        book.Set(@"C:\x\a.jpg", 0b10001);
        book.Rename(0, "Delivered");
        book.Save();
        var again = new TagBook(At("tags.json"));
        Assert.Equal(0b10001, again.Of(@"c:\X\A.jpg"));
        Assert.Equal("Delivered", again.NameOf(0));
        Assert.Equal(new[] { @"C:\x\a.jpg" }, again.With(4));
        Assert.False(again.IsUsed(1));
    }

    [Fact]
    public void Tags_follow_a_folder_and_what_is_in_it_but_not_its_namesakes()
    {
        var book = new TagBook(At("tags.json"));
        book.Set(@"C:\x\Shoot", 1); book.Set(@"C:\x\Shoot\a.jpg", 2); book.Set(@"C:\x\Shoot 2\a.jpg", 4);
        Assert.True(book.Move(@"C:\x\Shoot\", @"D:\Done"));
        Assert.Equal((1, 2, 4, 0), (book.Of(@"D:\Done"), book.Of(@"D:\Done\a.jpg"), book.Of(@"C:\x\Shoot 2\a.jpg"), book.Of(@"C:\x\Shoot")));
    }

    [Fact]
    public void A_file_in_the_bin_keeps_its_tags_for_when_it_is_put_back()
    {
        var book = new TagBook(At("tags.json"));
        book.Set(@"C:\x\a.jpg", 1);
        book.Trash(@"C:\x\a.jpg");
        Assert.Equal(0, book.Of(@"C:\x\a.jpg"));
        Assert.False(book.IsUsed(0));
        book.PutBack(@"C:\x\a.jpg", @"C:\x\a 2.jpg");
        Assert.Equal(1, book.Of(@"C:\x\a 2.jpg"));
    }

    [Fact]
    public void A_damaged_file_is_not_overwritten()
    {
        Make("tags.json", "{ broken");
        var book = new TagBook(At("tags.json"));
        book.Set(@"C:\x\a.jpg", 1);
        book.Save();
        Assert.Equal("{ broken", File.ReadAllText(At("tags.json")));
    }

    // ---------------------------------------------------------------- the cloud
    [Theory]
    [InlineData("FAT32", "someone@example.com - Google Drive", true)]
    [InlineData("FAT32", "a.very.long.name@example.com -...", true)]
    [InlineData("FAT32", "Google Drive", true)]
    [InlineData("FAT32", "EOS_DIGITAL", false)]
    [InlineData("NTFS", "someone@example.com", false)]
    public void Google_Drive_letters_are_recognised(string format, string label, bool cloud) => Assert.Equal(cloud, CloudFiles.IsGoogle(format, label));
}
