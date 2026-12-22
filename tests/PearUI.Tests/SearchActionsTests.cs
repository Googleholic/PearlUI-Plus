using System.Buffers.Binary;
using System.Text;
using PearUI.Actions;
using Xunit;

namespace PearUI.Tests;

public class FreeNameTests
{
    private static Func<string, bool> Taken(params string[] names) => p => names.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Takes_the_first_name_that_is_free()
    {
        Assert.Equal(@"C:\x\a.jpg", FreeName.In(@"C:\x", "a", ".jpg", Taken()));
        Assert.Equal(@"C:\x\a 3.jpg", FreeName.In(@"C:\x", "a", ".jpg", Taken("a.jpg", "A 2.jpg")));
    }

    [Fact]
    public void Never_gives_the_original_back()
    {
        Assert.Equal(@"C:\x\my.photo 2.jpg", FreeName.Beside(@"C:\x\my.photo.jpg", null, ".jpg", Taken("my.photo.jpg")));
        Assert.Equal(@"C:\x\my.photo 2048.jpg", FreeName.Beside(@"C:\x\my.photo.jpg", "2048", ".jpg", Taken("my.photo.jpg")));
    }

    [Fact]
    public void The_part_file_is_beside_the_result_and_keeps_the_extension()
    {
        string part = FreeName.Part(@"C:\x\clip.mp4");
        Assert.Equal(@"C:\x", Path.GetDirectoryName(part));
        Assert.Equal(".mp4", Path.GetExtension(part));
        Assert.NotEqual(@"C:\x\clip.mp4", part);
    }

    [Theory]
    [InlineData("Invoices", "Invoices")]
    [InlineData("a/b: c?", "a-b- c-")]
    [InlineData(@"..\..\x", @"..-..-x")]
    [InlineData("end. ", "end")]
    [InlineData("con", "_con")]
    [InlineData("com1.txt", "_com1.txt")]
    [InlineData("..", null)]
    [InlineData("   ", null)]
    public void Cleans_typed_names(string typed, string expected) => Assert.Equal(expected, FreeName.Clean(typed));

    [Fact]
    public void Sorts_numbers_as_numbers()
    {
        var names = new List<string> { "scan 10.jpg", "Scan 2.jpg", "scan 1.jpg", "scan 02b.jpg" };
        names.Sort(FreeName.NaturalCompare);
        Assert.Equal(new[] { "scan 1.jpg", "Scan 2.jpg", "scan 02b.jpg", "scan 10.jpg" }, names);
    }
}

public class ActionQueryTests
{
    private static readonly ActionQuery.Words Resize = new("Resize", "resize scale shrink", "photo photos picture image");
    private static readonly ActionQuery.Words Mp4 = new("Convert to MP4", "convert mp4", "video clip");

    [Theory]
    [InlineData("resize", null)]
    [InlineData("resize photo", null)]
    [InlineData("resize ph", null)]
    [InlineData("resize 1600", 1600)]
    [InlineData("resize photo to 1600px", 1600)]
    [InlineData("Resize These Photos 800", 800)]
    public void Finds_an_action_and_its_value(string typed, int? value)
    {
        Assert.True(ActionQuery.Match(Resize, typed, true, out int? v) > 0);
        Assert.Equal(value, v);
    }

    [Theory]
    [InlineData("photo")]          // a thing, not something to do
    [InlineData("re")]
    [InlineData("resize 5")]       // not a size
    [InlineData("resize banana")]
    [InlineData("1600")]
    [InlineData("")]
    public void Leaves_other_searches_alone(string typed) => Assert.Equal(0, ActionQuery.Match(Resize, typed, true, out _));

    [Fact]
    public void Understands_convert_to_mp4()
    {
        Assert.Equal(95, ActionQuery.Match(Mp4, "convert to mp4", false, out _));
        Assert.True(ActionQuery.Match(Mp4, "convert video to mp4", false, out _) > 0);
        Assert.True(ActionQuery.Match(Mp4, "mp4", false, out _) > 0);
        Assert.Equal(0, ActionQuery.Match(Mp4, "convert to mp3", false, out _));
    }

