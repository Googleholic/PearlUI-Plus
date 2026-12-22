using System.IO;
using PearUI.Core;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>There was nothing to do for this file; the message says why. Not an error.</summary>
internal sealed class NothingToDo(string message) : Exception(message);

/// <summary>
/// One file action at work, away from the UI thread. Results are written under another name and only get their own once they are complete,
/// so a job that fails or is stopped leaves nothing behind and never touches an original. It shows as a live activity when it takes
/// more than a moment; otherwise a short label says what was made.
/// </summary>
internal sealed class FileJob
{
    private static readonly PartLog Parts = new(Path.Combine(SettingsStore.Folder, "unfinished-files.txt"));
    private static readonly Dictionary<FileJob, Task> Working = new();

    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly string _title, _glyph;
    private IActivity _activity;
    private string _last;
    private int _count, _index;
    private bool _over;

    public CancellationToken Token => _stop.Token;

    private FileJob(string title, string glyph) { _title = title; _glyph = glyph; }

    /// <summary>At start: takes away what was left when PearUI was ended in the middle of a job. In the background, as it may be on a slow drive.</summary>
    public static void RemoveLeftovers() => Task.Run(Parts.Sweep);

    /// <summary>PearUI is closing: stops every job and gives them a moment to tidy up. What can't be done in time is left for the next start.</summary>
    public static void StopAll()
    {
        KeyValuePair<FileJob, Task>[] all;
        lock (Working) all = Working.ToArray();
        foreach (var (job, _) in all) try { job._stop.Cancel(); } catch { }
        Task.WaitAll(all.Select(j => j.Value).ToArray(), 2000);
    }

    /// <summary>Does each file in turn. <paramref name="one"/> returns the file it made.</summary>
    public static Task Each(string title, string glyph, IReadOnlyList<string> paths, Func<string, FileJob, string> one) =>
        new FileJob(title, glyph) { _count = paths.Count }.Start(job =>
        {
            int skipped = 0;
            string why = null, wrong = null;
            int failed = 0, made = 0;
            foreach (string path in paths)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Progress(0);
                try { job._last = one(path, job); made++; }
                catch (OperationCanceledException) { throw; }
                catch (NothingToDo ex) { skipped++; why = ex.Message; }
                catch (Exception ex) { failed++; wrong ??= Path.GetFileName(path) + ": " + Explain(ex); }
                job._index++;
            }
            if (failed > 0) throw new InvalidOperationException(paths.Count == 1 ? wrong : Loc.F("{0} of {1} didn't work. {2}", failed, paths.Count, wrong));
            if (made == 0) return why;
            return made == 1 ? Loc.F("Saved “{0}”", Path.GetFileName(job._last)) : Loc.F("Saved {0} files", made);
        });

    /// <summary>Makes one file out of all of them.</summary>
    public static Task Once(string title, string glyph, Func<FileJob, string> make) =>
        new FileJob(title, glyph) { _count = 1 }.Start(job => Loc.F("Saved “{0}”", Path.GetFileName(job._last = make(job))));

    private Task Start(Func<FileJob, string> work)
    {
        var done = new TaskCompletionSource();
        // Its own thread, below the rest: a conversion can wait, the windows can't.
        var t = new Thread(() =>
        {
            try
            {
                string message = work(this);
                Finish(a => Outcome.Done(a, _title, message));
            }
            catch (OperationCanceledException) { Finish(a => a?.Done(Loc.T("Stopped"))); }
            catch (Exception ex) { Finish(a => Outcome.Failed(a, _title, _glyph, Explain(ex))); }
            finally
            {
                WpfThread.Over();   // the photo actions make WPF pictures on this thread
                lock (Working) Working.Remove(this);
                done.TrySetResult();
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "PearUI file action" };
        lock (Working) Working[this] = done.Task;
        t.Start();
        Task.Delay(500).ContinueWith(_ => ShowActivity());
        return done.Task;
    }

    private void ShowActivity()
    {
        lock (_gate)
        {
            if (_over) return;
            _activity = Activities.Start(_title, _glyph, canCancel: true, open: () => { if (_last != null) Launch.Reveal(_last); });
            _activity.Cancelled.Register(() => { try { _stop.Cancel(); } catch { } });
        }
    }

    /// <param name="end">Gets the activity, or null when it was over before there was one.</param>
    private void Finish(Action<IActivity> end)
    {
        lock (_gate)
        {
            _over = true;
            end(_activity);
        }
    }

    /// <param name="fraction">Of the file it is on now, 0 to 1.</param>
    public void Progress(double fraction, string detail = null)
    {
        lock (_gate)
            _activity?.Report(Math.Clamp((_index + Math.Clamp(fraction, 0, 1)) / Math.Max(1, _count), 0, 1),
                _count > 1 ? Loc.F("{0} of {1}", Math.Min(_index + 1, _count), _count) : detail);
    }

    /// <summary>Has a file written beside <paramref name="original"/> and gives it its name when it is whole.</summary>
    public string Save(string original, string suffix, string extension, Action<string> write) =>
        SaveAs(() => FreeName.Beside(original, suffix, extension), write);

    public string SaveAs(Func<string> name, Action<string> write)
    {
        string part = FreeName.Part(name());
        Parts.Add(part);
        try
        {
            write(part);
            Token.ThrowIfCancellationRequested();
            for (int tries = 0; ; tries++)
            {
                string target = name();   // asked again: something may have taken the name meanwhile
                try { File.Move(part, target, overwrite: false); Parts.Remove(part); return target; }
                catch (IOException) when (tries < 5 && File.Exists(target)) { }
            }
        }
        catch { Discard(part); throw; }
    }

    /// <summary>A virus scanner (or a program that was just stopped) can hold on to the file for a moment.</summary>
    private static void Discard(string part)
    {
        for (int i = 0; i < 20 && File.Exists(part); i++)
            try { File.Delete(part); } catch { Thread.Sleep(100); }
        if (!File.Exists(part)) Parts.Remove(part);
    }

    private static string Explain(Exception ex) => ex switch
    {
        UnauthorizedAccessException => Loc.T("PearUI isn't allowed to save in that folder."),
        NotSupportedException or FileFormatException or System.Runtime.InteropServices.COMException => Loc.T("Windows can't open this kind of picture."),
        OutOfMemoryException => Loc.T("The picture is too large."),
        _ => ex.Message,
    };
}
