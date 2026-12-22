using System.Windows.Threading;

namespace PearUI.Finder;

/// <summary>When a folder that changes is read again.</summary>
internal static class ReadAgain
{
    private const int MostWait = 3000;

    /// <summary>
    /// Starts the timer over at each change, so a folder is read once things are quiet, but not for ever: a file that is being written all
    /// the time shows how far it is every few seconds.
    /// </summary>
    public static void Soon(DispatcherTimer timer)
    {
        long now = Environment.TickCount64;
        if (!timer.IsEnabled) timer.Tag = now;
        else if (timer.Tag is long since && now - since > MostWait) return;
        timer.Stop();
        timer.Start();
    }
}
