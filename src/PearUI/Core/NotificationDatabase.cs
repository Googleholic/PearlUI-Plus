using System.IO;

namespace PearUI.Core;

/// <summary>
/// Says when Windows wrote to its notification database (toasts and badges), so nobody has to read the database to find out.
///
/// A FileSystemWatcher is not enough: Windows keeps the file open, and then only the first of several writes to the log is announced (tried
/// with a database of our own: 1 of 6). Asking for the time of the last write does show each one, and takes about 0.3 ms, off the UI thread.
/// </summary>
internal static class NotificationDatabase
{
    public static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications\wpndatabase.db");

    private static readonly object Gate = new();
    private static readonly StampWatch Watch = new(File, File + "-wal");
    private static Action _written;
    private static Timer _timer;
    private static int _looking;

    /// <summary>Something was written. Not on the UI thread. Looks only while somebody listens.</summary>
    public static event Action Written
    {
        add
        {
            lock (Gate)
            {
                _written += value;
                _timer ??= new Timer(_ => Look(), null, 1000, 1000);
            }
        }
        remove
        {
            lock (Gate)
            {
                _written -= value;
                if (_written != null) return;
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    private static void Look()
    {
        if (Interlocked.Exchange(ref _looking, 1) == 1) return;
        try { if (Watch.Changed()) _written?.Invoke(); }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        finally { Volatile.Write(ref _looking, 0); }
    }
}

/// <summary>Whether any of some files was written since the last time it was asked. A file that is not there counts as never written.</summary>
internal sealed class StampWatch(params string[] files)
{
    private readonly long[] _last = files.Select(Stamp).ToArray();

    private static long Stamp(string file)
    {
        try { return System.IO.File.GetLastWriteTimeUtc(file).Ticks; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public bool Changed()
    {
        bool changed = false;
        for (int i = 0; i < files.Length; i++)
        {
            long now = Stamp(files[i]);
            if (now == _last[i]) continue;
            _last[i] = now;
            changed = true;
        }
        return changed;
    }
}
