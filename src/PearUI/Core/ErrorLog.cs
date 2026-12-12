using System.IO;
using System.Runtime.CompilerServices;

namespace PearUI.Core;

/// <summary>
/// error.log in PearUI's folder. <see cref="Note"/> is for failures PearUI carries on from: each place in the code reports a kind of error once
/// per run, so something that fails every second does not fill the file.
/// </summary>
public static class ErrorLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly HashSet<string> Seen = new();
    private static readonly object Gate = new();

    public static void Note(Exception ex, [CallerFilePath] string file = "", [CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
        if (ex is null or OperationCanceledException) return;
        string place = $"{Path.GetFileName(file)}:{line} {member}";
        lock (Gate) if (!Seen.Add(place + ex.GetType().Name)) return;
        Write($"carried on after an error in {place} (reported once per run): {ex}");
    }

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(SettingsStore.Folder);
                string log = Path.Combine(SettingsStore.Folder, "error.log");
                if (new FileInfo(log) is { Exists: true, Length: > MaxBytes }) File.Move(log, Path.Combine(SettingsStore.Folder, "error.old.log"), overwrite: true);
                File.AppendAllText(log, $"[{DateTime.Now:O}] {text}{Environment.NewLine}{Environment.NewLine}");
            }
            catch { }   // nowhere left to say it
        }
    }
}