    [Fact]
    public void Stays_below_an_app_that_starts_with_the_same_word()
    {
        // SearchProviders gives an app 110 less a little for a long name when its name starts with the query, 90 when a later word does.
        foreach (string typed in new[] { "con", "convert", "res", "resize", "mp4", "resize photo" })
            Assert.True(Math.Max(ActionQuery.Match(Mp4, typed, false, out _), ActionQuery.Match(Resize, typed, true, out _)) <= 95);
        Assert.True(ActionQuery.Match(Resize, "res", true, out _) < 85);
    }

    [Theory]
    [InlineData("10", 600, "")]
    [InlineData("10 min", 600, "")]
    [InlineData("10 min tea", 600, "tea")]
    [InlineData("10 tea", 600, "tea")]
    [InlineData("1h 30m", 5400, "")]
    [InlineData("1h30", 5400, "")]
    [InlineData("90 sec for eggs", 90, "eggs")]
    [InlineData("1.5 hours", 5400, "")]
    [InlineData("45s", 45, "")]
    public void Reads_durations(string typed, int seconds, string label)
    {
        Assert.True(ActionQuery.Duration(typed, out var t, out string l));
        Assert.Equal(seconds, t.TotalSeconds);
        Assert.Equal(label, l);
    }

    [Theory]
    [InlineData("")]
    [InlineData("tea")]
    [InlineData("0")]
    [InlineData("500 h")]
    public void Refuses_what_is_no_duration(string typed) => Assert.False(ActionQuery.Duration(typed, out _, out _));

    [Fact]
    public void Splits_the_word_from_what_follows()
    {
        Assert.Equal("chrome", ActionQuery.After("quit chrome", "quit"));
        Assert.Equal("", ActionQuery.After("EM", "em"));
        Assert.Null(ActionQuery.After("emacs", "em"));
        Assert.Null(ActionQuery.After("anything", ""));
    }
}

public class UnitsTests
{
    [Theory]
    [InlineData("10 km to miles", "6.2137 mi")]
    [InlineData("10 in to cm", "25.4 cm")]
    [InlineData("5 ft in in", "60 in")]
    [InlineData("72f to c", "22.2222 °C")]
    [InlineData("-40 c in f", "-40 °F")]
    [InlineData("0 k to c", "-273.15 °C")]
    [InlineData("1,500 m to km", "1.5 km")]
    [InlineData("100 km/h in mph", "62.1371 mph")]
    [InlineData("1 gb = mb", "1,000 MB")]
    [InlineData("2 hectares to acres", "4.9421 acres")]
    public void Converts(string typed, string answer)
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(answer, Units.Convert(typed)?.Answer);
    }

    [Theory]
    [InlineData("10 km to kg")]
    [InlineData("10 usd to aud")]
    [InlineData("10 km")]
    [InlineData("7 zip to x")]
    [InlineData("3 to 5")]
    public void Leaves_the_rest(string typed) => Assert.Null(Units.Convert(typed));
}

public class FfmpegArgsTests
{
    private const string Nasty = "C:\\v\\a \"b\" & del *.* %PATH% $(x); 'c'.mov";

    [Fact]
    public void A_file_name_is_one_argument_whatever_is_in_it()
    {
        foreach (MediaJob job in Enum.GetValues<MediaJob>())
        {
            var a = FfmpegArgs.For(job, Nasty, "C:\\v\\out" + FfmpegArgs.Extension(job));
            Assert.Equal(Nasty, a[a.IndexOf("-i") + 1]);
            Assert.Single(a, x => x.Contains("PATH"));
            Assert.Equal("C:\\v\\out" + FfmpegArgs.Extension(job), a[^1]);
            Assert.Contains("-n", a);              // never overwrites
            Assert.DoesNotContain("-y", a);
            Assert.Contains("-nostdin", a);
        }
    }

