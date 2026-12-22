using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PearUI.Shell;

namespace PearUI.Actions;

/// <summary>Why a video can't be encoded again without changing its colours.</summary>
internal enum ReelProblem { None, Unknown, DolbyVision, Rgb, Transparent, Deep }

/// <summary>What the reel exports have to know about a video, from ffprobe's JSON: its size, colours, times and sound, exactly as they are stored.</summary>
internal sealed record ReelClip
{
    // the picture, as it is stored
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Degrees it is turned when it is shown: 0, 90, 180 or 270.</summary>
    public int Turn { get; init; }
    public double PixelShape { get; init; } = 1;
    public string Codec { get; init; }
    public string PixelFormat { get; init; }
    public string FrameRate { get; init; }          // "30000/1001"
    public double Fps { get; init; }
    public bool Variable { get; init; }
    public bool Interlaced { get; init; }
    public bool DolbyVision { get; init; }
    public double Seconds { get; init; }
    public double VideoSeconds { get; init; }

    // its colours; null where the file doesn't say
    public string Primaries { get; init; }
    public string Transfer { get; init; }
    public string Matrix { get; init; }
    public string Range { get; init; }

    // its sound
    public bool HasSound { get; init; }
    public string SoundCodec { get; init; }
    public int SampleRate { get; init; }
    public int Channels { get; init; }

    /// <summary>Everything that has to be the same for two files to be put one after the other without encoding them again.</summary>
    public string Stored { get; init; }

    private bool Sideways => Turn is 90 or 270;
    private double WideAs => Width * PixelShape;
    /// <summary>The size it is shown in, with square pixels and the right way up.</summary>
    public int ShownWidth => Sideways ? Height : (int)Math.Round(WideAs);
    public int ShownHeight => Sideways ? (int)Math.Round(WideAs) : Height;
    public bool SquarePixels => Math.Abs(PixelShape - 1) < 0.001;

