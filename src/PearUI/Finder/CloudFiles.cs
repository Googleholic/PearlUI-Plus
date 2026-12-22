using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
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

    // ---------------------------------------------------------------- what may be looked through without being asked to
    /// <summary>A drive of this PC itself: not on the network, not a cloud service's own letter, whatever kind of drive that says it is.</summary>
    internal static bool IsLocal(DriveType type, string format, string label) =>
        type is DriveType.Fixed or DriveType.Removable && format is "NTFS" or "ReFS" or "exFAT" or "FAT32" or "FAT" && !IsGoogle(format, label);

    /// <summary>The root of the drive a folder is really on (a link may lead to another one), or null when that is not a drive of this PC or can't be told. Asks the disk.</summary>
    public static string LocalDrive(string folder)
    {
        try
        {
            if (folder.StartsWith(@"\\")) return null;
            string root = Path.GetPathRoot(Real(folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return null;
            var d = new DriveInfo(root);
            return d.IsReady && IsLocal(d.DriveType, d.DriveFormat, d.VolumeLabel) ? d.Name : null;
        }
        catch { return null; }
    }

    /// <summary>Where a folder is once every link on the way is followed.</summary>
    private static string Real(string folder)
    {
        using var h = CreateFileW(Long(folder), 0, 7 /* others may use it */, IntPtr.Zero, 3 /* open what is there */, 0x02000000 /* folders too */, IntPtr.Zero);
        if (h.IsInvalid) return folder;
        var text = new char[33000];
        int n = (int)GetFinalPathNameByHandleW(h, text, (uint)text.Length, 0);
        if (n == 0 || n >= text.Length) return folder;
        string real = new(text, 0, n);
        return real.StartsWith(@"\\?\UNC\") ? @"\\" + real[8..] : real.StartsWith(@"\\?\") ? real[4..] : real;
    }

    /// <summary>A junction, a link or a drive mounted in a folder: what is in it is somewhere else. A cloud service marks its own folders the same way, and those are not links.</summary>
    public static bool IsLink(string folder, FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0 && !IsCloudTag(TagOf(folder));

    /// <summary>Looking into this folder fetches the list of what is in it.</summary>
    public static bool IsFarFolder(FileAttributes attributes) => (attributes & (FileAttributes)0x40000) != 0;

    /// <summary>A folder that a cloud service looks after, although it is on a drive of this PC. Asks the disk.</summary>
    public static bool InCloud(string folder)
    {
        for (string at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            var attributes = File.GetAttributes(at);
            if (IsPlaceholder(attributes) || (attributes & FileAttributes.ReparsePoint) != 0 && IsCloudTag(TagOf(at))) return true;
        }
        return false;
    }

    public static bool IsPlaceholder(FileAttributes attributes) => (attributes & Recall) != 0;

    /// <summary>IO_REPARSE_TAG_CLOUD and its fifteen variants.</summary>
    internal static bool IsCloudTag(uint tag) => (tag & 0xFFFF0FFF) == 0x9000001A;

    /// <summary>What kind of mark a folder has, from the listing it is in: the folder itself is not opened. 0 when it can't be told.</summary>
    private static uint TagOf(string folder)
    {
        IntPtr h = FindFirstFileW(Long(folder.TrimEnd('\\')), out var data);
        if (h == new IntPtr(-1)) return 0;
        FindClose(h);
        return data.Tag;
    }

    /// <summary>The form of a path that may be longer than 260 characters.</summary>
    internal static string Long(string path) => path.StartsWith(@"\\") ? path : @"\\?\" + path;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes, Created1, Created2, Accessed1, Accessed2, Written1, Written2, SizeHigh, SizeLow, Tag, Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindFirstFileW(string name, out FindData data);
    [DllImport("kernel32.dll")] private static extern bool FindClose(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