    [Fact]
    public void Mp4_plays_everywhere()
    {
        var a = FfmpegArgs.For(MediaJob.Mp4, "C:\\a.mov", "C:\\a.mp4");
        Assert.Equal("libx264", a[a.IndexOf("-c:v") + 1]);
        Assert.Equal("yuv420p", a[a.IndexOf("-pix_fmt") + 1]);
    }

    [Fact]
    public void Reads_the_progress()
    {
        Assert.Equal(62.5, FfmpegArgs.Duration("  Duration: 00:01:02.50, start: 0.000000, bitrate: 5 kb/s"));
        Assert.Null(FfmpegArgs.Duration("  Duration: N/A, bitrate: N/A"));
        Assert.Equal(1.5, FfmpegArgs.Position("out_time_us=1500000"));
        Assert.Null(FfmpegArgs.Position("out_time_us=N/A"));
        Assert.Null(FfmpegArgs.Position("frame=12"));
    }
}

public class ActionTemplateTests
{
    [Theory]
    [InlineData("https://www.google.com/search?q={query}", "a&b #c", "https://www.google.com/search?q=a%26b%20%23c")]
    [InlineData("example.com/{QUERY}", "x/../y", "https://example.com/x%2F..%2Fy")]
    [InlineData("file:///C:/{query}", "x", null)]
    [InlineData("javascript:alert({query})", "1", null)]
    [InlineData("", "x", null)]
    public void Web_addresses(string template, string typed, string url) => Assert.Equal(url, ActionTemplate.WebUrl(template, typed));

    [Theory]
    [InlineData("{query}", "", "joe@x.com", "mailto:joe@x.com")]
    [InlineData("{query}", "", "", "mailto:")]
    [InlineData("joe@x.com", "About {query}", "the job & more", "mailto:joe@x.com?subject=About%20the%20job%20%26%20more")]
    [InlineData("{query}", "", "a@b.c?bcc=evil@x.y&body=hi", "mailto:a@b.c%3Fbcc%3Devil@x.y%26body%3Dhi")]
    public void Emails(string to, string subject, string typed, string url) => Assert.Equal(url, ActionTemplate.MailTo(to, subject, typed));

    [Fact]
    public void Typed_text_stays_one_argument_of_a_command()
    {
        Assert.Equal(new[] { @"C:\My Tools\x.exe", "--find", "a\" & del *" }, ActionTemplate.Command("\"C:\\My Tools\\x.exe\" --find \"{query}\"", "a\" & del *\n"));
        Assert.Null(ActionTemplate.Command("{query} /x", "format"));
        Assert.Null(ActionTemplate.Command("  ", "x"));
    }

    [Theory]
    [InlineData("grep {query} /var/log/syslog", "a'; rm -rf /; '", @"grep 'a'\''; rm -rf /; '\''' /var/log/syslog")]
    [InlineData("grep '{query}' x", "a b", "grep 'a b' x")]
    [InlineData("grep \"{query}\" x", "$(reboot)", "grep '$(reboot)' x")]
    [InlineData("echo it\\'s {query}", "x", "echo it\\'s 'x'")]
    [InlineData("sudo reboot", "ignored", "sudo reboot")]
    public void Typed_text_is_quoted_for_the_server(string template, string typed, string line) => Assert.Equal(line, ActionTemplate.Remote(template, typed));

    [Theory]
    [InlineData("grep \"a {query}\" x")]
    [InlineData("sh -c 'echo {query}'")]
    [InlineData("echo `cat {query}`")]
    [InlineData("echo \\{query}")]
    [InlineData("a\nb")]
    [InlineData("")]
    public void A_place_no_quoting_is_safe_in_is_refused(string template) => Assert.Null(ActionTemplate.Remote(template, "x"));

