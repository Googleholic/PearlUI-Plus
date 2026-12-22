using System.IO;

namespace PearUI.Finder;

/// <summary>
/// The mark Windows puts on a file from the internet (its Zone.Identifier stream), which makes it warn before such a program is started.
/// What comes out of a marked archive gets the same mark, as when File Explorer unpacks it.
/// </summary>
internal static class WebMark
{
    private const string Stream = ":Zone.Identifier";
    private const int Most = 16 * 1024;   // a real one is a few lines

    /// <summary>Marks every file in the folder like the archive. Links are not followed. Never throws: an unmarked file is no reason to fail.</summary>
    public static void Copy(string archive, string folder)
    {
        try
        {
            if (Read(archive) is not { } mark) return;
            var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", all)) Put(file, mark);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { }
    }

    private static byte[] Read(string path)
    {
        try
        {
            using var s = new FileStream(path + Stream, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (s.Length is 0 or > Most) return null;
            var mark = new byte[s.Length];
            s.ReadExactly(mark);
            return mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }   // no mark, or a drive that has none
    }

    private static void Put(FileInfo file, byte[] mark)
    {
        try
        {
            var (attributes, changed) = (file.Attributes, file.LastWriteTimeUtc);
            bool locked = attributes.HasFlag(FileAttributes.ReadOnly);
            if (locked) file.Attributes = attributes & ~FileAttributes.ReadOnly;
            try
            {
                using (var s = new FileStream(file.FullName + Stream, FileMode.Create, FileAccess.Write)) s.Write(mark);
                file.LastWriteTimeUtc = changed;   // the date from the archive
            }
            finally { if (locked) file.Attributes = attributes; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }
}
