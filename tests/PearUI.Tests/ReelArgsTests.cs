using System.Text;
using PearUI.Actions;
using Xunit;

namespace PearUI.Tests;

public class ReelArgsTests
{
    private const string Nasty = "C:\\v\\-a 'b' & 100% $(x); c.mov";

    private static ReelClip Clip(int w = 1920, int h = 1080) => new()
    {
        Width = w, Height = h, Codec = "h264", PixelFormat = "yuv420p", FrameRate = "30/1", Fps = 30, Seconds = 10, VideoSeconds = 10,
        Primaries = "bt709", Transfer = "bt709", Matrix = "bt709", Range = "tv", HasSound = true, SoundCodec = "aac", SampleRate = 48000, Channels = 2, Stored = "same",
    };

    private static ReelClip Hdr => Clip() with { PixelFormat = "yuv420p10le", Primaries = "bt2020", Transfer = "smpte2084", Matrix = "bt2020nc" };
    private static string After(List<string> a, string option) => a[a.IndexOf(option) + 1];

    private static string Json(string video, string audio = null) =>
        "{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"h264\",\"width\":1920,\"height\":1080,\"pix_fmt\":\"yuv420p\",\"r_frame_rate\":\"30/1\",\"avg_frame_rate\":\"30/1\"" + video + "}"
        + (audio == null ? "" : ",{\"codec_type\":\"audio\",\"codec_name\":\"aac\"" + audio + "}") + "],\"format\":{\"duration\":\"4.5\"}}";

    // ---------------------------------------------------------------- what is in the file

    [Fact]
    public void Reads_a_plain_clip()
    {
        var c = ReelClip.Parse(Json(",\"color_space\":\"bt709\",\"color_range\":\"tv\",\"color_primaries\":\"unknown\"", ",\"sample_rate\":\"44100\",\"channels\":2"));
        Assert.Equal((1920, 1080, 0, 8), (c.ShownWidth, c.ShownHeight, c.Turn, c.Bits));
        Assert.Equal(("bt709", "tv", null, null), (c.Matrix, c.Range, c.Primaries, c.Transfer));
        Assert.Equal((true, 44100, 4.5), (c.HasSound, c.SampleRate, c.VideoSeconds));
        Assert.Equal(ReelProblem.None, c.Problem);
        Assert.False(c.TenBit);
    }

    [Theory]
    [InlineData(-90, 90)]
    [InlineData(90, 270)]
    [InlineData(180, 180)]
    [InlineData(-180, 180)]
    public void A_turned_clip_is_as_it_is_shown(int rotation, int turn)
    {
        var c = ReelClip.Parse(Json(",\"side_data_list\":[{\"side_data_type\":\"Display Matrix\",\"rotation\":" + rotation + "}]"));
        Assert.Equal(turn, c.Turn);
        Assert.Equal(turn == 180 ? (1920, 1080) : (1080, 1920), (c.ShownWidth, c.ShownHeight));
    }

    [Theory]
    [InlineData("yuv420p10le", null, "None", true)]
    [InlineData("p010le", null, "None", true)]
    [InlineData("yuv422p12le", null, "Deep", true)]
    [InlineData("gbrp", null, "Rgb", false)]
    [InlineData("yuva444p10le", null, "Transparent", true)]
    [InlineData("yuv420p10le", "{\"side_data_type\":\"DOVI configuration record\"}", "DolbyVision", true)]
    public void Knows_what_it_can_not_keep(string format, string side, string problem, bool tenBit)
    {
        var c = ReelClip.Parse(Json(side == null ? "" : ",\"side_data_list\":[" + side + "]").Replace("yuv420p\"", format + "\""));
        Assert.Equal(problem, c.Problem.ToString());
        Assert.Equal(tenBit, c.TenBit);
    }