    [Theory]
    [InlineData("server", true)]
    [InlineData("root@10.0.0.1", true)]
    [InlineData("-oProxyCommand=calc", false)]
    [InlineData("a b", false)]
    [InlineData("a;b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Hosts(string host, bool ok) => Assert.Equal(ok, ActionTemplate.IsHost(host));

    [Theory]
    [InlineData("sudo reboot", true)]
    [InlineData("systemctl restart nginx", true)]
    [InlineData("rm -rf /tmp/x", true)]
    [InlineData("docker compose down", true)]
    [InlineData("df -h", false)]
    [InlineData("uptime", false)]
    public void What_restarts_or_deletes_always_asks(string command, bool asks) =>
        Assert.Equal(asks, ActionTemplate.AsksFirst(new UserAction { Name = "x", Kind = UserActionKind.Server, Target = command, Ask = false }));

    [Fact]
    public void Quotes_for_both_shells()
    {
        Assert.Equal(@"'ssh' '-t' 'server' 'echo '\''hi'\'''", ActionTemplate.Line(new[] { "ssh", "-t", "server", "echo 'hi'" }, posix: true));
        Assert.Equal("& 'ssh' 'say \\\"it''s\\\"'", ActionTemplate.Line(new[] { "ssh", "say \"it's\"" }, posix: false));
    }
}

public class PhotoLocationTests
{
    /// <summary>A TIFF block with a camera name and a GPS directory, in either byte order.</summary>
    private static byte[] Exif(bool little)
    {
        var b = new byte[160];
        (little ? "II*\0"u8 : "MM\0*"u8).CopyTo(b);
        void U16(int at, int v) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), (ushort)v); else BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(at), (ushort)v); }
        void U32(int at, int v) { if (little) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at), v); else BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(at), v); }
        void Entry(int at, int tag, int type, int count, int value) { U16(at, tag); U16(at + 2, type); U32(at + 4, count); U32(at + 8, value); }
        U32(4, 8);
        U16(8, 2);
        Entry(10, 0x0110, 2, 6, 40);
        Entry(22, 0x8825, 4, 1, 60);
        "CAMERA"u8.CopyTo(b.AsSpan(40));
        U16(60, 1);
        Entry(62, 2, 5, 3, 100);       // latitude: three fractions, stored further on
        for (int i = 100; i < 124; i++) b[i] = 0x5A;
        return b;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Blanks_the_position_and_nothing_else(bool little)
    {
        var tiff = Exif(little);
        byte[] before = "xx"u8.ToArray().Concat("Exif\0\0"u8.ToArray()).Concat(tiff).ToArray(), file = before.ToArray();
        Assert.Equal(1, PhotoLocation.Strip(file));
        Assert.Equal(before.Length, file.Length);
        Assert.DoesNotContain((byte)0x5A, file);
        Assert.Contains("CAMERA", Encoding.Latin1.GetString(file));
        Assert.Equal(before[..68], file[..68]);
        Assert.Equal(0, PhotoLocation.Strip(file));   // nothing left the second time
    }

    [Fact]
    public void Blanks_the_xml_description_too()
    {
        var file = Encoding.UTF8.GetBytes("é<x:xmpmeta><a exif:GPSLatitude=\"37,48.5S\" b=\"é\"><exif:GPSLongitude>144,5E</exif:GPSLongitude><t>keep</t></a></x:xmpmeta> GPSLatitude=\"x\"");
        int length = file.Length;
        Assert.Equal(2, PhotoLocation.Strip(file));
        string s = Encoding.UTF8.GetString(file);
        Assert.Equal(length, file.Length);
        Assert.DoesNotContain("37,48", s);
        Assert.DoesNotContain("144,5E", s);
        Assert.Contains("b=\"é\"", s);
        Assert.Contains("<t>keep</t>", s);
    }

    [Fact]
    public void Broken_data_does_no_harm()
    {
        var random = new Random(1);
        for (int i = 0; i < 2000; i++)
        {
            var b = new byte[80];
            random.NextBytes(b);
            "Exif\0\0II*\0"u8.CopyTo(b.AsSpan(3));
            var error = Record.Exception(() => PhotoLocation.Strip(b));
            Assert.True(error == null, $"file {i}: {error}");
        }
    }
}