    public bool IsHdr => Transfer is "smpte2084" or "arib-std-b67";
    public int Bits => Regex.Match(PixelFormat ?? "", @"(\d+)(le|be)$") is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) switch { > 16 => 16, var b => b } : 8;
    /// <summary>Stays 10-bit: HDR and log would show bands in 8.</summary>
    public bool TenBit => Bits > 8 || IsHdr;
    /// <summary>The file doesn't say which way its colours are stored; players take the HD way for a picture this size.</summary>
    public bool AssumeHd => Matrix == null && (Width > 1024 || Height > 576);

    public ReelProblem Problem =>
        string.IsNullOrEmpty(PixelFormat) ? ReelProblem.Unknown
        : DolbyVision ? ReelProblem.DolbyVision
        : Matrix == "gbr" || Regex.IsMatch(PixelFormat, "^(gbr|rgb|bgr|argb|abgr|0rgb|0bgr|x2rgb|x2bgr|pal8)") ? ReelProblem.Rgb
        : Regex.IsMatch(PixelFormat, "^(yuva|ya|ayuv|vuya)") ? ReelProblem.Transparent
        : Bits > 10 ? ReelProblem.Deep
        : ReelProblem.None;

    /// <summary>How the colours are meant, for telling whether two clips can go into one file. What isn't said is what players take it for.</summary>
    public string Colours
    {
        get
        {
            bool hd = Width > 1024 || Height > 576;
            string matrix = Matrix ?? (hd ? "bt709" : "smpte170m");
            // The two SD ways are stored the same; only their names differ.
            if (matrix == "bt470bg") matrix = "smpte170m";
            string usual = matrix == "smpte170m" ? "sd" : "bt709";
            string transfer = Transfer is null or "bt709" or "smpte170m" ? "usual" : Transfer;
            string primaries = Primaries == null || Primaries == "bt709" && matrix == "bt709" || Primaries is "smpte170m" or "bt470bg" && matrix == "smpte170m" ? usual : Primaries;
            return $"{matrix}/{transfer}/{primaries}/{Range ?? "tv"}";
        }
    }

    /// <summary>Null when it is not ffprobe's answer, or there is no video in it.</summary>
    public static ReelClip Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("streams", out var streams)) return null;
            JsonElement format = default, video = default, sound = default;
            root.TryGetProperty("format", out format);
            foreach (var s in streams.EnumerateArray())
            {
                string type = Text(s, "codec_type");
                bool cover = s.TryGetProperty("disposition", out var d) && Number(d, "attached_pic") == 1;
                if (type == "video" && !cover && video.ValueKind == JsonValueKind.Undefined) video = s;
                if (type == "audio" && sound.ValueKind == JsonValueKind.Undefined) sound = s;
            }
            if (video.ValueKind == JsonValueKind.Undefined) return null;
            int w = (int)Number(video, "width"), h = (int)Number(video, "height");
            if (w <= 0 || h <= 0) return null;

            string real = Text(video, "r_frame_rate");
            double r = ReelViewDetails.Ratio(real, '/'), a = ReelViewDetails.Ratio(Text(video, "avg_frame_rate"), '/');
            bool steady = r > 0 && a > 0 && Math.Abs(a / r - 1) < 0.005;
            bool hasSound = sound.ValueKind != JsonValueKind.Undefined;
            double whole = Number(format, "duration"), own = Number(video, "duration");
            int turn = Turned(video, out bool dolby);

            string Same(JsonElement s, params string[] names) => string.Join('|', names.Select(n => Any(s, n)));
            return new ReelClip
            {
                Width = w, Height = h, Turn = turn, PixelShape = ReelViewDetails.Ratio(Text(video, "sample_aspect_ratio"), ':') is > 0 and var shape ? shape : 1,
                Codec = Text(video, "codec_name"), PixelFormat = Text(video, "pix_fmt"),
                FrameRate = steady && r <= 240 || a > 0 && Math.Abs(a / r - 1) < 0.03 ? real : Usual(a > 0 ? a : r), Fps = a > 0 ? a : r is > 0 and <= 240 ? r : 0, Variable = !steady,
                Interlaced = Text(video, "field_order") is "tt" or "bb" or "tb" or "bt", DolbyVision = dolby,
                Seconds = whole > 0 ? whole : own, VideoSeconds = own > 0 ? own : whole,
                Primaries = Known(video, "color_primaries"), Transfer = Known(video, "color_transfer"), Matrix = Known(video, "color_space"),
                Range = Known(video, "color_range") ?? (Text(video, "pix_fmt")?.StartsWith("yuvj") == true ? "pc" : null),
                HasSound = hasSound, SoundCodec = hasSound ? Text(sound, "codec_name") : null, SampleRate = (int)Number(sound, "sample_rate"), Channels = (int)Number(sound, "channels"),
                Stored = Same(video, "codec_name", "profile", "codec_tag_string", "width", "height", "sample_aspect_ratio", "pix_fmt", "color_range", "color_space", "color_transfer", "color_primaries",
                             "field_order", "r_frame_rate", "time_base", "extradata_hash") + "|" + turn + "|" + (dolby ? "dv" : "")
                         + "#" + (hasSound ? Same(sound, "codec_name", "profile", "sample_fmt", "sample_rate", "channels", "channel_layout", "time_base", "extradata_hash") : ""),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static readonly string[] Rates = { "24000/1001", "24/1", "25/1", "30000/1001", "30/1", "48/1", "50/1", "60000/1001", "60/1", "120/1" };

    /// <summary>The usual rate that is nearest to an average.</summary>
    private static string Usual(double fps) => fps <= 0 ? "30/1" : Rates.MinBy(x => Math.Abs(ReelViewDetails.Ratio(x, '/') - fps));

    private static int Turned(JsonElement video, out bool dolby)
    {
        double turn = video.TryGetProperty("tags", out var tags) ? -Number(tags, "rotate") : 0;   // older versions of ffprobe
        dolby = Text(video, "codec_tag_string") is "dvh1" or "dvhe" or "dva1" or "dvav" or "dav1";
        if (video.TryGetProperty("side_data_list", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var d in list.EnumerateArray())
            {
                if (Number(d, "rotation") is not 0 and var degrees) turn = degrees;
                if (Text(d, "side_data_type")?.StartsWith("DOVI", StringComparison.OrdinalIgnoreCase) == true) dolby = true;
            }
        return (((int)Math.Round(-turn / 90) * 90) % 360 + 360) % 360;
    }

    private static string Known(JsonElement e, string name) => Text(e, name) is { Length: > 0 } s && s is not ("unknown" or "unspecified" or "reserved") && Regex.IsMatch(s, @"^[a-z0-9.\-]+\z") ? s : null;

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Any(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";

    /// <summary>ffprobe writes some numbers as numbers and others as text. 0 when there is none.</summary>
    private static double Number(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        double n = 0;
        if (v.ValueKind == JsonValueKind.Number) v.TryGetDouble(out n);
        else if (v.ValueKind == JsonValueKind.String) double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out n);
        return double.IsFinite(n) ? n : 0;
    }
}
