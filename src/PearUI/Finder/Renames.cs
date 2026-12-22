using System.IO;
using System.Windows;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>Finder's renaming of several files: one run at a time, the tags follow, and what a crash cut off is put right. For the UI thread.</summary>
internal static class Renames
{
    private sealed record Job(Task<RenameJournal> Work) { public bool Settled; }

    private static string Folder => Path.Combine(SettingsStore.Folder, "renaming");
    private static Job _job;
    private static int _repairing;

    public static async Task RunAsync(List<(string From, string To)> names)
    {
        if (_job != null) throw new InvalidOperationException(Loc.T("Other files are still being renamed."));
        string folder = Folder;
        var job = _job = new Job(Task.Run(() => RenameJournal.Run(folder, names)));
        try
        {
            await job.Work;
            Settle(job);
        }
        catch (RenameFailedException) { Repair(); throw; }   // a file that was in use may be free in a moment
        finally { _job = null; }
    }

    private static void Settle(Job job)
    {
        if (job.Settled) return;
        job.Settled = true;
        Follow(job.Work.Result);
    }

    private static void Follow(RenameJournal journal)
    {
        if (MoveTags(journal.Names)) FinderTags.Save();
        journal.Close();
    }

    /// <summary>The tags go along. True when there were any.</summary>
    public static bool MoveTags(List<(string From, string To)> names)
    {
        bool tags = false;
        // Through a name of its own first, so files that swapped names do not end up with each other's tags.
        for (int i = 0; i < names.Count; i++) tags |= FinderTags.Book.Move(names[i].From, "::renaming\\" + i);
        for (int i = 0; i < names.Count; i++) FinderTags.Book.Move("::renaming\\" + i, names[i].To);
        return tags;
    }

    /// <summary>At start-up, in the background: takes back what was cut off. Cloud drives come late at sign-in, so it tries again until all is done: soon at first, then once an hour.</summary>
    public static async void Repair()
    {
        if (Interlocked.Exchange(ref _repairing, 1) == 1) return;
        string folder = Folder;
        try
        {
            for (int wait = 10; ; wait = wait < 160 ? wait * 2 : 3600)
            {
                var (finished, waiting) = await Task.Run(() => RenameJournal.Repair(folder));
                foreach (var journal in finished) Follow(journal);
                if (waiting == 0) return;
                await Task.Delay(TimeSpan.FromSeconds(wait));
            }
        }
        catch { }   // the journals are still there for the next start
        finally { _repairing = 0; }
    }

    /// <summary>When PearUI quits: a moment for a run to end. One that takes longer is taken back at the next start.</summary>
    public static void Stop()
    {
        if (_job is not { } job || !job.Work.Wait(3000)) return;
        if (Application.Current?.Dispatcher.CheckAccess() == true) Settle(job);
    }

    /// <summary>Why it went wrong, and which files do not have their old name.</summary>
    public static string Explain(Exception ex)
    {
        if (ex is not RenameFailedException { Left: var left }) return ex.Message;
        var lines = left.Take(12).Select(f => $"{Path.GetFileName(f.Was)}  →  {f.Now}").ToList();
        if (left.Count > lines.Count) lines.Add(Loc.F("and {0} more", left.Count - lines.Count));
        string text = ex.Message + "\n\n" + Loc.T("These files could not get their old names back. This is where they are now:") + "\n\n" + string.Join("\n", lines);
        return left.Any(f => Path.GetFileName(f.Now).StartsWith(".renaming-"))
            ? text + "\n\n" + Loc.T("PearUI keeps trying to give those that start with “.renaming-” their names back.") : text;
    }
}
