using System.IO;
using System.Windows;

namespace PearUI.Core;

/// <summary>
/// Is this path a folder, a file, or nothing? A drive that sleeps or is offline can take a minute to say, and the bar, the Dock and every
/// other window would stand still that long. So it is asked in the background, the way Finder does it.
/// </summary>
internal static class DriveAnswer
{
    public enum Kind { Missing, File, Folder }

    private const int AtOnce = 150;      // ms: nearly every drive has answered by then, and all goes on as if it was asked directly
    private const int GiveUp = 30_000;   // ms: longer than a sleeping disk needs to wake

    /// <summary>Runs <paramref name="then"/> on this thread: right away when the drive answers at once, otherwise when it does.</summary>
    public static async void For(string path, Action<Kind> then)
    {
        try
        {
            var answer = Finder.Disk.Ask(path, () => Directory.Exists(path) ? Kind.Folder : File.Exists(path) ? Kind.File : Kind.Missing);
            if (!answer.Wait(AtOnce) && await Task.WhenAny(answer, Task.Delay(GiveUp)) != answer)
            {
                MessageBox.Show(Loc.F("Couldn't open \"{0}\".\n\n{1}", path, Loc.F("{0} isn't answering", Path.GetPathRoot(path)?.TrimEnd('\\'))), "PearUI", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            then(answer.Result);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
