using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

/// <summary>Renaming several files: cut off anywhere, no file may lose its name.</summary>
public sealed class FinderRenameJournalTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pearui-rename-").FullName;
    private readonly string _journals = Directory.CreateTempSubdirectory("pearui-journals-").FullName;
    public void Dispose() { Directory.Delete(_dir, true); Directory.Delete(_journals, true); }

    private string At(string name) => Path.Combine(_dir, name);
    private string[] Journals => Directory.GetFiles(_journals);

    /// <summary>PearUI is gone after so many steps: nothing it does reaches the disk any more.</summary>
    private sealed class Dying(int steps) : RenameDisk
    {
        public bool Died;
        private int _left = steps;
        private void Step() { if (Died || _left-- == 0) { Died = true; throw new IOException("gone"); } }
        public override void Move(string from, string to) { Step(); base.Move(from, to); }
        public override void Write(string file, string text) { Step(); base.Write(file, text); }
        public override void Delete(string file) { Step(); base.Delete(file); }
    }

    private sealed class Refusing(Func<string, string, bool> refuse) : RenameDisk
    {
        public override void Move(string from, string to) { if (refuse(from, to)) throw new IOException("in use"); base.Move(from, to); }
    }

    public static TheoryData<string, string[], string[]> Cases => new()
    {
        { "shifted", new[] { "1", "2", "3" }, new[] { "2", "3", "4" } },
        { "swapped", new[] { "1", "2" }, new[] { "2", "1" } },
        { "round", new[] { "1", "2", "3" }, new[] { "3", "1", "2" } },
        { "apart", new[] { "1", "2", "3" }, new[] { "a", "b", "c" } },
        { "capitals", new[] { "x", "y" }, new[] { "X", "Y" } },
        { "capitals and swapped", new[] { "x", "1", "2" }, new[] { "X", "2", "1" } },
        { "folder", new[] { "dir", "2" }, new[] { "2", "dir" } },
    };

    /// <summary>Starts afresh: every file holds its own old name.</summary>
    private List<(string, string)> Make(string[] from, string[] to)
    {
        foreach (string d in Directory.GetDirectories(_dir)) Directory.Delete(d, true);
        foreach (string f in Directory.GetFiles(_dir).Concat(Journals)) File.Delete(f);
        foreach (string n in from)
        {
            if (n == "dir") Directory.CreateDirectory(At(n));
            File.WriteAllText(n == "dir" ? At(@"dir\in") : At(n), n);
        }
        return from.Zip(to, (f, t) => (At(f), At(t))).ToList();
    }

    private string Holds(string name) => File.ReadAllText(Directory.Exists(At(name)) ? At(name + @"\in") : At(name));

    private void AssertNames(string[] names, string[] hold, string when)
    {
        var there = Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.True(names.Order(StringComparer.Ordinal).SequenceEqual(there), when + ": " + string.Join(" ", there));
        for (int i = 0; i < names.Length; i++) Assert.True(Holds(names[i]) == hold[i], $"{when}: {names[i]} holds {Holds(names[i])}");
    }

    [Theory, MemberData(nameof(Cases))]
    public void Cut_off_after_any_step_it_is_taken_back(string what, string[] from, string[] to)
    {
        for (int n = 0; ; n++)
        {
            var steps = Make(from, to);
            var disk = new Dying(n);
            try { RenameJournal.Run(_journals, steps, disk); } catch (IOException) { }
            if (!disk.Died) { Assert.True(n > from.Length); AssertNames(to, from, what); return; }

            var (finished, waiting) = RenameJournal.Repair(_journals);
            Assert.Empty(finished);
            Assert.Equal(0, waiting);
            AssertNames(from, from, $"{what}, after {n}");
            Assert.Empty(Journals);
        }
    }

    [Theory, MemberData(nameof(Cases))]
    public void The_repair_can_be_cut_off_too(string what, string[] from, string[] to)
    {
        for (int n = 1; ; n++)
            for (int m = 0; ; m++)
            {
                var steps = Make(from, to);
                var disk = new Dying(n);
                try { RenameJournal.Run(_journals, steps, disk); } catch (IOException) { }
                if (!disk.Died) return;
                var second = new Dying(m);
                RenameJournal.Repair(_journals, second);
                RenameJournal.Repair(_journals);
                AssertNames(from, from, $"{what}, after {n} and {m}");
                if (!second.Died) break;
            }
    }

    [Theory, MemberData(nameof(Cases))]
    public void Any_file_may_refuse_and_all_go_back(string what, string[] from, string[] to)
    {
        for (int n = 0; ; n++)
        {
            var steps = Make(from, to);
            int at = 0;
            bool refused = false;
            var disk = new Refusing((_, _) => at++ == n && (refused = true));
            try { RenameJournal.Run(_journals, steps, disk).Close(); }
            catch (IOException ex) { Assert.IsNotType<RenameFailedException>(ex); }
            AssertNames(refused ? from : to, from, $"{what}, {n} refused");
            Assert.Empty(Journals);
            if (!refused) return;
        }
    }

    [Fact]
    public void Nothing_is_renamed_when_it_cannot_be_written_down()
    {
        var steps = Make(new[] { "1", "2" }, new[] { "2", "1" });
        Assert.Throws<IOException>(() => RenameJournal.Run(_journals, steps, new Dying(0)));
        AssertNames(new[] { "1", "2" }, new[] { "1", "2" }, "not written");
    }

    [Fact]
    public void A_file_that_cannot_go_back_is_named_and_repaired_later()
    {
        var steps = Make(new[] { "1", "2", "3" }, new[] { "2", "3", "4" });
        // The third can't step aside, and then the first can't get its name back.
        var disk = new Refusing((from, to) => from == At("3") || to == At("1"));
        var ex = Assert.Throws<RenameFailedException>(() => RenameJournal.Run(_journals, steps, disk));
        var (was, now) = Assert.Single(ex.Left);
        Assert.Equal(At("1"), was);
        Assert.Equal("1", File.ReadAllText(now));
        Assert.Single(Journals);

        Assert.Equal(1, RenameJournal.Repair(_journals, disk).Waiting);
        Assert.Equal(0, RenameJournal.Repair(_journals).Waiting);
        AssertNames(new[] { "1", "2", "3" }, new[] { "1", "2", "3" }, "later");
        Assert.Empty(Journals);
    }

    [Fact]
    public void A_name_that_is_taken_by_now_is_not_overwritten()
    {
        var steps = Make(new[] { "1", "2" }, new[] { "2", "1" });
        Assert.ThrowsAny<IOException>(() => RenameJournal.Run(_journals, steps, new Dying(3)));   // both are aside
        File.WriteAllText(At("1"), "precious");
        Assert.Equal(0, RenameJournal.Repair(_journals).Waiting);
        AssertNames(new[] { "1", "1 2", "2" }, new[] { "precious", "1", "2" }, "taken");
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public void A_drive_that_is_not_there_is_waited_for(int steps)
    {
        var names = Make(new[] { "1", "2" }, new[] { "2", "1" });
        Assert.ThrowsAny<IOException>(() => RenameJournal.Run(_journals, names, new Dying(steps)));
        string away = _dir + "-away";
        Directory.Move(_dir, away);
        try { for (int i = 0; i < 2; i++) Assert.Equal(1, RenameJournal.Repair(_journals).Waiting); }
        finally { Directory.Move(away, _dir); }
        Assert.Equal(0, RenameJournal.Repair(_journals).Waiting);
        AssertNames(new[] { "1", "2" }, new[] { "1", "2" }, "back again");
    }

    [Fact]
    public void A_drive_that_is_still_filling_up_is_waited_for()
    {
        var names = Make(new[] { "1", "2" }, new[] { "2", "1" });
        Assert.ThrowsAny<IOException>(() => RenameJournal.Run(_journals, names, new Dying(5)));
        var there = Directory.GetFiles(_dir);
        foreach (string f in there) File.Move(f, f + ".away");
        Assert.Equal(1, RenameJournal.Repair(_journals).Waiting);
        foreach (string f in there) File.Move(f + ".away", f);
        Assert.Equal(0, RenameJournal.Repair(_journals).Waiting);
        AssertNames(new[] { "1", "2" }, new[] { "1", "2" }, "filled");
    }

    [Fact]
    public void Another_file_that_has_the_new_name_by_now_is_left_alone()
    {
        var steps = Make(new[] { "1", "2" }, new[] { "a", "b" });
        Assert.ThrowsAny<IOException>(() => RenameJournal.Run(_journals, steps, new Dying(2)));
        File.Delete(At("a"));
        File.WriteAllText(At("a"), "something else");
        RenameJournal.Repair(_journals);
        AssertNames(new[] { "2", "a" }, new[] { "2", "something else" }, "another file");
    }

    [Fact]
    public void A_folder_and_a_file_in_it_both_go_back()
    {
        Make(new[] { "dir" }, new[] { "dir" });
        var steps = new List<(string, string)> { (At("dir"), At("new")), (At(@"dir\in"), At(@"dir\out")) };
        var ex = Assert.ThrowsAny<IOException>(() => RenameJournal.Run(_journals, steps));
        Assert.IsNotType<RenameFailedException>(ex);
        Assert.Equal("dir", File.ReadAllText(At(@"dir\in")));
        Assert.Empty(Journals);
    }

    [Fact]
    public void A_running_one_is_not_repaired_and_a_finished_one_is_handed_over()
    {
        var steps = Make(new[] { "1", "2" }, new[] { "2", "1" });
        var run = RenameJournal.Run(_journals, steps);
        Assert.Empty(RenameJournal.Repair(_journals).Finished);   // this process is still busy with the tags
        string copy = Path.Combine(_journals, "after-restart.json");
        File.Copy(Journals.Single(), copy);
        run.Close();
        var found = Assert.Single(RenameJournal.Repair(_journals).Finished);
        Assert.Equal(steps, found.Names);
        found.Close();
        Assert.Empty(Journals);
        AssertNames(new[] { "1", "2" }, new[] { "2", "1" }, "finished");
    }

    // ---------------------------------------------------------------- undo
    [Fact]
    public async Task An_undo_that_fails_can_be_done_again()
    {
        var steps = Make(new[] { "1", "2" }, new[] { "2", "3" });
        RenameJournal.Run(_journals, steps).Close();
        var history = new RenameHistory();
        history.Add(steps);
        Task Back(List<(string, string)> names) { RenameJournal.Run(_journals, names).Close(); return Task.CompletedTask; }
        using (new FileStream(At("3"), FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => history.UndoAsync(Back));
        Assert.Equal(1, history.Count);
        AssertNames(new[] { "2", "3" }, new[] { "1", "2" }, "locked");
        Assert.NotNull(await history.UndoAsync(Back));
        Assert.Equal(0, history.Count);
        AssertNames(new[] { "1", "2" }, new[] { "1", "2" }, "undone");
    }

    [Fact]
    public async Task A_second_undo_while_one_is_running_does_nothing()
    {
        var history = new RenameHistory();
        history.Add(new() { ("a", "b") });
        history.Add(new() { ("c", "d") });
        var going = new TaskCompletionSource();
        int runs = 0;
        Task Slow(List<(string, string)> _) { runs++; return going.Task; }
        var first = history.UndoAsync(Slow);
        Assert.Null(await history.UndoAsync(Slow));
        history.Add(new() { ("e", "f") });   // renamed meanwhile
        going.SetResult();
        Assert.Equal(("d", "c"), Assert.Single(await first));
        Assert.Equal((1, 2), (runs, history.Count));
        Assert.Equal(("f", "e"), Assert.Single(await history.UndoAsync(_ => Task.CompletedTask)));
    }
}
