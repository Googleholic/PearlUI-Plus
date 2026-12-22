using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

public class DownloadsTidyTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pearui-tidy-" + Guid.NewGuid().ToString("N"))).FullName;
    private string Downloads => Directory.CreateDirectory(Path.Combine(_root, "in")).FullName;
    private string Kept => Directory.CreateDirectory(Path.Combine(_root, "kept")).FullName;
    private string Journal => Path.Combine(_root, "journal");
    public void Dispose() => TestFolder.Delete(_root);

    // ---------------------------------------------------------------- what is suggested
    private static DownloadsTidy.Entry Of(string name, double days, bool dir = false, long size = 10, double? made = null, bool known = true) =>
        new(@"C:\in\" + name, dir, size, Now.AddDays(-days), Now.AddDays(-(made ?? days)), Now.AddDays(-days), known);

    private static string Plan(string destination, params DownloadsTidy.Entry[] entries) =>
        string.Join(", ", DownloadsTidy.Plan(entries, Now, destination).Select(i => $"{i.Entry.Name} {i.Reason}"));

    [Fact]
    public void Installers_go_after_two_weeks_and_the_rest_after_two_months() =>
        Assert.Equal("photo.jpg Old, setup.EXE Installer, very old.msi Installer", Plan(null,
            Of("setup.EXE", 15), Of("new.exe", 13), Of("photo.jpg", 61), Of("report.pdf", 59), Of("very old.msi", 400)));

    [Fact]
    public void An_archive_goes_when_what_was_in_it_is_beside_it()
    {
        Assert.Equal("a.zip Unpacked, b.tar.gz Unpacked", Plan(null, Of("a.zip", 2), Of("a", 1, dir: true), Of("b.tar.gz", 2), Of("b", 1, dir: true)));
        Assert.Equal("", Plan(null, Of("a.zip", 2), Of("a", 1, dir: true, size: 0)));              // an empty folder
        Assert.Equal("", Plan(null, Of("a.zip", 2), Of("a", 1, dir: true, made: 5)));              // it was there before the archive came
        Assert.Equal("", Plan(null, Of("a.txt", 2), Of("a", 1, dir: true), Of("c.zip", 2)));
    }

    [Fact]
    public void Folders_go_when_everything_in_them_is_old_and_was_seen() =>
        Assert.Equal("old Old", Plan(null, Of("old", 90, dir: true), Of("huge", 90, dir: true, known: false), Of("used", 5, dir: true, made: 300)));

    [Fact]
    public void The_folder_they_go_to_stays() =>
        Assert.Equal("old 2 Old", Plan(@"C:\in\old\archive\", Of("old", 90, dir: true), Of("old 2", 90, dir: true)));

    // ---------------------------------------------------------------- reading the folder
    private string Put(string folder, string name, string text = "x", int days = 100)
    {
        string path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-days));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-days));
        return path;
    }

    [Fact]
    public void What_must_stay_is_not_even_listed()
    {
        Put(Downloads, "plain.txt");
        Put(Downloads, "film.mp4.crdownload");
        Put(Downloads, ".dotfile");
        File.SetAttributes(Put(Downloads, "hidden.txt"), FileAttributes.Hidden);
        File.SetAttributes(Put(Downloads, "cloud.txt"), FileAttributes.Offline);
        Assert.Equal("plain.txt", Assert.Single(DownloadsTidy.Read(Downloads)).Name);
    }

    [Fact]
    public void A_folder_is_as_new_as_the_newest_file_in_it()
    {
        Put(Downloads, @"a\deep\old.txt", "12345");
        Put(Downloads, @"a\deep\new.txt", "123", days: 3);
        Put(Downloads, @"repo\.git\HEAD");
        Put(Downloads, @"far\x.txt");
        File.SetAttributes(Path.Combine(Downloads, @"far\x.txt"), FileAttributes.Offline);
        var all = DownloadsTidy.Read(Downloads).ToDictionary(e => e.Name);
        Assert.Equal((8L, true), (all["a"].Size, all["a"].Known));
        Assert.True((DateTime.UtcNow - all["a"].Date).TotalDays < 4);
        Assert.False(all["repo"].Known);
        Assert.False(all["far"].Known);
    }

    // ---------------------------------------------------------------- moving and taking back
    private List<DownloadsTidy.Entry> Listed(params string[] names) => DownloadsTidy.Read(Downloads).Where(e => names.Contains(e.Name)).OrderBy(e => Array.IndexOf(names, e.Name)).ToList();

    [Fact]
    public void Moves_and_after_a_restart_brings_back()
    {
        Put(Downloads, "a.txt", "aa");
        Put(Downloads, @"dir.v1\b.txt", "bb");
        var moved = new TidyMoves(Journal).Move(Listed("a.txt", "dir.v1"), Kept);
        Assert.Empty(moved.Failed);
        Assert.Equal(2, moved.Moved.Count);
        Assert.Equal("aa", File.ReadAllText(Path.Combine(Kept, "a.txt")));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(Kept, @"dir.v1\b.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(Downloads));

        var again = new TidyMoves(Journal);
        Assert.Equal(2, again.CanUndo());
        Assert.Equal(2, again.Undo().Moved.Count);
        Assert.Equal("aa", File.ReadAllText(Path.Combine(Downloads, "a.txt")));
        Assert.True(File.Exists(Path.Combine(Downloads, @"dir.v1\b.txt")));
        Assert.Equal(0, again.CanUndo());
        Assert.Empty(again.Undo().Moved);
    }

    [Fact]
    public void Nothing_is_ever_replaced()
    {
        Put(Kept, "a.txt", "theirs");
        Put(Downloads, "a.txt", "mine");
        var moves = new TidyMoves(Journal);
        Assert.Equal(Path.Combine(Kept, "a 2.txt"), moves.Move(Listed("a.txt"), Kept).Moved.Single().To);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(Kept, "a.txt")));
        Put(Downloads, "a.txt", "newer");
        Assert.Equal(Path.Combine(Downloads, "a 2.txt"), moves.Undo().Moved.Single().To);
        Assert.Equal(("newer", "mine"), (File.ReadAllText(Path.Combine(Downloads, "a.txt")), File.ReadAllText(Path.Combine(Downloads, "a 2.txt"))));
    }

    /// <summary>Somebody else makes a file of that name at the last moment, or the power goes.</summary>
    private sealed class Odd : RenameDisk
    {
        public Action<string, string> Before;
        private readonly SameDriveDisk _real = new();
        public override void Move(string from, string to) { Before?.Invoke(from, to); _real.Move(from, to); }
    }

    [Fact]
    public void A_name_that_is_taken_at_the_last_moment_is_left_alone_and_the_journal_follows()
    {
        Put(Downloads, "a.txt", "mine");
        bool once = false;
        var disk = new Odd { Before = (_, to) => { if (!once) { once = true; File.WriteAllText(to, "theirs"); } } };
        var moved = new TidyMoves(Journal, disk).Move(Listed("a.txt"), Kept);
        Assert.Equal(Path.Combine(Kept, "a 2.txt"), moved.Moved.Single().To);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(Kept, "a.txt")));
        Assert.Equal(Path.Combine(Downloads, "a.txt"), new TidyMoves(Journal).Undo().Moved.Single().To);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(Downloads, "a.txt")));
    }

    [Fact]
    public void Cut_off_halfway_the_moved_ones_can_still_come_back()
    {
        Put(Downloads, "a.txt");
        Put(Downloads, "b.txt");
        var disk = new Odd { Before = (from, _) => { if (from.EndsWith("b.txt")) throw new InvalidOperationException("the power"); } };
        Assert.Throws<InvalidOperationException>(() => new TidyMoves(Journal, disk).Move(Listed("a.txt", "b.txt"), Kept));
        Assert.True(File.Exists(Path.Combine(Kept, "a.txt")));
        var later = new TidyMoves(Journal);
        Assert.Equal(1, later.CanUndo());
        later.Undo();
        Assert.True(File.Exists(Path.Combine(Downloads, "a.txt")) && File.Exists(Path.Combine(Downloads, "b.txt")));
    }

    [Fact]
    public void Files_in_use_or_changed_since_stay()
    {
        Put(Downloads, "open.txt");
        Put(Downloads, "changed.txt");
        Put(Downloads, "fine.txt");
        var list = Listed("open.txt", "changed.txt", "fine.txt");
        File.WriteAllText(Path.Combine(Downloads, "changed.txt"), "something else");
        TidyMoves.Result moved;
        using (new FileStream(Path.Combine(Downloads, "open.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) moved = new TidyMoves(Journal).Move(list, Kept);
        Assert.Equal("fine.txt", Path.GetFileName(moved.Moved.Single().From));
        Assert.Equal(new[] { "changed.txt", "open.txt" }, moved.Failed.Select(f => Path.GetFileName(f.Path)).Order());
        Assert.True(File.Exists(Path.Combine(Downloads, "open.txt")));
        Assert.Equal(1, new TidyMoves(Journal).CanUndo());
    }

    [Fact]
    public void Undo_leaves_a_file_alone_that_is_not_the_one_it_moved()
    {
        Put(Downloads, "a.txt");
        var moves = new TidyMoves(Journal);
        string at = moves.Move(Listed("a.txt"), Kept).Moved.Single().To;
        File.Move(at, at + ".away");
        File.WriteAllText(at, "another");
        Assert.Equal(0, moves.CanUndo());
        Assert.Empty(moves.Undo().Moved);
        Assert.Equal("another", File.ReadAllText(at));
    }

    [Fact]
    public void Without_a_journal_nothing_moves()
    {
        Put(Downloads, "a.txt");
        File.WriteAllText(Journal, "a file where the folder should be");
        Assert.ThrowsAny<IOException>(() => new TidyMoves(Journal).Move(Listed("a.txt"), Kept));
        Assert.True(File.Exists(Path.Combine(Downloads, "a.txt")));
    }

    [Fact]
    public void Only_the_last_moves_are_remembered()
    {
        var moves = new TidyMoves(Journal);
        for (int i = 0; i < 12; i++) { Put(Downloads, i + ".txt"); moves.Move(Listed(i + ".txt"), Kept); }
        Assert.Equal(10, Directory.GetFiles(Journal).Length);
        Assert.Equal("11.txt", Path.GetFileName(moves.Undo().Moved.Single().To));
    }

    [Fact]
    public void Only_a_real_folder_on_the_same_drive_will_do()
    {
        Assert.Equal(TidyTrouble.None, TidyMoves.Check(Downloads, Kept));
        Assert.Equal(TidyTrouble.NoFolder, TidyMoves.Check(Downloads, Path.Combine(_root, "gone")));
        Assert.Equal(TidyTrouble.NoFolder, TidyMoves.Check(Downloads, ""));
        Assert.Equal(TidyTrouble.SameFolder, TidyMoves.Check(Downloads, Downloads.ToUpperInvariant() + "\\"));
    }

    [Fact]
    public void A_folder_is_not_moved_into_itself()
    {
        Put(Downloads, @"a\x.txt");
        string inside = Directory.CreateDirectory(Path.Combine(Downloads, @"a\sub")).FullName;
        Assert.Single(new TidyMoves(Journal).Move(Listed("a"), inside).Failed);
        Assert.True(File.Exists(Path.Combine(Downloads, @"a\x.txt")));
    }
}
