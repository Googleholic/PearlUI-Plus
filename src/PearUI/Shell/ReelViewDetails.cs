using System.Globalization;
using System.Text.Json;

namespace PearUI.Shell;

/// <summary>What there is to know about a video, from ffprobe's JSON. Sizes are as it is shown: a phone's sideways video counts as upright.</summary>
internal sealed record ReelViewDetails
{
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Width by height as it looks, also when its pixels are not square.</summary>
    public double Aspect { get; init; }
    public bool SquarePixels { get; init; } = true;
    /// <summary>Frames a second; 0 when the file doesn't say.</summary>
    public double Fps { get; init; }
    /// <summary>The frames are not all shown for the same time (phones, screen recordings): the rate is an average.</summary>
    public bool Variable { get; init; }
    public int Frames { get; init; }
    /// <summary>When its first frame comes, in seconds after the start of the file (sound can start before it).</summary>
    public double Offset { get; init; }
    public double Seconds { get; init; }
    public long BitRate { get; init; }
    public string Video { get; init; }
    /// <summary>Null when there is no sound.</summary>
    public string Audio { get; init; }
    /// <summary>The file doesn't say how its colours are stored. Players take the HD way then, ffmpeg the old TV way.</summary>
    public bool AssumeHd { get; init; }

    public bool CanStep => Fps > 0 && Frames > 0;
    /// <summary>9:16, the shape of a reel.</summary>
    public bool IsReel => Near(Aspect, 9.0 / 16);

