using System.IO;
using System.IO.Compression;

namespace PearUI.Shell.Look;

/// <summary>What is in a zip file. Only its list is read, nothing is unpacked. Plain C# so the tests can link it.</summary>
internal sealed record ZipList(List<(string Name, long Bytes)> Files, int Count, long Bytes)
{
    public const int Most = 300;

    public static ZipList Read(Stream file)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var files = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
        return new(files.OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase).Take(Most).Select(e => (e.FullName.Replace('\\', '/'), e.Length)).ToList(), files.Count, files.Sum(e => e.Length));
    }
}