public class PdfWriterTests
{
    [Fact]
    public void Every_entry_in_the_table_points_at_its_object()
    {
        var m = new MemoryStream();
        var pdf = new PdfWriter(m);
        pdf.AddPage(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, 4000, 3000);
        pdf.AddPage(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, 30, 40, gray: true);
        pdf.Finish();
        string s = Encoding.Latin1.GetString(m.ToArray());
        int table = int.Parse(s.Split("startxref\n")[1].Split('\n')[0]);
        Assert.StartsWith("xref\n0 9\n", s[table..]);
        var rows = s[table..].Split('\n').Skip(3).Take(8).ToArray();
        for (int i = 0; i < rows.Length; i++) Assert.StartsWith($"{i + 1} 0 obj", s[int.Parse(rows[i][..10])..]);
        Assert.Contains("/MediaBox[0 0 842 631.5]", s);
        Assert.Contains("/Count 2", s);
    }

    [Fact]
    public void Reads_the_size_of_a_jpeg()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0x0B, 0xB8, 0x0F, 0xA0, 3, 0, 0, 0 };
        Assert.Equal((4000, 3000, 3), PdfWriter.JpegSize(jpeg));
        Assert.Null(PdfWriter.JpegSize("nope, not one"u8));
    }
}

public class SearchMergeTests
{
    [Fact]
    public void NothingThatWasThereIsLostOrMoved_AndItWinsATie()
    {
        var list = new List<(string Name, double Score)> { ("app", 110), ("tie", 95), ("later", 90), ("loose", 25) };
        ActionQuery.Merge(list, new (string Name, double Score)[] { ("resize", 95.0), ("quick key", 300.0), ("weak", 10.0) }, x => x.Score);
        Assert.Equal(new[] { "quick key", "app", "tie", "resize", "later", "loose", "weak" }, list.Select(x => x.Name));
    }

    [Theory]
    [InlineData(@"C:\tools\go.bat")]
    [InlineData(@"C:\tools\go.CMD")]
    public void BatchFilesGetNothingCmdWouldActOn(string program) =>
        Assert.Equal(new[] { program, "a calc b" }, ActionTemplate.Command(program + " {query}", "a\"&<>|^%! calc b"));

    [Fact]
    public void SymbolsAreFoundByNameAndByWhatPeopleCallThem()
    {
        Assert.Equal("\u2764\uFE0F", Symbols.Find("heart", true, 8)[0].Text);
        Assert.Contains(Symbols.Find("thumbs", true, 8), s => s.Text == "\U0001F44D");
        Assert.Contains(Symbols.Find("tick", true, 8), s => s.Text == "\u2705");
        Assert.False(Symbols.Find("arrow", false, 8)[0].Emoji);
        Assert.Contains(Symbols.Find("right arrow", false, 8), s => s.Text == "\u2192");
        Assert.Empty(Symbols.Find("", true, 8));
    }
}

public class TypedTextInShellsTests
{
    [Theory]
    [InlineData("cmd /c start {query}")]
    [InlineData("CMD.EXE /c echo {Query}")]
    [InlineData("\"C:\\Windows\\System32\\cmd.exe\" /k \"dir {query}\"")]
    [InlineData("C:/Windows/System32/cmd /c {query}")]
    [InlineData("powershell -Command Start-Process {query}")]
    [InlineData("\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -c {query}")]
    [InlineData("wscript x.vbs {query}")]
    [InlineData("cscript //nologo x.vbs \"{query}\"")]
    [InlineData("mshta {query}")]
    [InlineData("\"C:\\Program Files\\Git\\bin\\bash.exe\" -c {query}")]
    [InlineData("sh -c {query}")]
    [InlineData("wsl {query}")]
    [InlineData("wt new-tab cmd /k {query}")]
    [InlineData("conhost.exe powershell {query}")]
    [InlineData("forfiles /c \"cmd /c echo {query}\"")]
    [InlineData("ssh server {query}")]
    [InlineData("start {query}")]
    [InlineData("python -c {query}")]
    [InlineData("py -3 -c\"print({query})\"")]
    [InlineData("node --eval {query}")]
    [InlineData("perl -ne {query}")]
    public void Are_refused(string template)
    {
        Assert.True(ActionTemplate.ReadsTypedText(template));
        Assert.Null(ActionTemplate.Command(template, "a&calc"));
    }

