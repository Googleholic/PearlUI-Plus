using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PearUI.Actions;

/// <summary>What loudnorm measured in its first pass, in its own words: they go back to it as they are.</summary>
internal sealed record ReelLoudness(string I, string Tp, string Lra, string Thresh, string Offset)
{
    public double Lufs => Value(I);
    public double Peak => Value(Tp);
    public bool Silent => !double.IsFinite(Lufs) || Lufs <= -70;
    /// <summary>Close enough that nobody hears the difference, and nothing clips.</summary>
    public bool IsRight => Math.Abs(Lufs - ReelArgs.Lufs) <= 0.3 && Peak <= ReelArgs.Peak + 0.05;

    private static double Value(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NegativeInfinity;

    /// <summary>From what ffmpeg wrote; null when there is no measurement in it.</summary>
    public static ReelLoudness Parse(string log)
    {
        int end = log?.LastIndexOf('}') ?? -1, start = end < 0 ? -1 : log.LastIndexOf('{', end);
        if (start < 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(log[start..(end + 1)]);
            string Get(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var l = new ReelLoudness(Get("input_i"), Get("input_tp"), Get("input_lra"), Get("input_thresh"), Get("target_offset"));
            // Only numbers go into the filter of the second pass.
            bool Fine(string s) => s is "-inf" or "inf" || double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            return Fine(l.I) && Fine(l.Tp) && Fine(l.Lra) && Fine(l.Thresh) && Fine(l.Offset) ? l : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>What the reel exports ask ffmpeg, as separate arguments (see <see cref="FfmpegArgs"/>: a file name is only ever a file name).</summary>
internal static class ReelArgs
{
    public const double Lufs = -14, Peak = -1;
    public const int MostClips = 40;   // that are encoded again: they are all open at once

    // Files only: something called .mp4 can really be a playlist that points to the internet.
    private static readonly string[] Start = { "-hide_banner", "-nostdin", "-n" };
    private static readonly string[] FilesOnly = { "-protocol_whitelist", "file" };

    public static List<string> Probe(string video) =>
        new() { "-v", "error", "-protocol_whitelist", "file", "-show_data_hash", "md5", "-print_format", "json", "-show_format", "-show_streams", "-i", video };

    private static string N(double n) => n.ToString("0.######", CultureInfo.InvariantCulture);
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
    private static int Even(double n) => Math.Max(2, (int)Math.Floor(n / 2 + 1e-9) * 2);

    // ---------------------------------------------------------------- the pieces

    /// <summary>One picture after another with square pixels, before anything that goes by its shape. ffmpeg has turned it the right way up already.</summary>
    private static List<string> Upright(ReelClip c)
    {
        var f = new List<string>();
        if (c.Interlaced) f.Add("bwdif=mode=send_frame");
        if (!c.SquarePixels) f.Add($"scale={N(Even(c.ShownWidth))}:{N(Even(c.ShownHeight))},setsar=1");
        return f;
    }

    /// <summary>The pixel format, and the colours written on every frame: newer versions of ffmpeg go by those, older ones by the options in <see cref="Encode"/>.</summary>
    private static string Colours(ReelClip c, bool tenBit)
    {
        var set = new List<string>();
        if (c.Range != null) set.Add("range=" + c.Range);
        if (c.Primaries != null) set.Add("color_primaries=" + c.Primaries);
        if (c.Transfer != null) set.Add("color_trc=" + c.Transfer);
        if (c.Matrix != null) set.Add("colorspace=" + c.Matrix);
        return "format=" + PixelFormat(c, tenBit) + (set.Count > 0 ? ",setparams=" + string.Join(':', set) : "");
    }

    private static string PixelFormat(ReelClip c, bool tenBit) => tenBit ? "yuv420p10le" : c.Range == "pc" ? "yuvj420p" : "yuv420p";

    /// <summary>H.264, or 10-bit HEVC for what has more than 8 bits, with the colours the clip says it has.</summary>
    private static void Encode(List<string> a, ReelClip c, bool tenBit)
    {
        if (tenBit) a.AddRange(new[] { "-c:v", "libx265", "-preset", "fast", "-crf", "18", "-tag:v", "hvc1" });
        else a.AddRange(new[] { "-c:v", "libx264", "-preset", "fast", "-crf", "17" });
        a.AddRange(new[] { "-pix_fmt", PixelFormat(c, tenBit) });
        if (c.Range != null) a.AddRange(new[] { "-color_range", c.Range });
        if (c.Primaries != null) a.AddRange(new[] { "-color_primaries", c.Primaries });
        if (c.Transfer != null) a.AddRange(new[] { "-color_trc", c.Transfer });
        if (c.Matrix != null) a.AddRange(new[] { "-colorspace", c.Matrix });
    }

    private static void End(List<string> a, string output, bool mp4 = true)
    {
        if (mp4) a.AddRange(new[] { "-movflags", "+faststart" });
        a.AddRange(new[] { "-progress", "pipe:1", "-nostats", output });
    }

    private static List<string> Open(string video, params string[] before)
    {
        var a = new List<string>(Start);
        a.AddRange(before);
        a.AddRange(FilesOnly);
        a.AddRange(new[] { "-i", video });
        return a;
    }

    private static readonly HashSet<string> Streams = new(StringComparer.OrdinalIgnoreCase) { ".ts", ".mts", ".m2ts", ".mpg", ".mpeg" };

    /// <summary>How to get to a moment: what goes before the input and what after it. Files without an index are entered somewhat earlier and read on from there, or the picture could start late.</summary>
    private static (string[] Before, string[] After) Seek(string video, double at)
    {
        if (!Streams.Contains(Path.GetExtension(video))) return (new[] { "-ss", N(at) }, Array.Empty<string>());
        double early = Math.Max(0, at - 5);
        return (early > 0 ? new[] { "-ss", N(early) } : Array.Empty<string>(), new[] { "-ss", N(at - early) });
    }

    // ---------------------------------------------------------------- 9:16

    /// <summary>The middle of the picture in 9:16 with even sides, or null when it has that shape already.</summary>
    public static (int W, int H, int X, int Y)? Reel(int width, int height)
    {
        if (Math.Abs(width * 16.0 / (height * 9.0) - 1) <= 0.01) return null;
        bool wide = width * 16L > height * 9L;
        static int Near(double n) => Math.Max(2, (int)Math.Round(n / 2, MidpointRounding.AwayFromZero) * 2);
        int w = wide ? Math.Min(Near(height * 9.0 / 16), Even(width)) : Even(width), h = wide ? Even(height) : Math.Min(Near(width * 16.0 / 9), Even(height));
        // An even start too: colours are stored for two by two pixels.
        return (w, h, (width - w) / 4 * 2, (height - h) / 4 * 2);
    }

    /// <summary>The part of this clip that is kept, or null when it is 9:16 already.</summary>
    public static (int W, int H, int X, int Y)? Reel(ReelClip c) =>
        c.SquarePixels ? Reel(c.ShownWidth, c.ShownHeight) : Reel(Even(c.ShownWidth), Even(c.ShownHeight));

    public static List<string> Crop(string video, ReelClip c, string output)
    {
        var part = Reel(c) ?? throw new ArgumentException("It is 9:16 already.");
        var f = Upright(c);
        f.Add($"crop={N(part.W)}:{N(part.H)}:{N(part.X)}:{N(part.Y)}");
        f.Add(Colours(c, c.TenBit));
        var a = Open(video);
        a.AddRange(new[] { "-map", "0:V:0", "-map", "0:a:0?", "-vf", string.Join(',', f) });
        Encode(a, c, c.TenBit);
        KeepTimes(a, c);
        if (c.HasSound) a.AddRange(c.SoundCodec == "aac" ? new[] { "-c:a", "copy" } : new[] { "-c:a", "aac", "-b:a", "256k" });
        End(a, output);
        return a;
    }

    /// <summary>A phone's frames are not evenly spaced: without this each would be moved to the nearest place in a steady row.</summary>
    private static void KeepTimes(List<string> a, ReelClip c) { if (c.Variable) a.AddRange(new[] { "-enc_time_base", "1:90000" }); }

    // ---------------------------------------------------------------- trim

    /// <param name="from">In seconds from the start of the file.</param>
    public static List<string> Trim(string video, ReelClip c, double from, double length, string output)
    {
        var f = new List<string>();
        if (c.Interlaced) f.Add("bwdif=mode=send_frame");
        if ((c.Width | c.Height) % 2 != 0) f.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2:0:0");
        f.Add(Colours(c, c.TenBit));
        // Just before the first frame, so that rounding doesn't lose it.
        var (before, after) = Seek(video, Math.Max(0, from - 0.001));
        var a = Open(video, before);
        a.AddRange(after);
        a.AddRange(new[] { "-t", N(length), "-map", "0:V:0", "-map", "0:a:0?", "-vf", string.Join(',', f) });
        Encode(a, c, c.TenBit);
        KeepTimes(a, c);
        if (c.HasSound) a.AddRange(new[] { "-c:a", "aac", "-b:a", "256k" });
        End(a, output);
        return a;
    }

    // ---------------------------------------------------------------- loudness

    // A little under -1: AAC adds a few tenths to the peaks.
    private const double FilterPeak = -1.5;

    public static List<string> Measure(string video)
    {
        var a = Open(video);
        a.AddRange(new[] { "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", $"loudnorm=I={N(Lufs)}:TP={N(FilterPeak)}:LRA=11:print_format=json", "-progress", "pipe:1", "-nostats", "-f", "null", "-" });
        return a;
    }

    public static List<string> SetLoudness(string video, ReelClip c, ReelLoudness l, string output)
    {
        // With at least the range it has, the whole of it is turned up or down evenly wherever the peaks leave room for that.
        double hot = l.Lufs > -1 ? 20 : 0;   // the filter takes no measurement above 0: such sound is turned down first
        string Down(string s) => hot == 0 ? s : N(double.Parse(s, CultureInfo.InvariantCulture) - hot);
        double range = Math.Clamp(Math.Ceiling(double.Parse(l.Lra, CultureInfo.InvariantCulture)), 11, 20);
        string ext = Path.GetExtension(output).ToLowerInvariant();
        bool webm = ext == ".webm";
        var a = Open(video);
        a.AddRange(new[] { "-map", "0:V:0", "-map", "0:a:0", "-c:v", "copy", "-af",
            $"{(hot == 0 ? "" : $"volume=-{N(hot)}dB,")}loudnorm=I={N(Lufs)}:TP={N(FilterPeak)}:LRA={N(range)}:measured_I={Down(l.I)}:measured_TP={Down(l.Tp)}:measured_LRA={l.Lra}:measured_thresh={Down(l.Thresh)}:offset={l.Offset}:linear=true",
            // It works at 192 kHz and would leave it at that.
            "-ar", N(webm || c.SampleRate > 48000 || c.SampleRate <= 0 ? 48000 : c.SampleRate), "-c:a", webm ? "libopus" : "aac", "-b:a", webm ? "192k" : "256k" });
        if (c.DolbyVision) a.AddRange(new[] { "-strict", "unofficial" });   // or its mark is left out
        End(a, output, ext is ".mp4" or ".m4v" or ".mov");
        return a;
    }

    /// <summary>The kind of file a copied video stream goes into: the same where that is known to work, otherwise Matroska, which takes nearly anything.</summary>
    public static string CopyExtension(string video) => Path.GetExtension(video).ToLowerInvariant() is (".mp4" or ".m4v" or ".mov" or ".mkv" or ".webm") and var e ? e : ".mkv";

    // ---------------------------------------------------------------- contact sheet

    /// <summary>Its size: the clip's own, less a row or column where that is odd.</summary>
    public static (int W, int H) TrimSize(ReelClip c) => c.SquarePixels ? (Even(c.ShownWidth), Even(c.ShownHeight)) : (c.ShownWidth, c.ShownHeight);

    /// <summary>How many pictures go across and down, and how wide one is.</summary>
    public static (int Across, int Down, int Wide) Grid(ReelClip c) => c.ShownWidth >= c.ShownHeight ? (4, 5, 480) : (6, 3, 320);

    /// <summary>The moments to show: the middle of each of so many equal parts.</summary>
    public static double[] Moments(double seconds, int count) => seconds <= 0 ? new double[1] : Enumerable.Range(0, count).Select(i => seconds * (i + 0.5) / count).ToArray();

    /// <summary>One small picture as PNG on standard output.</summary>
    public static List<string> Tile(string video, ReelClip c, double at, int wide)
    {
        var f = Upright(c);
        // HDR would be grey and flat in a picture file. (Log stays as it looks in a player.)
        if (c.IsHdr) f.Add($"zscale=w={N(wide)}:h={N(TileHeight(c, wide))}:t=linear:npl=100{(c.Matrix == null ? ":min=bt2020nc" : "")}{(c.Primaries == null ? ":pin=bt2020" : "")},format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=iec61966-2-1:r=pc,format=rgb24");
        else f.Add($"scale={N(wide)}:{N(TileHeight(c, wide))}{(c.AssumeHd ? ":in_color_matrix=bt709" : "")},format=rgb24");
        var (before, after) = Seek(video, at);
        var a = Open(video, before);
        a.AddRange(after);
        a.AddRange(new[] { "-loglevel", "error", "-map", "0:V:0", "-frames:v", "1", "-vf", string.Join(',', f), "-c:v", "png", "-f", "image2pipe", "pipe:1" });
        return a;
    }

    private static int TileHeight(ReelClip c, int wide) => Even((double)wide * c.ShownHeight / Math.Max(1, c.ShownWidth));

    /// <summary>The small pictures, which arrive one after another on standard input, laid out on one sheet. (-update: without it, a % in the name would be taken for a number.)</summary>
    public static List<string> Sheet(int count, int across, string output) => new()
    {
        "-hide_banner", "-loglevel", "error", "-n", "-f", "png_pipe", "-i", "pipe:0",
        "-vf", $"tile={N(across)}x{N((count + across - 1) / across)}:padding=8:margin=8:color=0x1C1C1E", "-frames:v", "1", "-c:v", "mjpeg", "-pix_fmt", "yuvj444p", "-q:v", "2", "-f", "image2", "-update", "1", output,
    };

    // ---------------------------------------------------------------- join

    /// <summary>Whether the files can be put together as they are.</summary>
    public static bool CanCopy(IReadOnlyList<(string Path, ReelClip Clip)> clips)
    {
        string ext = Path.GetExtension(clips[0].Path).ToLowerInvariant();
        return ext is ".mp4" or ".m4v" or ".mov" or ".mkv"
            && clips.All(c => c.Clip.Stored == clips[0].Clip.Stored && !c.Clip.Variable && string.Equals(Path.GetExtension(c.Path), ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The list the concat demuxer reads. Inside single quotes everything is plain text; a quote itself has to stand outside them.</summary>
    public static byte[] ConcatList(IEnumerable<string> paths) =>
        Encoding.UTF8.GetBytes("ffconcat version 1.0\n" + string.Concat(paths.Select(p => "file 'file:" + p.Replace('\\', '/').Replace("'", "'\\''") + "'\n")));

    /// <summary>The list comes on standard input, so it is never a file that could be left behind.</summary>
    public static List<string> JoinAsTheyAre(ReelClip first, string output)
    {
        var a = new List<string>(Start) { "-f", "concat", "-safe", "0", "-protocol_whitelist", "file,pipe", "-i", "pipe:0", "-map", "0:V:0", "-map", "0:a:0?", "-c", "copy" };
        if (first.DolbyVision) a.AddRange(new[] { "-strict", "unofficial" });
        End(a, output, Path.GetExtension(output).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov");
        return a;
    }

    /// <summary>The size of a joined video: the first clip's, with even sides.</summary>
    public static (int W, int H) JoinSize(ReelClip first) => (Even(first.ShownWidth), Even(first.ShownHeight));

    /// <summary>All of them in the size and rate of the first, with bars where the shape is another, and silence where there is no sound.</summary>
    public static List<string> Join(IReadOnlyList<(string Path, ReelClip Clip)> clips, string output)
    {
        var first = clips[0].Clip;
        var (w, h) = JoinSize(first);
        bool sound = clips.Any(c => c.Clip.HasSound), tenBit = clips.Any(c => c.Clip.TenBit);
        var a = new List<string>(Start);
        foreach (var (path, _) in clips) { a.AddRange(FilesOnly); a.AddRange(new[] { "-i", path }); }
        var graph = new StringBuilder();
        for (int i = 0; i < clips.Count; i++)
        {
            var c = clips[i].Clip;
            var f = Upright(c);
            if (c.ShownWidth != w || c.ShownHeight != h || !c.SquarePixels)
                f.Add($"scale={N(w)}:{N(h)}:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos,pad={N(w)}:{N(h)}:trunc((ow-iw)/4)*2:trunc((oh-ih)/4)*2");
            f.Add("setsar=1");
            f.Add("fps=" + first.FrameRate);
            f.Add(Colours(first, tenBit));
            graph.Append($"[{i}:V:0]{string.Join(',', f)}[v{i}];");
            if (!sound) continue;
            string shape = "aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo", length = "atrim=0:" + N(Math.Max(0.05, c.VideoSeconds));
            graph.Append(c.HasSound ? $"[{i}:a:0]aresample=48000:async=1:first_pts=0,{shape},apad,{length}[a{i}];" : $"anullsrc=r=48000:cl=stereo,{shape},{length}[a{i}];");
        }
        for (int i = 0; i < clips.Count; i++) graph.Append(sound ? $"[v{i}][a{i}]" : $"[v{i}]");
        graph.Append($"concat=n={clips.Count}:v=1:a={(sound ? 1 : 0)}[v]{(sound ? "[a]" : "")}");
        a.AddRange(new[] { "-filter_complex", graph.ToString(), "-map", "[v]" });
        if (sound) a.AddRange(new[] { "-map", "[a]" });
        Encode(a, first, tenBit);
        a.AddRange(new[] { "-r", first.FrameRate, "-map_metadata", "-1" });
        if (sound) a.AddRange(new[] { "-c:a", "aac", "-b:a", "256k" });
        End(a, output);
        return a;
    }

    // ---------------------------------------------------------------- afterwards

    /// <summary>Whether the new file has the colours, the depth and the size it was meant to have. ffmpeg only warns when an encoder can't do what it was asked.</summary>
    public static bool Kept(ReelClip source, ReelClip made, bool tenBit, int width, int height)
    {
        static bool Same(string was, string now) => was == null || was == now;
        return made != null && made.ShownWidth == width && made.ShownHeight == height && made.Bits == (tenBit ? 10 : 8)
            && Same(source.Primaries, made.Primaries) && Same(source.Transfer, made.Transfer) && Same(source.Matrix, made.Matrix)
            && (source.Range ?? "tv") == (made.Range ?? "tv");
    }
}
