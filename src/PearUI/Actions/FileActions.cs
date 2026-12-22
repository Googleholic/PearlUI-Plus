using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows;
using PearUI.Core;

namespace PearUI.Actions;

/// <summary>Something that can be done with files: "Convert to MP4", "Resize to 2048 px", "Make a PDF".</summary>
/// <param name="Group">The submenu it goes in ("Images", "Video", "Audio", "PDF"), or null for the top level.</param>
public sealed record FileAction(string Id, string Name, string Glyph, string Group, Func<IReadOnlyList<string>, Task> Run);

/// <summary>The file actions shared by search and Finder.</summary>
public static class FileActions
{
    /// <summary>One thing that can be done, with what it is for and the words search finds it by.</summary>
    internal sealed record Kind(string Id, string Name, string Glyph, string Group, HashSet<string> Files, ActionQuery.Words Words, Func<IReadOnlyList<string>, int?, Task> Run)
    {
        /// <summary>Files it makes no sense for ("Convert to JPG" on a JPG).</summary>
        public HashSet<string> Not { get; init; } = new();
        public bool NeedsFfmpeg { get; init; }
        /// <summary>Takes a number typed after its name (a size in pixels).</summary>
        public bool TakesValue { get; init; }
        /// <summary>How many files it is for: joining needs two, trimming is for one.</summary>
        public int AtLeast { get; init; } = 1;
        public int AtMost { get; init; } = int.MaxValue;
        public bool Offered => !NeedsFfmpeg || Ffmpeg.Available;
        /// <summary>Goes by the name alone, so a file that is only in the cloud is not fetched because a menu opens.</summary>
        public bool Fits(string path) => Files == null || (Files.Contains(Ext(path)) && !Not.Contains(Ext(path)));
        public FileAction Action => new(Id, Loc.T(Name), Glyph, Group, paths => Run(paths, null));
    }

    private static HashSet<string> Set(string s) => new(s.Split(' ').Select(e => "." + e), StringComparer.OrdinalIgnoreCase);
    private static string Ext(string path) { try { return Path.GetExtension(path); } catch { return ""; } }

    private static readonly HashSet<string> Jpg = Set("jpg jpeg jfif");
    private static readonly HashSet<string> Image = Set("jpg jpeg jfif png bmp gif tif tiff webp heic heif avif jxr wdp dng arw cr2 cr3 nef raf orf rw2");
    private static readonly HashSet<string> Still = Set("jpg jpeg jfif png bmp tif tiff webp heic heif avif jxr wdp dng arw cr2 cr3 nef raf orf rw2");   // turning one picture of an animation would lose the rest
    private static readonly HashSet<string> Located = Set("jpg jpeg jfif png tif tiff webp heic heif");
    private static readonly HashSet<string> Video = Set("mp4 mov mkv avi webm m4v mts m2ts wmv mpg mpeg flv 3gp ts mxf insv lrv");
    private static readonly HashSet<string> Audio = Set("mp3 wav m4a aac flac ogg opus wma aif aiff amr");

    private const string Photo = "\uE91B", Size = "\uE9A6", Film = "\uE714", Sound = "\uE8D6", Pdf = "\uEA90";
    private const string Photos_ = "photo photos picture pictures image images img pic pics file files";
    private const string Clips = "video videos movie clip file files";

