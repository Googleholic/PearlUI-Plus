using System.Globalization;
using System.Text.Json;
using PearUI.Actions;
using PearUI.Launcher;
using Xunit;

namespace PearUI.Tests;

/// <summary>Percentages, GST, dates and clocks, always from the same moment: Tuesday 22 December 2026, 10:30 in Sydney.</summary>
public class AnswersTests
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-AU");
    private static List<Answer> Ask(string q, string country = "AU") => new Answers(new DateTime(2026, 12, 22, 10, 30, 0), TimeZoneInfo.FindSystemTimeZoneById("Australia/Sydney"), country, Culture).For(q);
    private static string Title(Answer a) => string.Format(Culture, a.Title, a.TitleWith);
    private static string About(Answer a) => string.Format(Culture, a.About, a.AboutWith);

    [Theory]
    [InlineData("15% of 240", "36")]
    [InlineData("12.5 % of $1,000", "125")]
    [InlineData("240 + 10%", "264")]
    [InlineData("240-10%", "216")]
    public void Percentages(string q, string answer) => Assert.Equal(answer, Assert.Single(Ask(q)).Copy);

    [Theory]
    [InlineData("gst 1100", "1,210.00", "1,000.00")]
    [InlineData("1100 gst", "1,210.00", "1,000.00")]
    [InlineData("1100 ex gst", "1,210.00", null)]
    [InlineData("$1,100 + GST", "1,210.00", null)]
    [InlineData("1100 inc gst", "1,000.00", null)]
    [InlineData("1100 less gst", "1,000.00", null)]
    [InlineData("vat 20% 120", "144.00", "100.00")]
    [InlineData("gst 99.95", "109.95", "90.86")]
    public void Gst(string q, string first, string second) => Assert.Equal(second == null ? new[] { first } : new[] { first, second }, Ask(q).Select(a => a.Copy));

    [Fact]
    public void Gst_says_which_way_and_the_rate()
    {
        var both = Ask("gst 1100");
        Assert.Equal("1,210.00 with GST added", Title(both[0]));
        Assert.Equal("1,100.00 without GST, plus 110.00 at 10%", About(both[0]));
        Assert.Equal("1,000.00 without GST", Title(both[1]));
        Assert.Equal("1,100.00 has GST in it: 100.00 at 10%", About(both[1]));
        Assert.Equal("115.00", Ask("gst 100", "NZ")[0].Copy);
        Assert.Empty(Ask("gst 100", "US"));      // no usual rate there
        Assert.Empty(Ask("gst 100", null));
        Assert.Equal(2, Ask("gst 7% 100", "US").Count);
    }

    [Theory]
    [InlineData("days until 14 Feb", "54")]
    [InlineData("how many days until Feb 14?", "54")]
    [InlineData("days until christmas", "3")]
    [InlineData("days until 22 December", "0")]
    [InlineData("days since 1 January 2026", "355")]
    [InlineData("days since 25 dec", "362")]
    [InlineData("days until 29 feb", "434")]        // the next year that has one
    [InlineData("days until 2027-01-01", "10")]
    [InlineData("days until 1/2/2027", "41")]       // 1 February here
    [InlineData("days until friday", "3")]
    [InlineData("days until tuesday", "7")]
    public void Days(string q, string days) => Assert.Equal(days, Assert.Single(Ask(q)).Copy);

    [Theory]
    [InlineData("6 weeks from now", "2/02/2027")]
    [InlineData("in 10 days", "1/01/2027")]
    [InlineData("90 days ago", "23/09/2026")]
    [InlineData("today + 30 days", "21/01/2027")]
    [InlineData("14 feb - 2 weeks", "31/01/2027")]
    [InlineData("3 days before christmas", "22/12/2026")]
    [InlineData("1 month after 31 jan 2027", "28/02/2027")]
    [InlineData("5 business days from now", "29/12/2026")]
    public void Dates(string q, string date) => Assert.Equal(DateTime.Parse(date, Culture), DateTime.Parse(Assert.Single(Ask(q)).Copy, Culture));

    [Fact]
    public void Other_cities()
    {
        // Sydney is 11 hours ahead of London in December.
        var both = Ask("3pm London");
        Assert.Equal(2, both.Count);
        Assert.Contains("2:00", both[0].Copy);
        Assert.EndsWith("here", Title(both[0]));
        Assert.Contains("Tue", Title(both[0]));      // it is still Monday there, and 3 pm of that is Tuesday here
        Assert.Contains("4:00", both[1].Copy);
        Assert.Contains("London", Title(both[1]));
        Assert.Contains("4:00", Ask("3pm to London")[0].Copy);
        Assert.Contains("11:30", Assert.Single(Ask("time in London")).Copy);
        Assert.Contains("6:30", Assert.Single(Ask("new york time")).Copy);
        Assert.Equal(2, Ask("15:00 tokyo").Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12 london")]
    [InlineData("25:00 london")]
    [InlineData("3pm nowhere")]
    [InlineData("time")]
    [InlineData("timer 10 min")]
    [InlineData("5 days")]
    [InlineData("days until 31 feb")]
    [InlineData("99999 years from now")]
    [InlineData("days until mayor 5")]
    [InlineData("10 km to miles")]
    [InlineData("1100")]
    [InlineData("readme 2")]
    [InlineData("1e5% of 3")]
    public void No_answer(string q) => Assert.Empty(Ask(q));
}

public class SnippetTextTests
{
    private static SnippetText.Filled Fill(string t, string query = "", string clip = "") => SnippetText.Fill(t, query, clip, new DateTime(2026, 12, 22, 10, 30, 0), CultureInfo.InvariantCulture);

    [Fact]
    public void Fills_in_what_is_asked_for()
    {
        Assert.Equal("On 12/22/2026 at 10:30: Sam, x", Fill("On {date} at {Time}: {query}, {clipboard}", "Sam", "x").Text);
        Assert.Equal("{name} {}", Fill("{name} {}").Text);
        Assert.Equal("{date} {cursor}", Fill("{clipboard}", clip: "{date} {cursor}").Text);   // what is filled in is only text
        Assert.Equal("", Fill(null).Text);
    }

    [Fact]
    public void Says_how_far_back_the_cursor_goes()
    {
        Assert.Equal(new SnippetText.Filled("Hi , bye", 5), Fill("Hi {cursor}, bye"));
        Assert.Equal(3, Fill("{query}{cursor}a\r\nb", "long text").Back);     // the end of a line is one step
        Assert.Equal(2, Fill("{cursor}e\u0301😀").Back);
        Assert.Equal(0, Fill("no cursor").Back);
        Assert.Equal(0, Fill("{cursor}" + new string('a', 5000)).Back);
    }

    [Fact]
    public void A_text_can_need_words() =>
        Assert.True(ActionTemplate.NeedsQuery(new UserAction { Kind = UserActionKind.Text, Target = "Hi {query}" }) && !ActionTemplate.NeedsQuery(new UserAction { Kind = UserActionKind.Text, Target = "Hi" }));

    [Fact]
    public void One_line_for_the_list()
    {
        Assert.Equal("a b", SnippetText.Line(" a\r\n\r\nb "));
        Assert.Equal(100, SnippetText.Line(new string('a', 500)).Length);
    }
}

public class BookmarkTests
{
    private const string File = """
        { "roots": {
            "bookmark_bar": { "type": "folder", "name": "Bookmarks bar", "children": [
                { "type": "url", "name": "Example Docs", "url": "https://docs.example.com/start?utm=garden" },
                { "type": "url", "name": "Run me", "url": "javascript:alert(1)" },
                { "type": "url", "name": "Browser page", "url": "chrome://settings" },
                { "type": "folder", "name": "Recipes", "children": [ { "type": "url", "name": "Bread", "url": "https://example.org/bread" }, { "type": "url", "name": "", "url": "https://soup.example.org/" } ] } ] },
            "other": { "type": "folder", "name": "Other", "children": [ { "type": "url", "name": "Again", "url": "https://example.org/bread/" }, 5, null ] },
            "sync_transaction_version": "1" }, "version": 1 }
        """;

    private static List<Bookmark> All() { using var d = JsonDocument.Parse(File); return BookmarkFile.Parse(d.RootElement, "Chrome"); }
    private static string[] Find(string q) => BookmarkFile.Find(All(), q, 4).Select(f => f.Bookmark.Name).ToArray();

    [Fact]
    public void Only_pages_are_taken()
    {
        Assert.Equal(new[] { "Example Docs", "Bread", "soup.example.org", "Again" }, All().Select(b => b.Name));
        Assert.Equal(new string[] { null, "Recipes", "Recipes", null }, All().Select(b => b.Where));
    }

    [Fact]
    public void Found_by_name_site_and_folder()
    {
        Assert.Equal(new[] { "Example Docs" }, Find("docs"));
        Assert.Equal(new[] { "Bread" }, Find("BREAD"));              // the same page once, by the better name
        Assert.Equal(new[] { "Bread" }, Find("recipes bread"));
        Assert.Empty(Find("recipes"));                               // the folder alone is not enough
        Assert.Empty(Find("garden"));                                // only after the ?
        Assert.Empty(Find("bread docs"));
        Assert.Empty(Find("b"));
    }

    [Fact]
    public void Damaged_files_give_nothing()
    {
        string dir = Directory.CreateTempSubdirectory("pearui-marks").FullName;
        try
        {
            string at = Path.Combine(dir, @"Google\Chrome\User Data\Profile 1");
            Directory.CreateDirectory(at);
            string file = Path.Combine(at, "Bookmarks");
            foreach (string text in new[] { "", "{", "[]", "{\"roots\":5}", "{\"roots\":{\"a\":{\"children\":{}}}}" })
            {
                System.IO.File.WriteAllText(file, text);
                Assert.Empty(BookmarkFile.Read(file, "Chrome"));
            }
            System.IO.File.WriteAllText(file, File);
            Assert.Equal(("Chrome", file), Assert.Single(BookmarkFile.Files(dir, dir)));
            using var writing = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            Assert.Equal(4, BookmarkFile.Read(file, "Chrome").Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>Where the Claude app is looked for, with made-up answers from Windows.</summary>
public class ClaudeAppTests
{
    private const string Link = @"claude\shell\open\command", Models = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";

    private static ClaudeApp.Found Look(Dictionary<string, string> values = null, Dictionary<string, string[]> keys = null, Dictionary<string, string> user = null, string handler = null, params string[] files) => ClaudeApp.Look(new(
        (k, n) => values?.GetValueOrDefault(k + "|" + n), k => keys?.GetValueOrDefault(k), (k, n) => user?.GetValueOrDefault(k + "|" + n), _ => handler, files.Contains, @"C:\Users\someone\AppData\Local"));

    [Fact]
    public void Not_installed() => Assert.Null(Look(new(), new() { [Models + @"Repository\Packages"] = new[] { "Other_1.0.0.0_x64__abc" } }));

    [Fact]
    public void Installed_in_every_way_that_has_a_link()
    {
        Assert.Null(Look(new() { [Link + "|"] = "\"C:\\x\\claude.exe\" \"%1\"" }).Program);
        Assert.Null(Look(new() { [Link + "|DelegateExecute"] = "{4ED3A719-CEA8-4BD9-910D-E252F997AFC2}" }).Program);
        Assert.NotNull(Look(handler: "Claude_pzs8sxrjxfjjc!Claude"));
        Assert.NotNull(Look(keys: new() { [Models + @"PackageRepository\Extensions\windows.protocol\claude"] = new[] { "AppXabc" } }));
        Assert.NotNull(Look(keys: new() { [Models + @"Repository\Packages"] = new[] { "Other_1.0.0.0_x64__abc", "Claude_1.2.3.0_x64__pzs8sxrjxfjjc" } }));
        Assert.NotNull(Look(user: new() { [@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\claude\UserChoice|ProgId"] = "AppXabc" }));
    }

    [Fact]
    public void A_key_without_a_command_is_not_enough() => Assert.Null(Look(new() { [Link + "|"] = " ", ["claude|URL Protocol"] = "" }));

    [Fact]
    public void The_program_itself_when_there_is_no_link()
    {
        const string own = @"C:\Users\someone\AppData\Local\AnthropicClaude\claude.exe", shared = @"C:\Program Files\Claude\claude.exe", paths = @"Software\Microsoft\Windows\CurrentVersion\App Paths\claude.exe|";
        Assert.Equal(own, Look(files: own).Program);
        Assert.Equal(shared, Look(user: new() { [paths] = "\"" + shared + "\"" }, files: shared).Program);
        Assert.Null(Look(user: new() { [paths] = shared }));          // left behind by an uninstall
        Assert.Null(Look(user: new() { [paths] = "claude.exe" }, files: "claude.exe"));
    }

    [Fact]
    public void One_that_fails_does_not_stop_the_others() => Assert.NotNull(ClaudeApp.Look(new(
        (_, _) => throw new UnauthorizedAccessException(), k => k.Contains("Extensions") ? new[] { "AppXabc" } : throw new IOException(), (_, _) => throw new IOException(), _ => throw new DllNotFoundException(), _ => false, null)));

    [Theory]
    [InlineData("Claude_1.2.3.0_x64__pzs8sxrjxfjjc", true)]
    [InlineData("ClaudeHelper_1.2.3.0_x64__pzs8sxrjxfjjc", false)]
    [InlineData("Claude_1.2.3.0_x64__someoneelse00", false)]
    public void Package_names(string name, bool claude) => Assert.Equal(claude, ClaudeApp.IsPackage(name));
}

public class PlaceChoiceTests
{
    [Fact]
    public void Cloud_and_network_places_are_off_until_turned_on()
    {
        List<string> on = new(), off = new();
        Assert.True(PlaceChoice.Is(on, off, @"F:\", far: false));
        Assert.False(PlaceChoice.Is(on, off, @"X:\", far: true));
        Assert.False(PlaceChoice.Is(null, null, @"X:\", far: true));
        PlaceChoice.Set(on, off, @"X:\", true, true);
        PlaceChoice.Set(on, off, @"x:\", true, true);
        PlaceChoice.Set(on, off, @"F:\", false, false);
        Assert.Equal((1, 1), (on.Count, off.Count));
        Assert.True(PlaceChoice.Is(on, off, @"X:\", true));
        Assert.False(PlaceChoice.Is(on, off, @"f:\", false));
        PlaceChoice.Set(on, off, @"X:\", true, false);
        PlaceChoice.Set(on, off, @"F:\", false, true);
        Assert.Equal((0, 0), (on.Count, off.Count));
    }
}