    /// <summary>Null when it is not ffprobe's answer, or there is no video in it.</summary>
    public static ReelViewDetails Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            JsonElement format = default, video = default, audio = default;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("streams", out var streams)) return null;
            root.TryGetProperty("format", out format);
            foreach (var s in streams.EnumerateArray())
            {
                string type = Text(s, "codec_type");
                if (type == "video" && video.ValueKind == JsonValueKind.Undefined && !IsCover(s)) video = s;
                if (type == "audio" && audio.ValueKind == JsonValueKind.Undefined) audio = s;
            }
            if (video.ValueKind == JsonValueKind.Undefined) return null;
            int w = (int)Number(video, "width"), h = (int)Number(video, "height");
            if (w <= 0 || h <= 0) return null;

            double sar = Ratio(Text(video, "sample_aspect_ratio"), ':') is > 0 and var r ? r : 1;
            string matrix = Text(video, "color_space");
            bool hd = matrix is null or "unknown" && (w > 1024 || h > 576);
            double aspect = w * sar / h;
            if (Math.Abs(Math.Abs(Rotation(video)) % 180 - 90) < 1) (w, h, aspect) = (h, w, 1 / aspect);

            double average = Ratio(Text(video, "avg_frame_rate"), '/'), real = Ratio(Text(video, "r_frame_rate"), '/');
            double fps = average > 0 ? average : real is > 0 and < 1000 ? real : 0;
            // Twice as much is not variable: that is how interlaced video is counted.
            bool variable = average > 0 && real > 0 && !Near(average, real, 0.005) && !Near(average * 2, real, 0.005);

            double seconds = Number(video, "duration") is > 0 and var own ? own : Number(format, "duration");
            double count = Number(video, "nb_frames") is > 0 and var n ? n : Math.Round(seconds * fps);
            return new ReelViewDetails
            {
                Width = w, Height = h, Aspect = aspect, SquarePixels = Near(sar, 1, 0.001), Fps = fps, Variable = variable,
                Frames = (int)Math.Clamp(count, 0, int.MaxValue),
                Offset = Math.Max(0, Number(video, "start_time") - Number(format, "start_time")),
                Seconds = Number(format, "duration") is > 0 and var whole ? whole : seconds,
                BitRate = (long)(Number(format, "bit_rate") is > 0 and var rate ? rate : Number(video, "bit_rate")),
                Video = Codec(Text(video, "codec_name"), Text(video, "profile")),
                Audio = audio.ValueKind == JsonValueKind.Undefined ? null : Codec(Text(audio, "codec_name"), null),
                AssumeHd = hd,
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentNullException) { return null; }
    }

    /// <summary>A picture for the cover is stored as a video of one frame.</summary>
    private static bool IsCover(JsonElement s) => s.TryGetProperty("disposition", out var d) && Number(d, "attached_pic") == 1;

    private static double Rotation(JsonElement video)
    {
        if (video.TryGetProperty("side_data_list", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var d in list.EnumerateArray())
                if (Number(d, "rotation") is not 0 and var turn) return turn;
        return video.TryGetProperty("tags", out var tags) ? Number(tags, "rotate") : 0;   // older versions of ffprobe
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>ffprobe writes some numbers as numbers and others as text. 0 when there is none.</summary>
    private static double Number(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        double n = 0;
        if (v.ValueKind == JsonValueKind.Number) v.TryGetDouble(out n);
        else if (v.ValueKind == JsonValueKind.String) double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n);
        return double.IsFinite(n) ? n : 0;
    }

    /// <summary>"30000/1001" or "4:3" as a number; 0 when it says nothing ("0/0", "N/A").</summary>
    internal static double Ratio(string s, char by)
    {
        var parts = (s ?? "").Split(by);
        return parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) && a > 0 && b > 0 ? a / b : 0;
    }

    private static bool Near(double a, double b, double by = 0.01) => Math.Abs(a / b - 1) <= by;

    private static string Codec(string name, string profile) => name switch
    {
        null or "" => "?",
        "h264" => "H.264",
        "hevc" => "HEVC (H.265)",
        "prores" => string.IsNullOrEmpty(profile) || profile == "unknown" ? "ProRes" : "ProRes " + profile,
        "dnxhd" => "DNxHD / DNxHR",
        "av1" => "AV1",
        "vp8" => "VP8",
        "vp9" => "VP9",
        "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2",
        "mjpeg" => "Motion JPEG",
        "aac" => "AAC",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "eac3" => "E-AC-3",
        "ac3" => "AC-3",
        _ when name.StartsWith("pcm_") => "PCM",
        _ => name.ToUpperInvariant(),
    };

    // ---------------------------------------------------------------- as text

    private static readonly (int W, int H)[] Shapes = { (9, 16), (16, 9), (4, 5), (5, 4), (1, 1), (3, 4), (4, 3), (2, 3), (3, 2), (1, 2), (2, 1), (9, 21), (21, 9) };

    /// <summary>"9:16", or "1.85:1" when it is none of the usual ones.</summary>
    public string ShapeText(CultureInfo culture)
    {
        foreach (var (w, h) in Shapes) if (Near(Aspect, (double)w / h)) return $"{w}:{h}";
        return Aspect >= 1 ? Aspect.ToString("0.##", culture) + ":1" : "1:" + (1 / Aspect).ToString("0.##", culture);
    }

    /// <summary>"29.97", "23.976", "30".</summary>
    public string FpsText(CultureInfo culture) => Fps.ToString("0.###", culture);

    /// <summary>"0:14.6"; a tenth matters in a reel, not in a film.</summary>
    public string LengthText(CultureInfo culture) => Clock(Seconds, Seconds < 600 ? 1 : 0, culture);

    /// <summary>"12.4 Mbps", or null when it isn't known.</summary>
    public string BitRateText(CultureInfo culture) =>
        BitRate <= 0 ? null : BitRate >= 1_000_000 ? (BitRate / 1e6).ToString("0.#", culture) + " Mbps" : (BitRate / 1e3).ToString("0", culture) + " kbps";

    internal static string Clock(double seconds, int decimals, CultureInfo culture)
    {
        double unit = Math.Pow(10, decimals);
        long ticks = (long)Math.Floor(Math.Max(0, seconds) * unit + 1e-6), whole = ticks / (long)unit;
        string s = whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
        return decimals == 0 ? s : s + culture.NumberFormat.NumberDecimalSeparator + (ticks % (long)unit).ToString(new string('0', decimals), CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- frames, counted from 0

    public int Clamp(int frame) => Math.Clamp(frame, 0, Math.Max(0, Frames - 1));

    /// <summary>The frame that is seen at a moment.</summary>
    public int FrameAt(double seconds) => Clamp((int)Math.Min(int.MaxValue, Math.Floor((seconds - Offset) * Fps + 0.001)));

    /// <summary>Where to put the player for a frame: in the middle of its time, so that being a little off still shows that one.</summary>
    public double MiddleOf(int frame) => Offset + (Clamp(frame) + 0.5) / Fps;

    /// <summary>Where ffmpeg must start for a frame. It takes the first one that begins after it, so this is just before.</summary>
    public double SeekFor(int frame) => CanStep ? Math.Max(0, Offset + (Clamp(frame) - 0.5) / Fps) : 0;
}