    [Fact]
    public void A_shell_found_through_a_variable_is_refused() => Assert.True(ActionTemplate.ReadsTypedText("%ComSpec% /c echo {query}"));

    [Theory]
    [InlineData("sudo bash -c {query}")]
    [InlineData("eval {query}")]
    [InlineData("ssh other {query}")]
    [InlineData("sudo watch {query}")]
    [InlineData("echo {query} | sh")]
    public void Are_refused_on_a_server_too(string template) => Assert.Null(ActionTemplate.Remote(template, "x"));

    [Theory]
    [InlineData("cmd /c dir")]
    [InlineData("notepad {query}")]
    [InlineData("\"C:\\cmd\\tool.exe\" --find {query}")]
    [InlineData("python C:\\tools\\find.py {query}")]
    [InlineData("docker start {query}")]
    [InlineData("sudo systemctl restart {query}")]
    [InlineData("grep -r {query} /var/log")]
    public void Others_still_work(string template)
    {
        Assert.False(ActionTemplate.ReadsTypedText(template));
        Assert.NotNull(ActionTemplate.Remote(template, "x"));
    }
}

public sealed class PartLogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pear-parts").FullName;
    private string Log => Path.Combine(_dir, "data", "parts.txt");
    private string Make(string name) { string p = Path.Combine(_dir, name); File.WriteAllText(p, "x"); return p; }
    public void Dispose() => TestFolder.Delete(_dir);

    [Fact]
    public void Names_for_unfinished_files_are_recognised()
    {
        Assert.True(FreeName.IsPart(FreeName.Part(@"C:\a\Holiday 2048.jpg")));
        foreach (string no in new[] { @"C:\a\x.jpg", @"C:\a\x.part-12345.jpg", @"C:\a\x.part-12345g.jpg", @"C:\a\.part-123456.jpg", @"C:\a\x.part-123456", @"C:\a\x.part-123456.jpg.bak" }) Assert.False(FreeName.IsPart(no));
    }

    [Fact]
    public void The_next_start_removes_what_was_recorded_and_nothing_else()
    {
        string left = Make("a.part-0123ab.mp4"), other = Make("b.part-0123ab.mp4"), original = Make("a.mov");
        new PartLog(Log).Add(left);
        File.AppendAllLines(Log, new[] { original, "c.part-0123ab.mp4", _dir + @"\data\..\b.part-0123ab.mp4", "", "*" });
        new PartLog(Log).Sweep();
        Assert.False(File.Exists(left));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(original));
        Assert.False(File.Exists(Log));
    }

    [Fact]
    public void A_job_at_work_is_left_alone_and_a_finished_one_is_forgotten()
    {
        var log = new PartLog(Log);
        string now = Make("a.part-0123ab.mp4"), done = Make("b.part-0123ab.mp4");
        log.Add(now);
        log.Add(done);
        log.Remove(done);
        log.Sweep();
        Assert.True(File.Exists(now));
        Assert.Equal(new[] { now }, File.ReadAllLines(Log));
        log.Remove(now);
        Assert.False(File.Exists(Log));
    }

    [Fact]
    public void One_that_is_in_use_is_tried_again_next_time()
    {
        string p = Make("a.part-0123ab.mp4");
        new PartLog(Log).Add(p);
        using (File.Open(p, FileMode.Open, FileAccess.Read, FileShare.None)) new PartLog(Log).Sweep();
        Assert.Equal(new[] { p }, File.ReadAllLines(Log));
        new PartLog(Log).Sweep();
        Assert.False(File.Exists(p));
    }
}
