using System.IO;

namespace PearUI.Core;

/// <summary>Writes a small binary file so that PearUI ending halfway leaves the old one, never half of the new one. (<see cref="SafeFile"/> is the text version, with a backup.)</summary>
public static class AtomicFile
{
    public static void Write(string path, byte[] data)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
