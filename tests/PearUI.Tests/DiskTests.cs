using PearUI.Finder;
using Xunit;

// Disk.cs has two texts for people. The real Loc needs WPF and the settings.
namespace PearUI.Core
{
    internal static class Loc
    {
        public static string T(string text) => text;
        public static string F(string pattern, params object[] args) => string.Format(pattern, args);
    }
}

namespace PearUI.Tests
{
    /// <summary>How Finder asks a drive: never more than a few questions at a time, none held up by another drive, late answers still count.</summary>
    [Collection("Disk")]   // SetApart is for the whole program
    public class DiskTests
    {
        private static string Drive() => @"\\test\" + Guid.NewGuid().ToString("N") + "\\";   // a place of its own for each test; nothing asks it

        [Fact]
        public async Task A_drive_that_hangs_gets_four_questions_and_holds_up_no_other()
        {
            using var hang = new ManualResetEventSlim();
            int running = 0;
            string slow = Drive();
            var stuck = Enumerable.Range(0, 10).Select(i => Disk.Ask(slow, () => { Interlocked.Increment(ref running); hang.Wait(); return i; })).ToArray();
            try
            {
                Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref running) == 4, 5000));
                Assert.Equal(7, await Disk.Ask(Drive(), () => 7).WaitAsync(TimeSpan.FromSeconds(5)));
                await Task.Delay(100);
                Assert.Equal(4, Volatile.Read(ref running));
                Assert.False(await Disk.Within(stuck[9], 50));
            }
            finally { hang.Set(); }
            Assert.Equal(Enumerable.Range(0, 10), await Task.WhenAll(stuck).WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task What_is_no_longer_wanted_is_not_asked()
        {
            using var hang = new ManualResetEventSlim();
            string slow = Drive();
            var first = Enumerable.Range(0, 4).Select(_ => Disk.Ask(slow, () => { hang.Wait(); return 1; })).ToArray();
            bool wanted = true, asked = false;
            var late = Disk.Ask(slow, () => { asked = true; return "answer"; }, () => wanted);
            wanted = false;
            hang.Set();
            await Task.WhenAll(first);
            Assert.Null(await late);
            Assert.False(asked);
        }

        [Fact]
        public async Task A_question_that_fails_makes_room_again()
        {
            string drive = Drive();
            for (int i = 0; i < 10; i++) await Assert.ThrowsAsync<IOException>(() => Disk.Ask<int>(drive, () => throw new IOException()));
            Assert.Equal(1, await Disk.Ask(drive, () => 1).WaitAsync(TimeSpan.FromSeconds(5)));
        }

        [Fact]
        public void Cloud_folders_count_as_drives_of_their_own()
        {
            try
            {
                Disk.SetApart(new[] { @"D:\Cloud", @"D:\Cloud\Team\" });
                Assert.Equal(@"D:\", Disk.PlaceOf(@"D:\Other\a.txt"));
                Assert.Equal(@"D:\", Disk.PlaceOf(@"D:\Cloudy\a.txt"));
                Assert.Equal(@"D:\Cloud", Disk.PlaceOf(@"d:\cloud\a.txt"));
                Assert.Equal(@"D:\Cloud\Team", Disk.PlaceOf(@"D:\Cloud\Team\a.txt"));
                Assert.Equal("Team", Disk.NameOf(@"D:\Cloud\Team"));
                Assert.Equal("H:", Disk.NameOf(@"H:\"));
                Assert.Equal("Waiting for H:…", Disk.Waiting(@"H:\", late: false));
                Assert.Equal("H: isn't answering", Disk.Waiting(@"H:\", late: true));
            }
            finally { Disk.SetApart(Array.Empty<string>()); }
        }

        [Fact]
        public void Pictures_from_one_drive_do_not_wait_for_another()
        {
            using var hang = new ManualResetEventSlim();
            using var done = new ManualResetEventSlim();
            var threads = new DriveThreads("test", 1);
            string slow = Drive();
            threads.Run(slow, () => hang.Wait());
            threads.Run(slow, () => throw new InvalidOperationException());   // one that fails does not end its thread
            threads.Run(Drive(), () => done.Set());
            Assert.True(done.Wait(5000));
            using var after = new ManualResetEventSlim();
            threads.Run(slow, () => after.Set());
            Assert.False(after.Wait(50));
            hang.Set();
            Assert.True(after.Wait(5000));
        }
    }

    [Collection("Disk")]
    public sealed class FolderWatchTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("pearui-watch").FullName;
        private int _told;

        public void Dispose() { for (int i = 0; i < 20; i++) try { Directory.Delete(_dir, true); return; } catch { Thread.Sleep(50); } }

        private bool Told() => SpinWait.SpinUntil(() => Volatile.Read(ref _told) > 0, 5000);

        /// <summary>Watching starts in the background: changes something until it is heard.</summary>
        private void WaitUntilReady() =>
            Assert.True(SpinWait.SpinUntil(() => { File.WriteAllText(Path.Combine(_dir, "ready"), Guid.NewGuid().ToString()); Thread.Sleep(20); return Volatile.Read(ref _told) > 0; }, 10_000));

        [Fact]
        public void Tells_about_new_renamed_and_deleted_files()
        {
            using var watch = new FolderWatch(_dir, () => Interlocked.Increment(ref _told));
            WaitUntilReady();
            foreach (Action change in new Action[]
            {
                () => File.WriteAllText(Path.Combine(_dir, "a"), "1"),
                () => File.Move(Path.Combine(_dir, "a"), Path.Combine(_dir, "b")),
                () => File.Delete(Path.Combine(_dir, "b")),
                () => Directory.CreateDirectory(Path.Combine(_dir, "c")),
            })
            {
                Thread.Sleep(150);   // what the last one still had to say
                Volatile.Write(ref _told, 0);
                change();
                Assert.True(Told());
            }
        }

        [Fact]
        public void Tells_what_changed_between_reading_and_watching()
        {
            // The four places for this folder are taken, so watching can't start yet.
            using var hold = new ManualResetEventSlim();
            try
            {
                Disk.SetApart(new[] { _dir });
                for (int i = 0; i < 4; i++) _ = Disk.Ask(_dir, () => { hold.Wait(); return 0; });
                using var watch = new FolderWatch(_dir, () => Interlocked.Increment(ref _told));
                Directory.SetLastWriteTimeUtc(_dir, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                watch.Reading();
                File.WriteAllText(Path.Combine(_dir, "in between"), "");
                Assert.Equal(0, _told);
                hold.Set();
                Assert.True(Told());
            }
            finally { hold.Set(); Disk.SetApart(Array.Empty<string>()); }
        }

        [Fact]
        public void Says_nothing_once_closed()
        {
            var watch = new FolderWatch(_dir, () => Interlocked.Increment(ref _told));
            WaitUntilReady();
            watch.Dispose();
            watch.Dispose();
            Thread.Sleep(100);
            Volatile.Write(ref _told, 0);
            File.WriteAllText(Path.Combine(_dir, "after"), "");
            Thread.Sleep(200);
            Assert.Equal(0, _told);
        }

        [Fact]
        public void A_folder_that_is_not_there_is_no_problem()
        {
            using var watch = new FolderWatch(Path.Combine(_dir, "gone"), () => Interlocked.Increment(ref _told));
            Thread.Sleep(100);
            watch.Reading();
            Assert.Equal(0, _told);
        }
    }
}