    internal static readonly IReadOnlyList<Kind> All = new Kind[]
    {
        new("img-jpg", "Convert to JPG", Photo, "Images", Image, new("Convert to JPG", "convert jpg jpeg", Photos_ + " heic raw"), (p, _) => ToFormat(p, ".jpg", "Converting to JPG")) { Not = Jpg },
        new("img-png", "Convert to PNG", Photo, "Images", Image, new("Convert to PNG", "convert png", Photos_), (p, _) => ToFormat(p, ".png", "Converting to PNG")) { Not = Set("png") },
        new("img-webp", "Convert to WebP", Photo, "Images", Image, new("Convert to WebP", "convert webp", Photos_), (p, _) => ToWebp(p)) { Not = Set("webp"), NeedsFfmpeg = true },
        new("img-2048", "Resize to 2048 px", Size, "Images", Still, new("Resize to 2048 px", "resize scale shrink", Photos_), (p, _) => Resize(p, 2048)),
        new("img-1080", "Resize to 1080 px", Size, "Images", Still, new("Resize to 1080 px", "resize scale shrink", Photos_), (p, _) => Resize(p, 1080)),
        new("img-size", "Resize…", Size, "Images", Still, new("Resize", "resize scale shrink", Photos_ + " size"), (p, side) => side is int s ? Resize(p, s) : SizePrompt.Ask(s => Resize(p, s))) { TakesValue = true },
        new("img-right", "Rotate Right", "\uE7AD", "Images", Still, new("Rotate Right", "rotate turn", Photos_ + " clockwise"), (p, _) => Rotate(p, 90)),
        new("img-left", "Rotate Left", "\uE777", "Images", Still, new("Rotate Left", "rotate turn", Photos_ + " anticlockwise counterclockwise"), (p, _) => Rotate(p, 270)),
        new("img-place", "Remove Location", "\uE819", "Images", Located, new("Remove Location", "remove strip location gps", Photos_ + " data place metadata"), (p, _) => RemoveLocation(p)),

        new("pdf", "Make a PDF", Pdf, "PDF", Image, new("Make a PDF", "make create combine convert pdf", Photos_ + " one scan scans"), (p, _) => MakePdf(p)),

        new("vid-mp4", "Convert to MP4", Film, "Video", Video, new("Convert to MP4", "convert mp4 h264", Clips), (p, _) => Media(p, MediaJob.Mp4, "Converting to MP4", "H264")) { NeedsFfmpeg = true },
        new("vid-small", "Make a Smaller MP4", Film, "Video", Video, new("Make a Smaller MP4", "make compress shrink smaller reduce", Clips + " mp4 size"), (p, _) => Media(p, MediaJob.SmallMp4, "Making a smaller MP4", "small")) { NeedsFfmpeg = true },
        new("vid-mp3", "Extract Audio as MP3", Sound, "Video", Video, new("Extract Audio as MP3", "extract convert mp3 audio", Clips + " sound music"), (p, _) => Media(p, MediaJob.Mp3, "Extracting audio", null)) { NeedsFfmpeg = true },
        new("vid-wav", "Extract Audio as WAV", Sound, "Video", Video, new("Extract Audio as WAV", "extract convert wav audio", Clips + " sound music"), (p, _) => Media(p, MediaJob.Wav, "Extracting audio", null)) { NeedsFfmpeg = true },
        new("vid-gif", "Make a GIF", "\uF4A9", "Video", Video, new("Make a GIF", "make convert gif", Clips), (p, _) => Media(p, MediaJob.Gif, "Making a GIF", null)) { NeedsFfmpeg = true },
        new("vid-reel", "Crop to 9:16", "\uE7A8", "Video", Video, new("Crop to 9:16", "crop reel vertical", Clips + " portrait story short 9x16"), (p, _) => ReelExports.Crop(p)) { NeedsFfmpeg = true },
        new("vid-trim", "Trim…", "\uE8C6", "Video", Video, new("Trim", "trim cut shorten", Clips), (p, _) => ReelExports.Trim(p)) { NeedsFfmpeg = true, AtMost = 1 },
        new("vid-loud", "Set Loudness for Social Video", Sound, "Video", Video, new("Set Loudness for Social Video", "set loudness normalise normalize volume", Clips + " audio sound reel lufs louder"), (p, _) => ReelExports.Loudness(p)) { NeedsFfmpeg = true },
        new("vid-sheet", "Contact Sheet", "\uF0E2", "Video", Video, new("Contact Sheet", "contact sheet make", Clips + " frames grid pictures overview"), (p, _) => ReelExports.ContactSheet(p)) { NeedsFfmpeg = true },
        new("vid-join", "Join Clips", "\uE8A9", "Video", Video, new("Join Clips", "join combine merge", Clips + " together one"), (p, _) => ReelExports.Join(p)) { NeedsFfmpeg = true, AtLeast = 2 },

        new("aud-mp3", "Convert to MP3", Sound, "Audio", Audio, new("Convert to MP3", "convert mp3", "audio sound music song file files"), (p, _) => Media(p, MediaJob.Mp3, "Converting to MP3", null)) { NeedsFfmpeg = true, Not = Set("mp3") },
        new("aud-wav", "Convert to WAV", Sound, "Audio", Audio, new("Convert to WAV", "convert wav", "audio sound music song file files"), (p, _) => Media(p, MediaJob.Wav, "Converting to WAV", null)) { NeedsFfmpeg = true, Not = Set("wav") },

        new("zip", "Compress", "\uF012", null, null, new("Compress", "compress zip archive", "file files folder folders"), (p, _) => Zip(p)),
        new("copypath", "Copy Path", "\uE8C8", null, null, new("Copy Path", "copy path", "file files folder pathname"), (p, _) => CopyPath(p)),
    };

