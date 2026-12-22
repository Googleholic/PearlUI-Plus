using PearUI.Terminal;
using Xunit;

namespace PearUI.Tests;

public class TerminalScreenTests
{
    private const string E = "\u001b";

    private static VtBuffer Screen(int cols, int rows, params string[] feed)
    {
        var b = new VtBuffer(cols, rows);
        foreach (string s in feed) b.Feed(s);
        return b;
    }

    private static string Text(Line l) => string.Concat(l.Cells.Where(c => c.Cp != -1).Select(c => c.Cp == 0 ? " " : char.ConvertFromUtf32(c.Cp))).TrimEnd();
    private static string Row(VtBuffer b, int row) => Text(b.ScreenLine(row));
    private static string[] Rows(VtBuffer b) => Enumerable.Range(0, b.Rows).Select(r => Row(b, r)).ToArray();
    private static void Cursor(VtBuffer b, int x, int y) => Assert.Equal((x, y), (b.CursorX, b.CursorY));
    private static string Numbered(int from, int count) => string.Concat(Enumerable.Range(from, count).Select(i => $"line {i}\r\n"));

    // ================= writing and wrapping =================
    [Fact]
    public void Writes_and_moves_on()
    {
        var b = Screen(10, 3, "ab\r\ncd\bX\ty");
        Assert.Equal(new[] { "ab", "cX      y", "" }, Rows(b));
        Cursor(b, 9, 1);
    }

    [Fact]
    public void A_long_line_wraps_only_when_the_next_character_comes()
    {
        var b = Screen(5, 3, "abcde");
        Cursor(b, 4, 0);
        Assert.False(b.ScreenLine(1).Wrapped);
        b.Feed("f");
        Assert.Equal(new[] { "abcde", "f", "" }, Rows(b));
        Assert.True(b.ScreenLine(1).Wrapped);

        b = Screen(5, 3, "abcde\r\nf");   // a real new line right after a full one
        Assert.Equal(new[] { "abcde", "f", "" }, Rows(b));
        Assert.False(b.ScreenLine(1).Wrapped);
    }

    [Fact]
    public void Without_wrapping_the_last_cell_is_written_over() => Assert.Equal(new[] { "abcdz", "" }, Rows(Screen(5, 2, E + "[?7l", "abcdefgz")));

    [Fact]
    public void A_wide_character_takes_two_cells_and_does_not_split_at_the_edge()
    {
        var b = Screen(5, 2, "abcd日");
        Assert.Equal(new[] { "abcd", "日" }, Rows(b));
        Assert.True(b.ScreenLine(1).Wrapped);
        Assert.Equal((2, -1), (b.ScreenLine(1).Cells[0].Width, b.ScreenLine(1).Cells[1].Cp));
        Cursor(b, 2, 1);
    }

    [Fact]
    public void Writing_over_half_a_wide_character_leaves_no_other_half()
    {
        Assert.Equal(" x", Row(Screen(6, 1, "日" + E + "[1;2Hx"), 0));
        Assert.Equal("x", Row(Screen(6, 1, "日" + E + "[1;1Hx"), 0));
        var b = Screen(6, 1, "a日b" + E + "[1;1H本");   // its right half lands on the left half of the other
        Assert.Equal("本 b", Row(b, 0));
        Assert.DoesNotContain(b.ScreenLine(0).Cells.Skip(2), c => c.Cp == -1);
    }

    [Fact]
    public void An_emoji_cut_in_two_by_the_feed_is_one_character()
    {
        var b = Screen(6, 1);
        foreach (char c in "😀!") b.Feed(c.ToString());
        Assert.Equal("😀!", Row(b, 0));
    }

    // ================= moving, erasing, inserting =================
    [Theory]
    [InlineData("[5;3H", 2, 4)]
    [InlineData("[H", 0, 0)]
    [InlineData("[99;99H", 9, 5)]
    [InlineData("[2A", 4, 1)]
    [InlineData("[A", 4, 2)]
    [InlineData("[99A", 4, 0)]
    [InlineData("[B", 4, 4)]
    [InlineData("[99B", 4, 5)]
    [InlineData("[2C", 6, 3)]
    [InlineData("[99C", 9, 3)]
    [InlineData("[2D", 2, 3)]
    [InlineData("[99D", 0, 3)]
    [InlineData("[E", 0, 4)]
    [InlineData("[F", 0, 2)]
    [InlineData("[8G", 7, 3)]
    [InlineData("[2d", 4, 1)]
    // A number no screen has: it must not run over into a negative one.
    [InlineData("[2147483647B", 4, 5)]
    [InlineData("[2147483647C", 9, 3)]
    [InlineData("[2147483647E", 0, 5)]
    [InlineData("[2147483647A", 4, 0)]
    [InlineData("[2147483647;2147483647H", 9, 5)]
    [InlineData("[99999999999B", 4, 5)]
    public void Moves_the_cursor(string move, int x, int y) => Cursor(Screen(10, 6, E + "[4;5H", E + move), x, y);