    [Fact]
    public void A_phones_uneven_rate_becomes_a_usual_one()
    {
        var c = ReelClip.Parse(Json("").Replace("\"avg_frame_rate\":\"30/1\"", "\"avg_frame_rate\":\"295/10\""));
        Assert.True(c.Variable);
        Assert.Equal("30/1", c.FrameRate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("{\"streams\":[{\"codec_type\":\"audio\"}]}")]
    public void Anything_else_is_no_clip(string json) => Assert.Null(ReelClip.Parse(json));

    // ---------------------------------------------------------------- the crop

    [Theory]
    [InlineData(1920, 1080, 608, 1080, 656, 0)]
    [InlineData(3840, 2160, 1216, 2160, 1312, 0)]
    [InlineData(1080, 1080, 608, 1080, 236, 0)]
    [InlineData(1080, 2400, 1080, 1920, 0, 240)]
    [InlineData(1279, 719, 404, 718, 436, 0)]
    public void The_middle_in_9_16(int w, int h, int cw, int ch, int x, int y)
    {
        Assert.Equal((cw, ch, x, y), ReelArgs.Reel(w, h));
        Assert.True(cw % 2 == 0 && ch % 2 == 0 && x % 2 == 0 && y % 2 == 0 && x + cw <= w && y + ch <= h);
    }

    [Theory]
    [InlineData(1080, 1920)]
    [InlineData(608, 1080)]
    [InlineData(2160, 3840)]
    public void Nothing_to_crop(int w, int h) => Assert.Null(ReelArgs.Reel(w, h));

    [Fact]
    public void A_turned_clip_is_cropped_the_way_it_is_shown() => Assert.Null(ReelArgs.Reel(Clip() with { Turn = 90 }));

    // ---------------------------------------------------------------- the arguments

    [Fact]
    public void A_file_name_is_one_argument_whatever_is_in_it()
    {
        var loud = new ReelLoudness("-20.1", "-3.0", "5.0", "-30.2", "0.1");
        foreach (var a in new[] { ReelArgs.Crop(Nasty, Clip(), "C:\\o.mp4"), ReelArgs.Trim(Nasty, Clip(), 1, 2, "C:\\o.mp4"), ReelArgs.SetLoudness(Nasty, Clip(), loud, "C:\\o.mp4"),
                                  ReelArgs.Measure(Nasty), ReelArgs.Tile(Nasty, Clip(), 1, 320), ReelArgs.Join(new[] { (Nasty, Clip()), (Nasty, Clip()) }, "C:\\o.mp4") })
        {
            Assert.Equal(Nasty, After(a, "-i"));
            Assert.All(a.Where(x => x.Contains("$(x)")), x => Assert.Equal(Nasty, x));
            Assert.Contains("-n", a);
            Assert.DoesNotContain("-y", a);
            Assert.Equal("file", After(a, "-protocol_whitelist"));
        }
    }

    [Fact]
    public void Colours_go_with_the_picture()
    {
        foreach (var a in new[] { ReelArgs.Crop("a.mov", Hdr, "o.mp4"), ReelArgs.Trim("a.mov", Hdr, 0, 1, "o.mp4"), ReelArgs.Join(new[] { ("a.mov", Hdr), ("b.mov", Hdr) }, "o.mp4") })
        {
            Assert.Equal("libx265", After(a, "-c:v"));
            Assert.Equal("yuv420p10le", After(a, "-pix_fmt"));
            Assert.Equal(("bt2020", "smpte2084", "bt2020nc", "tv"), (After(a, "-color_primaries"), After(a, "-color_trc"), After(a, "-colorspace"), After(a, "-color_range")));
            Assert.Contains(a, x => x.Contains("setparams=range=tv:color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc"));
        }
        var plain = ReelArgs.Crop("a.mov", Clip() with { Primaries = null, Transfer = null, Matrix = null, Range = null }, "o.mp4");
        Assert.Equal("libx264", After(plain, "-c:v"));
        Assert.DoesNotContain("-colorspace", plain);   // nothing is made up
        Assert.DoesNotContain(plain, x => x.Contains("setparams"));
    }

    [Fact]
    public void Loudness_leaves_the_picture_alone()
    {
        var a = ReelArgs.SetLoudness("a.mov", Clip() with { SampleRate = 96000 }, new("-20.1", "-3.0", "5.0", "-30.2", "0.1"), "o.mov");
        Assert.Equal("copy", After(a, "-c:v"));
        Assert.DoesNotContain("-vf", a);
        Assert.Equal("48000", After(a, "-ar"));
        Assert.Contains("I=-14:", After(a, "-af"));
        Assert.Contains("measured_I=-20.1:measured_TP=-3.0:measured_LRA=5.0:measured_thresh=-30.2:offset=0.1:linear=true", After(a, "-af"));
        Assert.StartsWith("volume=-20dB,loudnorm=I=-14:TP=-1.5:LRA=11:measured_I=-17.15:measured_TP=-12:", After(ReelArgs.SetLoudness("a.mov", Clip(), new("2.85", "8", "0", "-7.15", "0"), "o.mov"), "-af"));
        Assert.Equal("libopus", After(ReelArgs.SetLoudness("a.webm", Clip(), new("-20", "-3", "5", "-30", "0"), "o.webm"), "-c:a"));
        Assert.Equal((".mov", ".mkv", ".mkv"), (ReelArgs.CopyExtension("a.MOV"), ReelArgs.CopyExtension("a.avi"), ReelArgs.CopyExtension("a.mts")));
    }

    [Fact]
    public void Reads_the_first_pass()
    {
        const string log = "[Parsed_loudnorm_0 @ 1]\n{\n\t\"input_i\" : \"-21.75\",\n\t\"input_tp\" : \"-18.05\",\n\t\"input_lra\" : \"1.10\",\n\t\"input_thresh\" : \"-31.75\",\n\t\"normalization_type\" : \"dynamic\",\n\t\"target_offset\" : \"0.04\"\n}\nlast line";
        var l = ReelLoudness.Parse(log);
        Assert.Equal(new ReelLoudness("-21.75", "-18.05", "1.10", "-31.75", "0.04"), l);
        Assert.False(l.Silent || l.IsRight);
        Assert.True((l with { I = "-inf", Tp = "-inf" }).Silent);
        Assert.True((l with { I = "-14.10", Tp = "-1.20" }).IsRight);
        Assert.False((l with { I = "-14.10", Tp = "0.40" }).IsRight);
        Assert.Null(ReelLoudness.Parse("nothing"));
        Assert.Null(ReelLoudness.Parse(log.Replace("-21.75", "1:print_format=x")));   // only numbers go back into the filter
    }

    [Fact]
    public void Trim_starts_just_before_the_frame()
    {
        var a = ReelArgs.Trim("a.mp4", Clip(), 2, 1.5, "o.mp4");
        Assert.True(a.IndexOf("-ss") < a.IndexOf("-i"));
        Assert.Equal(("1.999", "1.5"), (After(a, "-ss"), After(a, "-t")));
        // Files without an index are read on from somewhat earlier.
        a = ReelArgs.Trim("a.mts", Clip(), 12, 1.5, "o.mp4");
        Assert.Equal("6.999", After(a, "-ss"));
        Assert.Equal("5", a[a.LastIndexOf("-ss") + 1]);
        Assert.True(a.LastIndexOf("-ss") > a.IndexOf("-i"));
        Assert.Equal(1, ReelArgs.Trim("a.mts", Clip(), 0, 1.5, "o.mp4").Count(x => x == "-ss"));
    }

    // ---------------------------------------------------------------- joining

    [Fact]
    public void Quotes_in_the_list_are_safe()
    {
        string list = Encoding.UTF8.GetString(ReelArgs.ConcatList(new[] { "C:\\v\\it's 'q'.mp4", "C:\\v\\-b.mp4" }));
        Assert.Equal("ffconcat version 1.0\nfile 'file:C:/v/it'\\''s '\\''q'\\''.mp4'\nfile 'file:C:/v/-b.mp4'\n", list);
    }

    [Fact]
    public void Only_clips_that_are_alike_are_copied()
    {
        var a = ("C:\\a.mp4", Clip());
        Assert.True(ReelArgs.CanCopy(new[] { a, ("C:\\b.MP4", Clip()) }));
        Assert.False(ReelArgs.CanCopy(new[] { a, ("C:\\b.mp4", Clip() with { Stored = "other" }) }));
        Assert.False(ReelArgs.CanCopy(new[] { a, ("C:\\b.mov", Clip()) }));
        Assert.False(ReelArgs.CanCopy(new[] { ("C:\\a.mts", Clip()), ("C:\\b.mts", Clip()) }));
        Assert.NotEqual(ReelClip.Parse(Json(",\"extradata_hash\":\"MD5:1\"")).Stored, ReelClip.Parse(Json(",\"extradata_hash\":\"MD5:2\"")).Stored);
        Assert.NotEqual(ReelClip.Parse(Json("")).Stored, ReelClip.Parse(Json("", "")).Stored);
    }

    [Fact]
    public void Clips_get_the_shape_of_the_first_and_silence_where_there_is_none()
    {
        var a = ReelArgs.Join(new[] { ("a.mp4", Clip()), ("b.mp4", Clip(1080, 1920) with { HasSound = false }) }, "o.mp4");
        string graph = After(a, "-filter_complex");
        Assert.Contains("[0:V:0]setsar=1,fps=30/1", graph);
        Assert.Contains("[1:V:0]scale=1920:1080:force_original_aspect_ratio=decrease", graph);
        Assert.Contains("pad=1920:1080", graph);
        Assert.Contains("anullsrc", graph);
        Assert.EndsWith("[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]", graph);
        var silent = Clip() with { HasSound = false };
        Assert.EndsWith("concat=n=2:v=1:a=0[v]", After(ReelArgs.Join(new[] { ("a.mp4", silent), ("b.mp4", silent) }, "o.mp4"), "-filter_complex"));
    }

    [Fact]
    public void Colours_that_differ_are_told_apart()
    {
        Assert.Equal(Clip().Colours, (Clip() with { Primaries = null, Transfer = null, Matrix = null, Range = null }).Colours);   // HD that says nothing is taken for this
        Assert.NotEqual(Clip().Colours, Hdr.Colours);
        Assert.NotEqual(Clip().Colours, (Clip() with { Range = "pc" }).Colours);
        Assert.NotEqual(Clip().Colours, Clip(720, 576) with { Matrix = null, Primaries = null, Transfer = null } is var sd ? sd.Colours : null);
        Assert.NotEqual(Hdr.Colours, (Hdr with { Transfer = "arib-std-b67" }).Colours);
    }

    [Fact]
    public void Looks_whether_the_colours_were_kept()
    {
        Assert.True(ReelArgs.Kept(Hdr, Hdr, true, 1920, 1080));
        Assert.False(ReelArgs.Kept(Hdr, Hdr with { PixelFormat = "yuv420p" }, true, 1920, 1080));
        Assert.False(ReelArgs.Kept(Hdr, Hdr with { Transfer = null }, true, 1920, 1080));
        Assert.False(ReelArgs.Kept(Clip(), Clip() with { Range = "pc" }, false, 1920, 1080));
        Assert.False(ReelArgs.Kept(Clip(), null, false, 1920, 1080));
    }

    // ---------------------------------------------------------------- contact sheet and handles

    [Fact]
    public void The_sheet_goes_over_the_whole_clip()
    {
        Assert.Equal(new[] { 1.0, 3, 5, 7 }, ReelArgs.Moments(8, 4));
        Assert.Equal(new[] { 0.0 }, ReelArgs.Moments(0, 20));
        Assert.Contains(ReelArgs.Sheet(18, 6, "100%d.jpg"), x => x.StartsWith("tile=6x3:"));
        Assert.Contains(ReelArgs.Sheet(5, 4, "o.jpg"), x => x.StartsWith("tile=4x2:"));
        Assert.Equal("1", After(ReelArgs.Sheet(5, 4, "100%d.jpg"), "-update"));
        Assert.Contains("tonemap", After(ReelArgs.Tile("a.mp4", Hdr, 1, 320), "-vf"));
        Assert.DoesNotContain("tonemap", After(ReelArgs.Tile("a.mp4", Clip(), 1, 320), "-vf"));
    }

    [Fact]
    public void The_two_ends_never_pass_each_other()
    {
        var t = new ReelTrim(100, 25, 0.5);
        Assert.True(t.Whole);
        Assert.Equal((0.5, 4.0), (t.From, t.Length));
        Assert.Equal(25, t.Move(true, 25));
        Assert.Equal(49, t.Move(false, 49));
        Assert.Equal((1.5, 1.0), (t.From, t.Length));
        Assert.Equal(49, t.Move(true, 80));
        Assert.Equal(1 / 25.0, t.Length, 6);
        Assert.Equal(49, t.Move(false, -5));
        Assert.True(t.NearerFirst(10));
        Assert.False(t.NearerFirst(90));
    }

    [Fact]
    public void A_place_on_the_bar_and_a_frame_belong_together()
    {
        var t = new ReelTrim(100, 25, 0);
        t.Move(true, 30);
        t.Move(false, 59);
        Assert.Equal(30, t.FrameAt(t.FirstPlace, true));
        Assert.Equal(59, t.FrameAt(t.LastPlace, false));
        Assert.Equal((0, 99), (t.FrameAt(-1, true), t.FrameAt(2, false)));
    }
}
