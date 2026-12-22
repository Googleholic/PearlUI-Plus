using System.Globalization;
using PearUI.Shell;
using Xunit;

namespace PearUI.Tests;

/// <summary>Reel view in Quick Look: reading ffprobe's and ffmpeg's answers, finding frames, and the places Instagram covers.</summary>
public class ReelViewTests
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    private static string Json(string video, string audio = null, string format = "\"duration\": \"3.003000\", \"bit_rate\": \"301122\", \"start_time\": \"0.000000\"") =>
        "{ \"streams\": [ { \"codec_type\": \"video\", " + video + " }" + (audio == null ? "" : ", { \"codec_type\": \"audio\", " + audio + " }") + " ], \"format\": { " + format + " } }";

    // As ffprobe wrote it for a test clip.
    private const string Reel = "\"codec_name\": \"h264\", \"profile\": \"High\", \"width\": 1080, \"height\": 1920, \"sample_aspect_ratio\": \"1:1\", \"r_frame_rate\": \"30000/1001\", " +
        "\"avg_frame_rate\": \"30000/1001\", \"start_time\": \"0.000000\", \"duration\": \"3.003000\", \"nb_frames\": \"90\", \"disposition\": { \"attached_pic\": 0 }";

    [Fact]
    public void A_reel_is_read()
    {
        var d = ReelViewDetails.Parse(Json(Reel, "\"codec_name\": \"aac\""));
        Assert.Equal((1080, 1920, 90), (d.Width, d.Height, d.Frames));
        Assert.Equal(("H.264", "AAC"), (d.Video, d.Audio));
        Assert.Equal(("9:16", "29.97", "0:03.0", "301 kbps"), (d.ShapeText(En), d.FpsText(En), d.LengthText(En), d.BitRateText(En)));
        Assert.True(d.IsReel && d.CanStep && d.AssumeHd && d.SquarePixels);
        Assert.False(d.Variable);
    }

    [Theory]
    [InlineData("\"side_data_list\": [ { \"side_data_type\": \"Display Matrix\", \"rotation\": 90 } ]")]
    [InlineData("\"side_data_list\": [ { \"rotation\": -90 } ]")]
    [InlineData("\"tags\": { \"rotate\": \"270\" }")]
    public void A_phone_video_on_its_side_counts_as_upright(string turned)
    {
        var d = ReelViewDetails.Parse(Json("\"width\": 1920, \"height\": 1080, " + turned));
        Assert.Equal((1080, 1920), (d.Width, d.Height));
        Assert.True(d.IsReel);
    }

    [Fact]
    public void Upside_down_stays_wide() =>
        Assert.Equal((1920, 1080), ReelViewDetails.Parse(Json("\"width\": 1920, \"height\": 1080, \"tags\": { \"rotate\": \"180\" }")) is var d ? (d.Width, d.Height) : default);

    [Fact]
    public void Pixels_that_are_not_square_change_the_shape_only()
    {
        var d = ReelViewDetails.Parse(Json("\"width\": 1440, \"height\": 1080, \"sample_aspect_ratio\": \"4:3\""));
        Assert.Equal((1440, "16:9", false), (d.Width, d.ShapeText(En), d.SquarePixels));
    }

    [Theory]
    [InlineData("30/1", "120/1", true)]
    [InlineData("25/1", "50/1", false)]      // interlaced
    [InlineData("24000/1001", "24000/1001", false)]
    public void An_uneven_frame_rate_is_noticed(string average, string real, bool variable) =>
        Assert.Equal(variable, ReelViewDetails.Parse(Json($"\"width\": 10, \"height\": 10, \"avg_frame_rate\": \"{average}\", \"r_frame_rate\": \"{real}\"")).Variable);

    [Theory]
    [InlineData("1080", "1350", "4:5")]
    [InlineData("1088", "1920", "9:16")]
    [InlineData("1998", "1080", "1.85:1")]
    [InlineData("1000", "2500", "1:2.5")]
    public void The_shape_has_a_name(string w, string h, string shape) => Assert.Equal(shape, ReelViewDetails.Parse(Json($"\"width\": {w}, \"height\": {h}")).ShapeText(En));

    [Fact]
    public void The_cover_picture_of_a_song_is_no_video() => Assert.Null(ReelViewDetails.Parse(Json("\"width\": 600, \"height\": 600, \"disposition\": { \"attached_pic\": 1 }")));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{ }")]
    [InlineData("{ \"streams\": 5 }")]
    [InlineData("{ \"streams\": [ 5 ] }")]
    [InlineData("{ \"streams\": [] }")]
    [InlineData(null)]
    public void Nonsense_gives_nothing(string json) => Assert.Null(ReelViewDetails.Parse(json));

    [Fact]
    public void Without_a_frame_rate_there_is_no_stepping() =>
        Assert.False(ReelViewDetails.Parse(Json("\"width\": 10, \"height\": 10, \"avg_frame_rate\": \"0/0\", \"r_frame_rate\": \"0/0\"")).CanStep);

    [Fact]
    public void Frames_are_counted_from_the_length_when_the_file_does_not_say() =>
        Assert.Equal(75, ReelViewDetails.Parse(Json("\"width\": 10, \"height\": 10, \"avg_frame_rate\": \"25/1\", \"duration\": \"3.0\"")).Frames);

    [Theory]
    [InlineData(29.97, 0)]
    [InlineData(23.976, 0.5)]
    [InlineData(60, 0.021)]
    [InlineData(25, 0)]
    public void Every_frame_is_found_again(double fps, double offset)
    {
        var d = new ReelViewDetails { Fps = fps, Offset = offset, Frames = 5000 };
        for (int n = 0; n < d.Frames; n++)
        {
            Assert.Equal(n, d.FrameAt(d.MiddleOf(n)));
            Assert.Equal(n, d.FrameAt(offset + n / fps));               // the very moment it starts
            double start = offset + n / fps, before = offset + (n - 1) / fps;
            Assert.True(d.SeekFor(n) <= start && (n == 0 || d.SeekFor(n) > before));   // ffmpeg takes the first that starts after it
        }
    }

    [Fact]
    public void Stepping_stops_at_both_ends()
    {
        var d = new ReelViewDetails { Fps = 25, Frames = 50 };
        Assert.Equal((0, 49, 49), (d.Clamp(-1), d.Clamp(50), d.FrameAt(99)));
    }

    [Theory]
    [InlineData(59.96, 1, "0:59.9")]
    [InlineData(14.6, 1, "0:14.6")]
    [InlineData(0, 1, "0:00.0")]
    [InlineData(3725.9, 0, "1:02:05")]
    public void Length_as_text(double seconds, int decimals, string text) => Assert.Equal(text, ReelViewDetails.Clock(seconds, decimals, En));

    // ---------------------------------------------------------------- loudness

    private static string Summary(string i, string peak) =>
        "    title           : Summary: my trip\n[Parsed_ebur128_0 @ 000001d4de9e1740] Summary:\n\n  Integrated loudness:\n    I:         " + i + " LUFS\n    Threshold: -31.1 LUFS\n\n" +
        "  Loudness range:\n    LRA:        20.0 LU\n    Threshold: -41.1 LUFS\n    LRA low:   -41.1 LUFS\n    LRA high:  -21.1 LUFS\n\n  True peak:\n    Peak:      " + peak + " dBFS\n";

    [Fact]
    public void Loudness_is_read() => Assert.Equal(new ReelViewLoudness(-21.1, -17.9), ReelViewLoudness.Parse(Summary("-21.1", "-17.9")));

    [Fact]
    public void Silence_is_told_apart() => Assert.True(ReelViewLoudness.Parse(Summary("-70.0", " -inf")).Value.Silent);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Summary: nothing")]
    public void No_summary_no_loudness(string log) => Assert.Null(ReelViewLoudness.Parse(log));

    // ---------------------------------------------------------------- arguments

    [Fact]
    public void A_file_name_is_one_argument_and_only_files_are_opened()
    {
        const string name = @"C:\my ""clips"" & 100%d\a b.mp4";
        var d = ReelViewDetails.Parse(Json(Reel));
        foreach (var args in new[] { ReelViewArgs.Probe(name), ReelViewArgs.Loudness(name), ReelViewArgs.Still(name, d, 3, 800, 600), ReelViewArgs.Save(name, d, 3, @"C:\out.png") })
        {
            Assert.Equal(name, args[args.IndexOf("-i") + 1]);
            Assert.Equal("file", args[args.IndexOf("-protocol_whitelist") + 1]);
        }
    }

    [Fact]
    public void Saving_never_overwrites_and_takes_the_name_as_it_is()
    {
        var args = ReelViewArgs.Save("in.mp4", new ReelViewDetails { Fps = 25, Frames = 50 }, 10, "100%d.png");
        Assert.Contains("-n", args);
        Assert.Equal("1", args[args.IndexOf("-update") + 1]);
        Assert.Equal("0.38", args[args.IndexOf("-ss") + 1]);
        Assert.Equal("100%d.png", args[^1]);
        Assert.DoesNotContain("-vf", args);
    }

    // ---------------------------------------------------------------- the safe area

    [Fact]
    public void The_picture_is_in_the_middle()
    {
        Assert.Equal(new ReelViewBox(350, 0, 900, 1600), ReelViewBox.Fit(9.0 / 16, 1600, 1600));
        Assert.Equal(new ReelViewBox(0, 350, 1600, 900), ReelViewBox.Fit(16.0 / 9, 1600, 1600));
        Assert.Equal(default, ReelViewBox.Fit(0, 100, 100));
        Assert.Equal(default, ReelViewBox.Fit(double.NaN, 100, 100));
    }

    [Fact]
    public void The_covered_parts_stay_on_the_picture_and_apart()
    {
        var picture = new ReelViewBox(100, 50, 1080, 1920);
        var parts = ReelViewSafeArea.Covered(picture);
        for (int i = 0; i < parts.Length; i++)
        {
            var a = parts[i];
            Assert.True(a.Width > 0 && a.Height > 0);
            Assert.True(a.X >= picture.X - 0.01 && a.Y >= picture.Y - 0.01 && a.Right <= picture.Right + 0.01 && a.Bottom <= picture.Bottom + 0.01);
            foreach (var b in parts.Skip(i + 1))
                Assert.True(Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) < 0.01 || Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) < 0.01);
        }
    }

    [Fact]
    public void Outline_and_covered_parts_fill_the_picture_together()
    {
        var picture = new ReelViewBox(0, 0, 1080, 1920);
        var c = ReelViewSafeArea.Outline(picture);
        double safe = 0;
        for (int i = 0; i < c.Length; i++) { var (a, b) = (c[i], c[(i + 1) % c.Length]); safe += (a.X * b.Y - b.X * a.Y) / 2; }
        Assert.Equal(1080 * 1920, safe + ReelViewSafeArea.Covered(picture).Sum(p => p.Width * p.Height), 3);
    }
}