    [Theory]
    [InlineData("[K", "ab")]
    [InlineData("[1K", "   def")]
    [InlineData("[2K", "")]
    [InlineData("[2X", "ab  ef")]
    [InlineData("[2147483647X", "ab")]
    [InlineData("[2P", "abef")]
    [InlineData("[99P", "ab")]
    [InlineData("[2@", "ab  cdef")]
    public void Changes_a_row(string what, string left)
    {
        var b = Screen(8, 1, "abcdef", E + "[3G", E + what);
        Assert.Equal(what == "[1K" ? "   def" : left, Row(b, 0));
        Cursor(b, 2, 0);
    }

    [Theory]
    [InlineData("[J", new[] { "aaa", "b", "" })]
    [InlineData("[1J", new[] { "", "  b", "ccc" })]
    [InlineData("[2J", new[] { "", "", "" })]
    [InlineData("[L", new[] { "aaa", "", "bbb" })]
    [InlineData("[M", new[] { "aaa", "ccc", "" })]
    [InlineData("[S", new[] { "bbb", "ccc", "" })]
    [InlineData("[T", new[] { "", "aaa", "bbb" })]
    public void Changes_the_screen(string what, string[] left) => Assert.Equal(left, Rows(Screen(3, 3, "aaa\r\nbbb\r\nccc", E + "[2;2H", E + what)));

    [Fact]
    public void Only_the_scrolling_region_scrolls()
    {
        var b = Screen(5, 4, "a\r\nb\r\nc\r\nd", E + "[2;3r", E + "[3;1H\r\nx");
        Assert.Equal(new[] { "a", "c", "x", "d" }, Rows(b));
        Assert.Empty(b.Scrollback);   // what left the region is not history
        b.Feed(E + "[2;1H" + E + "M");
        Assert.Equal(new[] { "a", "", "c", "d" }, Rows(b));
    }

    // ================= sequences in pieces =================
    [Fact]
    public void Sequences_cut_anywhere_mean_the_same()
    {
        string all = "one" + E + "[31;1mred" + E + "[0m" + E + "]0;my title" + E + "\\" + E + "[2;3H" + E + "[38;2;1;2;3mx" + E + "(B" + E + "P1$r" + E + "\\y" + E + "]2;other\u0007z日😀";
        var whole = Screen(20, 3, all);
        for (int cut = 1; cut < all.Length; cut++) Same(whole, Screen(20, 3, all[..cut], all[cut..]));
        Same(whole, Screen(20, 3, all.Select(c => c.ToString()).ToArray()));
        Assert.Equal("other", whole.Title);

        static void Same(VtBuffer a, VtBuffer b)
        {
            for (int r = 0; r < a.Rows; r++) Assert.Equal(a.ScreenLine(r).Cells, b.ScreenLine(r).Cells);
            Assert.Equal((a.CursorX, a.CursorY, a.Title), (b.CursorX, b.CursorY, b.Title));
        }
    }

    [Fact]
    public void A_sequence_that_never_ends_is_not_kept_whole()
    {
        var b = new VtBuffer(10, 2);
        string title = "";
        b.TitleChanged += t => title = t;
        b.Feed(E + "]0;" + new string('a', 1_000_000) + "\u0007ok");
        Assert.InRange(title.Length, 1, 5000);
        b.Feed(E + "[" + new string('1', 1_000_000) + "mok");
        Assert.Equal("okok", Row(b, 0));
    }

    [Fact]
    public void Answers_what_programs_ask()
    {
        var b = new VtBuffer(10, 5);
        var said = new List<string>();
        b.Reply += said.Add;
        b.Feed(E + "[3;4H" + E + "[6n" + E + "[5n" + E + "[c");
        Assert.Equal(new[] { E + "[3;4R", E + "[0n", E + "[?1;0c" }, said);
    }