    /// <summary>The ones that fit all of these files; quick enough to call while a menu opens.</summary>
    public static IReadOnlyList<FileAction> For(IReadOnlyList<string> paths) =>
        paths is not { Count: > 0 } ? Array.Empty<FileAction>() : All.Where(k => paths.Count >= k.AtLeast && paths.Count <= k.AtMost && paths.All(k.Fits) && k.Offered).Select(k => k.Action).ToList();

    // ---------- pictures ----------
    private static Task ToFormat(IReadOnlyList<string> paths, string ext, string title) => FileJob.Each(Loc.T(title), Photo, paths, (p, job) =>
        job.Save(p, SameExt(p, ext) ? "copy" : null, ext, to => Photos.Convert(p, to)));

    private static Task ToWebp(IReadOnlyList<string> paths) => FileJob.Each(Loc.T("Converting to WebP"), Photo, paths, (p, job) =>
        job.Save(p, null, ".webp", to => Ffmpeg.Webp(Photos.Png(p), to, job.Token)));

    private static Task Resize(IReadOnlyList<string> paths, int side) => FileJob.Each(Loc.T("Resizing"), Size, paths, (p, job) =>
        job.Save(p, side.ToString(), Keep(p), to => Photos.Resize(p, to, side)));

    private static Task Rotate(IReadOnlyList<string> paths, int degrees) => FileJob.Each(Loc.T("Rotating"), "\uE7AD", paths, (p, job) =>
        job.Save(p, "rotated", Keep(p), to => Photos.Rotate(p, to, degrees)));

    private static Task RemoveLocation(IReadOnlyList<string> paths) => FileJob.Each(Loc.T("Removing location"), "\uE819", paths, (p, job) =>
        job.Save(p, "no location", Path.GetExtension(p), to => Photos.RemoveLocation(p, to)));

    private static bool SameExt(string path, string ext) => string.Equals(Path.GetExtension(path), ext, StringComparison.OrdinalIgnoreCase);

    /// <summary>The same kind of file where Windows can write it, otherwise JPG (a photo from a phone or a camera's raw file).</summary>
    private static string Keep(string path)
    {
        string e = Path.GetExtension(path).ToLowerInvariant();
        return e is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".tif" or ".tiff" ? e : e == ".webp" ? ".png" : ".jpg";
    }

