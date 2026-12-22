using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Shell;

/// <summary>How loud a video is. Both are minus infinity when it is silent.</summary>
internal readonly record struct ReelViewLoudness(double Lufs, double TruePeak)
{
    public bool Silent => double.IsNegativeInfinity(Lufs);

    private static readonly Regex Integrated = new(@"^\s*I:\s+(\S+)\s+LUFS", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Peak = new(@"^\s*Peak:\s+(\S+)\s+dBFS", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>From the summary ffmpeg's ebur128 filter writes at the end; null when there is none.</summary>
    public static ReelViewLoudness? Parse(string log)
    {
        int at = log?.LastIndexOf("Summary:", StringComparison.Ordinal) ?? -1;
        if (at < 0) return null;
        var (i, p) = (Integrated.Match(log, at), Peak.Match(log, at));
        if (!i.Success || !p.Success || Value(i) is not double lufs || Value(p) is not double peak) return null;
        // -70 is where the measurement starts: nothing was louder than that.
        return lufs <= -70 ? new(double.NegativeInfinity, double.NegativeInfinity) : new(lufs, peak);
    }

    private static double? Value(Match m) => m.Groups[1].Value switch
    {
        "-inf" => double.NegativeInfinity,
        var s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null,
    };
}

/// <summary>What Reel view asks ffprobe and ffmpeg, as separate arguments (see FfmpegArgs: a file name is only ever a file name).</summary>
internal static class ReelViewArgs
{
    // Files only: something called .mp4 can really be a playlist that points to the internet.
    private static readonly string[] Start = { "-hide_banner", "-nostdin", "-nostats", "-protocol_whitelist", "file" };

    public static List<string> Probe(string video) =>
        new() { "-v", "error", "-protocol_whitelist", "file", "-print_format", "json", "-show_format", "-show_streams", "-i", video };

    /// <summary>One frame as a bitmap on standard output, no larger than it is shown.</summary>
    public static List<string> Still(string video, ReelViewDetails d, int frame, int maxWidth, int maxHeight)
    {
        var a = OneFrame(video, d, frame, $"scale=w='min(iw,{N(maxWidth)})':h='min(ih,{N(maxHeight)})':force_original_aspect_ratio=decrease");
        a.AddRange(new[] { "-c:v", "bmp", "-f", "image2pipe", "pipe:1" });
        return a;
    }

    /// <summary>One frame in its full size, as a picture file. (-update: without it, a % in the name would be taken for a number.)</summary>
    public static List<string> Save(string video, ReelViewDetails d, int frame, string png)
    {
        var a = OneFrame(video, d, frame, null);
        a.AddRange(new[] { "-pix_fmt", "rgb24", "-c:v", "png", "-f", "image2", "-update", "1", "-n", png });
        return a;
    }

    public static List<string> Loudness(string video) =>
        new(Start) { "-i", video, "-map", "0:a:0", "-vn", "-sn", "-dn", "-af", "ebur128=peak=true:framelog=verbose", "-f", "null", "-" };

    private static List<string> OneFrame(string video, ReelViewDetails d, int frame, string size)
    {
        var a = new List<string>(Start) { "-ss", d.SeekFor(frame).ToString("0.######", CultureInfo.InvariantCulture), "-i", video, "-map", "0:V:0", "-frames:v", "1" };
        var filters = new List<string>();
        if (d.AssumeHd) filters.Add("scale=in_color_matrix=bt709,format=gbrp");
        if (!d.SquarePixels) filters.Add("scale='trunc(iw*sar/2)*2':ih,setsar=1");
        if (size != null) filters.Add(size);
        if (filters.Count > 0) { a.Add("-vf"); a.Add(string.Join(",", filters)); }
        return a;
    }

    private static string N(int n) => Math.Max(16, n).ToString(CultureInfo.InvariantCulture);
}