    // ================= colours =================
    [Fact]
    public void Colours_and_styles()
    {
        VtBuffer.SetPalette(Enumerable.Range(0, 16).Select(i => 0xFF000000u + (uint)i).ToArray());
        Cell Of(string sgr) => Screen(4, 1, E + "[" + sgr + "mx").ScreenLine(0).Cells[0];

        Assert.Equal(0xFF000001u, Of("31").Fg);
        Assert.Equal(0xFF000009u, Of("91").Fg);
        Assert.Equal(0xFF000002u, Of("42").Bg);
        Assert.Equal(0xFF00000Au, Of("102").Bg);
        Assert.Equal(0xFF000005u, Of("38;5;5").Fg);
        Assert.Equal(0xFFFF0000u, Of("38;5;196").Fg);
        Assert.Equal(0xFF080808u, Of("48;5;232").Bg);
        Assert.Equal(0xFF010203u, Of("38;2;1;2;3").Fg);
        Assert.Equal(0xFF010203u, Of("48;2;1;2;3").Bg);
        Assert.Equal(CellAttr.Bold | CellAttr.Underline, Of("1;4").Attr);
        Assert.Equal(CellAttr.Italic, Of("1;2;3;22").Attr);
        Assert.Equal((0u, 0u, CellAttr.None), (Of("31;42;1;0").Fg, Of("31;42;1;0").Bg, Of("31;42;1;").Attr));
        Assert.Equal((0u, 0xFF000002u), (Of("31;42;39").Fg, Of("31;42;39").Bg));
    }

    [Fact]
    public void Erased_cells_take_the_background()
    {
        var b = Screen(4, 2, E + "[48;2;9;9;9m" + E + "[2J");
        Assert.All(b.ScreenLine(1).Cells, c => Assert.Equal(0xFF090909u, c.Bg));
    }

