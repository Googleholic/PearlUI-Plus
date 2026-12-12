using System.IO;
using System.Text;

namespace PearUI.Core;

public enum SafeFileState { Missing, Read, FromBackup, Damaged, Locked }

/// <summary>
/// Saves a small text file so that a crash or power cut never leaves it half written: the new text goes to a temporary file that then takes
/// the old one's place, and the old one is kept next to it as ".bak". Reading falls back to that copy. Plain C# so the tests can link it.
/// </summary>
public static class SafeFile
{
    private static readonly object Gate = new();

    public static string BackupOf(string path) => path + ".bak";
    public static string DamagedCopyOf(string path) => path + ".damaged";
    private static string TempOf(string path) => path + ".tmp";

    public static void Write(string path, string text)
    {
        lock (Gate)
        {
            string temp = TempOf(path);
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(new UTF8Encoding(false).GetBytes(text));
                file.Flush(flushToDisk: true);   // on the disk before it replaces anything
            }
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, BackupOf(path), ignoreMetadataErrors: true);
                    else File.Move(temp, path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 3) { Thread.Sleep(20); }   // a virus scanner or backup program has it open for a moment
            }
        }
    }

    /// <summary>
    /// Reads the file through <paramref name="parse"/> (null or an exception means it can't be used), or else its backup. A damaged file is
    /// copied aside. After <see cref="SafeFileState.Locked"/> the file must not be written: it may be perfectly good.
    /// </summary>
    public static T Read<T>(string path, Func<string, T> parse, out SafeFileState state) where T : class
    {
        bool there = File.Exists(path), locked = false;
        // A missing file is a first start or a reset on purpose, unless a save was cut short between its two steps.
        if (!there && !File.Exists(TempOf(path))) { state = SafeFileState.Missing; return null; }
        for (int attempt = 0; there && attempt < 4; attempt++)
        {
            try
            {
                string text = File.ReadAllText(path);
                locked = false;
                var value = parse(text);
                if (value != null) { state = SafeFileState.Read; return value; }
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { locked = true; Thread.Sleep(50); }
            catch { break; }
        }
        if (there && !locked) try { File.Copy(path, DamagedCopyOf(path), overwrite: true); } catch { }

        try
        {
            if (File.Exists(BackupOf(path)) && parse(File.ReadAllText(BackupOf(path))) is { } saved)
            {
                // While the file is only locked it stays as it is: the copy is used for now and the next start reads the real one.
                state = locked ? SafeFileState.Locked : SafeFileState.FromBackup;
                if (!locked) File.Copy(BackupOf(path), path, overwrite: true);   // at once, or the next save would keep the damaged one as the backup
                return saved;
            }
        }
        catch { }
        state = locked ? SafeFileState.Locked : there ? SafeFileState.Damaged : SafeFileState.Missing;
        return null;
    }
}