    private static Task MakePdf(IReadOnlyList<string> paths)
    {
        var sorted = paths.OrderBy(Path.GetFileName, Comparer<string>.Create(FreeName.NaturalCompare)).ToList();
        return FileJob.Once(Loc.T("Making a PDF"), Pdf, job => job.Save(sorted[0], null, ".pdf", to =>
        {
            using var file = new FileStream(to, FileMode.CreateNew);
            var pdf = new PdfWriter(file);
            for (int i = 0; i < sorted.Count; i++)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Progress((double)i / sorted.Count, Loc.F("{0} of {1}", i + 1, sorted.Count));
                (byte[] data, int w, int h, bool gray) page;
                try { page = Photos.ForPdf(sorted[i]); }
                catch (Exception ex) when (ex is NotSupportedException or FileFormatException or System.Runtime.InteropServices.COMException)
                { throw new InvalidOperationException(Loc.F("Windows can't open “{0}”.", Path.GetFileName(sorted[i]))); }
                pdf.AddPage(page.data, page.w, page.h, page.gray);
            }
            pdf.Finish();
        }));
    }

    // ---------- video and audio ----------
    private static Task Media(IReadOnlyList<string> paths, MediaJob kind, string title, string suffix) => FileJob.Each(Loc.T(title), kind is MediaJob.Mp3 or MediaJob.Wav ? Sound : Film, paths, (p, job) =>
    {
        string ext = FfmpegArgs.Extension(kind);
        return job.Save(p, kind == MediaJob.SmallMp4 || SameExt(p, ext) ? suffix ?? "copy" : null, ext, to =>
        {
            Ffmpeg.Convert(kind, p, to, job.Token, (f, left) => job.Progress(f, left is double s ? Left(s) : null));
            if (kind == MediaJob.SmallMp4 && new FileInfo(to).Length >= new FileInfo(p).Length) throw new NothingToDo(Loc.T("It is already as small as it gets."));
        });
    });

    internal static string Left(double seconds) => seconds < 60 ? Loc.T("less than a minute left") : Loc.F("{0} min left", (int)Math.Ceiling(seconds / 60));

    // ---------- any file ----------
    private static Task Zip(IReadOnlyList<string> paths)
    {
        string first = paths[0].TrimEnd('\\'), folder = Path.GetDirectoryName(first);
        if (folder == null) return Task.CompletedTask;   // a whole drive
        string name = paths.Count == 1 ? (Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first)) : "Archive";
        return FileJob.Once(Loc.T("Compressing"), "\uF012", job => job.SaveAs(() => FreeName.In(folder, name, ".zip"), to =>
        {
            var files = new List<(string Path, string Entry, long Size)>();
            foreach (string p in paths) Gather(p.TrimEnd('\\'), Path.GetFileName(p.TrimEnd('\\')), to, files, job.Token);
            long total = Math.Max(1, files.Sum(f => f.Size)), done = 0;
            var buffer = new byte[1 << 18];
            var lastReport = Stopwatch.StartNew();
            using var stream = new FileStream(to, FileMode.CreateNew);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var f in files)
            {
                if (f.Path == null) { zip.CreateEntry(f.Entry); continue; }
                // Pictures and videos don't get any smaller; trying to takes most of the time.
                bool packed = Jpg.Contains(Ext(f.Path)) || Video.Contains(Ext(f.Path)) || Ext(f.Path).ToLowerInvariant() is ".zip" or ".7z" or ".heic" or ".mp3" or ".m4a";
                var entry = zip.CreateEntry(f.Entry, packed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                try { var when = File.GetLastWriteTime(f.Path); if (when.Year is >= 1980 and <= 2107) entry.LastWriteTime = when; } catch { }
                using var from = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var into = entry.Open();
                for (int n; (n = from.Read(buffer)) > 0;)
                {
                    job.Token.ThrowIfCancellationRequested();
                    into.Write(buffer, 0, n);
                    done += n;
                    if (lastReport.ElapsedMilliseconds > 200) { job.Progress((double)done / total); lastReport.Restart(); }
                }
            }
        }));
    }

    private static void Gather(string path, string entry, string except, List<(string, string, long)> files, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (string.Equals(path, except, StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(path)) { files.Add((path, entry, new FileInfo(path).Length)); return; }
        bool any = false;
        foreach (var f in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            any = true;
            if (f is DirectoryInfo && f.LinkTarget != null) continue;   // a link to another folder can lead back here
            Gather(f.FullName, entry + "/" + f.Name, except, files, stop);
        }
        if (!any) files.Add((null, entry + "/", 0));
    }

    private static Task CopyPath(IReadOnlyList<string> paths)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); } catch { }
        return Task.CompletedTask;
    }
}
