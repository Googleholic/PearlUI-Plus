using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;
using PearUI.Finder;
using PearUI.Native;
using PearUI.Shell.Look;
using Forms = System.Windows.Forms;

namespace PearUI.Shell;

/// <summary>What the drive is asked. Never on the UI thread.</summary>
internal sealed partial class QuickLookWindow
{
    // ---------- what the drive is asked (never on the UI thread) ----------
    private sealed record Entry(string Path, string Name, bool IsDir, long Bytes);

    /// <summary>All there is to read of a file or folder, apart from pictures.</summary>
    private sealed record Contents(bool IsDir, string Info)
    {
        public List<Entry> Entries { get; init; }                    // of a folder; null when it can't be read
        public string Text { get; init; }                            // null when it isn't text
        public (int W, int H, double DpiX, double DpiY)? Picture { get; init; }
        public LookDoc Document { get; init; }                       // Markdown and Office files
        public ZipList Zip { get; init; }
        public LutPicture Lut { get; init; }
        /// <summary>It would have to be downloaded to be shown.</summary>
        public bool InCloud { get; init; }
    }

    /// <param name="download">The user said that a file in the cloud may be fetched.</param>
    private static Contents Look(string path, bool download = false)
    {
        bool dir = Directory.Exists(path);
        var look = new Contents(dir, Describe(path, dir));
        string ext = Path.GetExtension(path);
        try
        {
            if (dir) return look with { Entries = ReadFolder(path) };
            if (ImageExts.Contains(ext)) return look with { Picture = ReadSize(path) };
            if (IsDocument(ext)) return !download && CloudFiles.Is(path) ? look with { InCloud = true } : ReadDocument(path, ext, look);
            if (TextExts.Contains(ext) || ext.Length == 0)
            {
                string text = ReadText(path);
                return look with { Text = text, Document = text != null && ext.ToLowerInvariant() is ".md" or ".markdown" ? AsMarkdown(text) : null };
            }
        }
        catch { }   // the thumbnail is shown instead
        return look;
    }

    private static string Describe(string path, bool isDir)
    {
        try
        {
            if (isDir)
            {
                int items = Directory.EnumerateFileSystemEntries(path).Take(10_000).Count();
                return items == 1 ? Loc.T("Folder · 1 item") : Loc.F("Folder · {0} items", items);
            }
            var fi = new FileInfo(path);
            string kind = fi.Extension.Length > 1 ? fi.Extension[1..].ToUpperInvariant() + " file" : "File";
            return $"{kind} · {Size(fi.Length)} · modified {fi.LastWriteTime:d MMM yyyy, HH:mm}";
        }
        catch { return ""; }
    }

    private static List<Entry> ReadFolder(string path) => new DirectoryInfo(path).EnumerateFileSystemInfos()
        .Where(f => !f.Attributes.HasFlag(FileAttributes.Hidden) && !f.Attributes.HasFlag(FileAttributes.System))
        .OrderByDescending(f => f is DirectoryInfo).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
        .Take(500).Select(f => new Entry(f.FullName, f.Name, f is DirectoryInfo, f is FileInfo file ? file.Length : 0)).ToList();

    private static string ReadText(string path)
    {
        byte[] buffer = new byte[200 * 1024];
        int read;
        using (var fs = OpenShared(path))
            read = fs.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (Array.IndexOf(buffer, (byte)0, 0, Math.Min(read, 4096)) >= 0) return null; // binary
        using var reader = new StreamReader(new MemoryStream(buffer, 0, read), Encoding.UTF8, true);
        string text = reader.ReadToEnd();
        return read == buffer.Length ? text + "\n\n… (preview shows the first 200 KB)" : text;
    }

    private static (int, int, double, double)? ReadSize(string path) => OnPictureThread(path, () =>
    {
        using var fs = OpenShared(path);
        var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];   // only the start of the file is read
        return (frame.PixelWidth, frame.PixelHeight, frame.DpiX, frame.DpiY);
    }, CancellationToken.None).GetAwaiter().GetResult();

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static string Size(long bytes)
    {
        string[] units = { "bytes", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} bytes" : $"{v:0.#} {units[u]}";
    }
}
