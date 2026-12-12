using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;

namespace PearUI.Finder;

/// <summary>
/// Files whose contents are somewhere else. Reading one, even for a thumbnail, downloads it, so Finder shows only what the folder itself says
/// about them: name, size and dates.
/// </summary>
internal static class CloudFiles
{
    // What OneDrive and others put on a file that is only a placeholder: opening or reading it fetches it.
    private const FileAttributes Recall = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private static readonly ConcurrentDictionary<string, (bool Cloud, long At)> Drives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>May ask the disk: not for the UI thread.</summary>
    public static bool Is(string path)
    {
        if (OnCloudDrive(path)) return true;
        try { return (File.GetAttributes(path) & Recall) != 0; } catch { return true; }   // can't tell: leave it alone
    }

    /// <summary>
    /// Google Drive's own drive letter. It does not mark the files it would have to download, so everything on it counts as being in the cloud.
    /// </summary>
    public static bool OnCloudDrive(string path)
    {
        string root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return false;
        long now = Environment.TickCount64;
        if (Drives.TryGetValue(root, out var known) && now - known.At < 60_000) return known.Cloud;   // letters are handed out again
        bool cloud = false;
        try
        {
            var d = new DriveInfo(root);
            cloud = d.IsReady && IsGoogle(d.DriveFormat, d.VolumeLabel);
        }
        catch { }
        Drives[root] = (cloud, now);
        return cloud;
    }

    /// <summary>The label is "name@example.com - Google Drive", cut to 32 characters, or just "Google Drive".</summary>
    internal static bool IsGoogle(string format, string label) =>
        format == "FAT32" && (label.Contains("Google Drive", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(label, @"^[^\s@]+@[^\s@]+"));
}
