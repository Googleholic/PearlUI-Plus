using System.Globalization;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

internal enum MediaJob { Mp4, SmallMp4, Mp3, Wav, Gif }

/// <summary>
/// What ffmpeg is asked to do, as a list of separate arguments. It is never put together into one command line, so a file name
/// with quotes, spaces, % or &amp; in it is only ever a file name.
/// </summary>
internal static class FfmpegArgs
{
    /// <summary>A GIF has no real compression: a minute of one is bigger than the video it came from.</summary>
    public const int GifSeconds = 30;

    public static List<string> For(MediaJob job, string input, string output)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-n", "-i", input };
        void Add(params string[] more) => a.AddRange(more);
        switch (job)
        {
            case MediaJob.Mp4:
                // yuv420p and even sizes: the only kind of H.264 that plays everywhere (10-bit camera files do not).
                Add("-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx264", "-preset", "fast", "-crf", "20", "-pix_fmt", "yuv420p",
                    "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart");
                break;
            case MediaJob.SmallMp4:
                Add("-map", "0:v:0", "-map", "0:a:0?", "-c:v", "libx264", "-preset", "fast", "-crf", "28", "-pix_fmt", "yuv420p",
                    "-vf", "scale='trunc(iw*min(1,1920/max(iw,ih))/2)*2':'trunc(ih*min(1,1920/max(iw,ih))/2)*2'", "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart");
                break;
            case MediaJob.Mp3:
                Add("-map", "0:a:0", "-vn", "-c:a", "libmp3lame", "-q:a", "2");
                break;
            case MediaJob.Wav:
                Add("-map", "0:a:0", "-vn", "-c:a", "pcm_s16le");
                break;
            case MediaJob.Gif:
                // Its own palette: with the standard 216 colours skies turn into bands.
                Add("-t", GifSeconds.ToString(CultureInfo.InvariantCulture), "-filter_complex",
                    "[0:v:0]fps=12,scale='trunc(iw*min(1,640/max(iw,ih)))':'trunc(ih*min(1,640/max(iw,ih)))':flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse",
                    "-an");
                break;
        }
        Add("-progress", "pipe:1", "-nostats", output);
        return a;
    }

    /// <summary>A picture that arrives as PNG on standard input, written as WebP. Windows can read WebP but not write it.</summary>
    public static List<string> Webp(string output) =>
        new() { "-hide_banner", "-loglevel", "error", "-n", "-f", "png_pipe", "-i", "pipe:0", "-frames:v", "1", "-c:v", "libwebp", "-quality", "85", "-f", "webp", output };

    public static string Extension(MediaJob job) => job switch { MediaJob.Mp3 => ".mp3", MediaJob.Wav => ".wav", MediaJob.Gif => ".gif", _ => ".mp4" };

    private static readonly Regex DurationLine = new(@"Duration:\s*(\d+):(\d\d):(\d\d(?:\.\d+)?)", RegexOptions.Compiled);

    /// <summary>The length in seconds from ffmpeg's description of the input ("Duration: 00:01:02.50"), or null.</summary>
    public static double? Duration(string line)
    {
        var m = DurationLine.Match(line);
        return !m.Success ? null : int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60
            + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>How far it is, in seconds of the result, from a line of its progress report ("out_time_us=1500000"), or null.</summary>
    public static double? Position(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line.AsSpan(12), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long us) && us >= 0 ? us / 1e6 : null;
}
