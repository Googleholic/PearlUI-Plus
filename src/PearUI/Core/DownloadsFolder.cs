using System.IO;
using System.Runtime.InteropServices;

namespace PearUI.Core;

/// <summary>Where Downloads really is: Windows lets people move it to another drive, also while PearUI runs.</summary>
internal static class DownloadsFolder
{
    private static readonly string Usual = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private static string _path;
    private static long _asked;

    public static string Path
    {
        get
        {
            if (_path == null || Environment.TickCount64 - _asked > 10_000)
            {
                _path = Ask() ?? Usual;
                _asked = Environment.TickCount64;
            }
            return _path;
        }
    }

    private static string Ask()
    {
        // 0x4000: the answer without looking whether the folder is there, which could wait for a sleeping drive.
        if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0x4000, IntPtr.Zero, out IntPtr p) != 0) return null;
        try { return Marshal.PtrToStringUni(p) is { Length: > 0 } path ? path : null; } finally { Marshal.FreeCoTaskMem(p); }
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
