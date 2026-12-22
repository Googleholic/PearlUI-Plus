using System.Windows.Threading;

namespace PearUI.Actions;

/// <summary>
/// Work with pictures away from the UI thread. WPF gives every thread that makes one of its objects a dispatcher with a hidden window, and
/// keeps parts of both after the thread has ended, unless it is told that the thread is done.
/// </summary>
internal static class WpfThread
{
    /// <summary>The last thing a thread of our own does: lets go of the dispatcher WPF gave it, if it did.</summary>
    public static void Over()
    {
        try { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        catch (Exception quiet) { Core.ErrorLog.Note(quiet); }
    }

    /// <summary>Does it on a thread of its own (STA, which the clipboard and drawing need). What it returns must be frozen.</summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            T result = default;
            Exception wrong = null;
            try { result = work(); }
            catch (Exception ex) { wrong = ex; }
            Over();
            if (wrong == null) done.SetResult(result); else done.SetException(wrong);
        }) { IsBackground = true, Name = "PearUI pictures" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }
}