    // ================= scrollback =================
    [Fact]
    public void Lines_that_leave_the_screen_are_kept_in_order()
    {
        var b = Screen(12, 3, Numbered(0, 10));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => "line " + i).Append(""), Enumerable.Range(0, b.TotalLines).Select(i => Text(b.GetLine(i))));
        Assert.Equal(0, b.Dropped);
    }

    [Fact]
    public void The_scrollback_has_an_end_and_Dropped_counts_what_went()
    {
        const int all = VtBuffer.MaxScrollback + 3000;
        var b = new VtBuffer(12, 3);
        for (int i = 0; i < all; i++)
        {
            b.Feed($"line {i}\r\n");
            Assert.InRange(b.Scrollback.Count, 0, VtBuffer.MaxScrollback + 500);
        }
        Assert.InRange(b.Scrollback.Count, VtBuffer.MaxScrollback, VtBuffer.MaxScrollback + 500);
        Assert.Equal(all - 2, b.Dropped + b.Scrollback.Count);
        // A line's number and Dropped together always name the same line.
        foreach (int at in new[] { 0, 1, 777, b.Scrollback.Count, b.Scrollback.Count + 1 }) Assert.Equal("line " + (b.Dropped + at), Text(b.GetLine(at)));
    }

    [Fact]
    public void Erasing_the_scrollback_leaves_the_screen()
    {
        var b = Screen(12, 3, Numbered(0, 10));
        string[] before = Rows(b);
        b.Feed(E + "[3J");
        Assert.Empty(b.Scrollback);
        Assert.Equal(8, b.Dropped);
        Assert.Equal(before, Rows(b));
        Assert.Equal(3, b.TotalLines);
    }

    // ================= resize =================
    [Fact]
    public void Fewer_rows_push_the_top_into_the_scrollback()
    {
        var b = Screen(12, 6, Numbered(0, 5) + "> ");
        b.Resize(12, 3);
        Assert.Equal(new[] { "line 3", "line 4", ">" }, Rows(b));
        Assert.Equal(new[] { "line 0", "line 1", "line 2" }, b.Scrollback.Select(Text));
        Cursor(b, 2, 2);
        b.Resize(12, 8);
        Assert.Equal(8, b.Rows);
        Assert.Equal(new[] { "line 0", "line 1", "line 2" }, b.Scrollback.Select(Text));
        b.Feed("ok");
        Assert.Equal("> ok", Row(b, 2));
    }

    [Fact]
    public void Another_width_keeps_the_scrollback_whole()
    {
        var b = Screen(20, 2, "a long line of text\r\nb\r\nc");
        b.Resize(6, 2);
        Assert.Equal("a long line of text", Text(b.Scrollback[0]));
        Assert.All(new[] { 0, 1 }, r => Assert.Equal(6, b.ScreenLine(r).Cells.Length));
        b.Feed("123456789");
        b.Resize(30, 4);
        b.Feed(E + "[4;30Hx\r\n");
        Assert.All(Enumerable.Range(0, 4), r => Assert.Equal(30, b.ScreenLine(r).Cells.Length));
    }

    [Fact]
    public void Any_size_at_any_time_is_safe()
    {
        var random = new Random(11);
        var b = new VtBuffer(80, 24);
        string[] bits = { "text ", "日本", "\r\n", "\t", "\b", E + "[?1049h", E + "[?1049l", E + "[5;9r", E + "[r", E + "[?6h", E + "[?6l", E + "M", E + "[3L", E + "[3M", E + "[9P", E + "[9@", E + "[99;99H", E + "7", E + "8", E + "c", E + "[2J", E + "[3J", E + "[9S", E + "[9T", E + "[A", E + "H", E + "[2147483647B", E + "[2147483647X" };
        for (int i = 0; i < 20000; i++)
        {
            if (random.Next(20) == 0) b.Resize(random.Next(0, 100), random.Next(0, 40));
            b.Feed(bits[random.Next(bits.Length)]);
            Assert.InRange(b.CursorX, 0, b.Cols - 1);
            Assert.InRange(b.CursorY, 0, b.Rows - 1);
            for (int r = 0; r < b.Rows; r++) Assert.Equal(b.Cols, b.ScreenLine(r).Cells.Length);
        }
    }

    // ================= the other screen =================
    [Fact]
    public void A_full_screen_program_gives_the_screen_back()
    {
        var b = Screen(10, 3, "one\r\ntwo", E + "[?1049h", "XXXX" + E + "7" + E + "[3;3HYY\r\n\r\n");
        Assert.True(b.AltScreen);
        Assert.Empty(b.Scrollback);
        b.Feed(E + "[?1049l!");   // the program's own saved cursor is not the one from before
        Assert.False(b.AltScreen);
        Assert.Equal(new[] { "one", "two!", "" }, Rows(b));
    }

    [Fact]
    public void Shrinking_during_a_full_screen_program_keeps_what_is_behind_it()
    {
        var b = Screen(12, 6, Numbered(0, 5) + "> ", E + "[?1049h", "program");
        b.Resize(12, 3);
        b.Feed(E + "[?1049l");
        Assert.Equal(new[] { "line 3", "line 4", ">" }, Rows(b));
        Assert.Equal(new[] { "line 0", "line 1", "line 2" }, b.Scrollback.Select(Text));
        Cursor(b, 2, 2);
    }

    [Fact]
    public void A_full_reset_leaves_the_other_screen()
    {
        var b = Screen(10, 3, "one", E + "[?1049h", "two", E + "c", "x");
        Assert.False(b.AltScreen);
        Assert.Equal(new[] { "x", "", "" }, Rows(b));
    }

    // ================= kept rows =================
    [Fact]
    public void A_row_is_made_again_only_when_it_changed()
    {
        var b = Screen(10, 3, "a\r\nb\r\nc");
        var cache = new RowCache<int, string>();
        var made = new List<string>();
        string[] Paint(int look, int cells = 10)
        {
            made.Clear();
            cache.Begin(look);
            var all = Enumerable.Range(0, 3).Select(r => cache.Get(b.GetLine(b.Scrollback.Count + r), Math.Min(cells, b.Cols), (l, n) => { made.Add(Text(l)); return Text(l) + n; })).ToArray();
            cache.End();
            return all;
        }

        Assert.Equal(new[] { "a10", "b10", "c10" }, Paint(1));
        Paint(1);
        Assert.Empty(made);
        b.Feed(E + "[2;1HB");
        Assert.Equal(new[] { "a10", "B10", "c10" }, Paint(1));
        Assert.Equal(new[] { "B" }, made);
        b.Feed(E + "[2;1H" + E + "[31mB");   // only the colour
        Paint(1);
        Assert.Single(made);
        b.Feed(E + "[0m" + E + "[3;1H\r\nd");      // scrolled: two are known already
        Assert.Equal(new[] { "B10", "c10", "d10" }, Paint(1));
        Assert.Equal(new[] { "d" }, made);
        Paint(2);                            // another look
        Assert.Equal(3, made.Count);
        Assert.Equal(new[] { "B8", "c8", "d8" }, Paint(2, cells: 8));
    }
}
