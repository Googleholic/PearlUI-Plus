using System.IO;
using System.Security.Cryptography;

namespace PearUI.WindowControls;

/// <summary>
/// The copy of PearHook64.dll that other apps load. Whatever lies in the folder already is compared with the file that came with PearUI before it
/// is used, and a new copy only gets its name once it is complete. Plain C# so the tests can link it.
/// </summary>
internal static class HookCopy
{
    /// <summary>The path of a copy that holds exactly <paramref name="shipped"/>.</summary>
    public static string Prepare(byte[] shipped, string folder)
    {
        string name = "PearHook64-" + Convert.ToHexString(SHA256.HashData(shipped))[..12].ToLowerInvariant();
        Directory.CreateDirectory(folder);
        string usual = Path.Combine(folder, name + ".dll");
        if (Holds(usual, shipped)) return usual;

        string temp = Path.Combine(folder, name + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(shipped);
                file.Flush(flushToDisk: true);
            }
            try { File.Move(temp, usual, overwrite: true); return usual; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Another copy of PearUI was quicker, or an app still has a damaged one loaded: that one can't be replaced, so go round it.
                if (Holds(usual, shipped)) return usual;
                string other = Path.Combine(folder, name + "-" + Guid.NewGuid().ToString("N")[..8] + ".dll");
                File.Move(temp, other);
                return other;
            }
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    private static bool Holds(string path, byte[] wanted)
    {
        try { return new FileInfo(path) is { Exists: true } f && f.Length == wanted.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(wanted); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
