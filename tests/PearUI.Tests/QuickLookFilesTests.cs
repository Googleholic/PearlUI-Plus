using System.IO.Compression;
using System.Text;
using PearUI.Shell.Look;
using Xunit;

namespace PearUI.Tests;

public class QuickLookFilesTests
{
    // ---------- Markdown ----------
    private static string Outline(LookDoc doc) => string.Join("\n", doc.Blocks.Select(b => b.Kind switch
    {
        LookKind.Heading => "H" + b.Level + " " + b.Text,
        LookKind.Bullet => new string('>', b.Level) + b.Mark + " " + b.Text,
        LookKind.Table => "T " + string.Join("/", b.Rows.Select(r => string.Join(",", r))),
        _ => b.Kind + " " + b.Text,
    }));

    [Fact]
    public void Markdown_in_outline()
    {
        string text = "# One #\r\n\r\nSome\r\ntext\r\n\r\nTwo\n---\n- a\n  goes on\n  - b\n- [x] done\n1. first\n\n> said\n\n***\n\n```cs\n# not a heading\n```\n\n| A | B |\n|---|:-:|\n| 1 | `x` |\n";
        Assert.Equal("H1 One\nText Some text\nH2 Two\n>• a goes on\n>>• b\n>☑ done\n>1. first\nQuote said\nLine \nCode # not a heading\nT A,B/1,x", Outline(Markdown.Read(text)));
    }

    [Fact]
    public void Markdown_within_a_line()
    {
        static string Show(string s) => string.Concat(Markdown.Inline(s).Select(r => (r.Bold ? "B" : "") + (r.Italic ? "I" : "") + (r.Code ? "C" : "") + (r.Link ? "L" : "") + "{" + r.Text + "}"));
        Assert.Equal("{a }B{b}{ c }I{d}{ }C{e*f}", Show("a **b** c *d* `e*f`"));
        Assert.Equal("{see }L{the page}{.}", Show("see [the page](https://example.com/a_(b))."));
        Assert.Equal("{a_file_name and 2 * 3 * 4}", Show("a_file_name and 2 * 3 * 4"));
        Assert.Equal("{*not*}", Show(@"\*not\*"));
        Assert.Equal("{open ** and ` and [x}", Show("open ** and ` and [x"));
        Assert.Equal("L{[a cat]}", Show("![a cat](cat.png)"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("---")]
    [InlineData("```")]
    [InlineData("|\n|-")]
    [InlineData("- ")]
    [InlineData(">")]
    [InlineData("[[[[(((")]
    public void Odd_markdown_does_no_harm(string text) => Markdown.Read(text);

    [Fact]
    public void A_long_one_is_cut()
    {
        var doc = Markdown.Read(string.Join("\n\n", Enumerable.Range(0, 5000)));
        Assert.True(doc.Cut);
        Assert.Equal(LookDoc.MostBlocks, doc.Blocks.Count);
    }

    // ---------- Office ----------
    private static MemoryStream Zip(params (string Name, string Text)[] parts)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in parts)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                w.Write(text);
            }
        file.Position = 0;
        return file;
    }

    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";
    private const string S = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private const string P = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private static string Rels(params (string Id, string Target)[] all) =>
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(all.Select(r => $"<Relationship Id=\"{r.Id}\" Target=\"{r.Target}\"/>")) + "</Relationships>";

    [Fact]
    public void Word()
    {
        using var file = Zip(
            ("word/styles.xml", $"<w:styles {W}><w:style w:styleId=\"berschrift1\"><w:name w:val=\"heading 1\"/></w:style></w:styles>"),
            ("word/document.xml", $"""
                <w:document {W}><w:body>
                <w:p><w:pPr><w:pStyle w:val="berschrift1"/></w:pPr><w:r><w:t>Quote</w:t></w:r></w:p>
                <w:p><w:r><w:t xml:space="preserve">The </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>deck</w:t></w:r><w:del><w:r><w:delText>gone</w:delText></w:r></w:del></w:p>
                <w:p/>
                <w:p><w:pPr><w:numPr><w:ilvl w:val="1"/></w:numPr></w:pPr><w:r><w:t>Nails</w:t></w:r></w:p>
                <w:p><w:r><mc:AlternateContent><mc:Choice><w:p><w:r><w:t>Box</w:t></w:r></w:p></mc:Choice><mc:Fallback><w:p><w:r><w:t>Box</w:t></w:r></w:p></mc:Fallback></mc:AlternateContent></w:r></w:p>
                <w:tbl><w:tr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>B</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                </w:body></w:document>
                """));
        var doc = OfficeText.Read(file, ".DOCX");
        Assert.Equal("H1 Quote\nText The deck\n>>• Nails\nText Box\nT A,B", Outline(doc));
        Assert.True(doc.Blocks[1].Runs[1].Bold);
    }

    [Fact]
    public void Excel()
    {
        using var file = Zip(
            ("xl/workbook.xml", $"<workbook {S}><sheets><sheet name=\"Old\" state=\"hidden\" r:id=\"r1\"/><sheet name=\"Costs\" r:id=\"r2\"/><sheet name=\"Notes\" r:id=\"r3\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", Rels(("r1", "worksheets/sheet1.xml"), ("r2", "/xl/worksheets/sheet2.xml"), ("r3", "worksheets/sheet3.xml"))),
            ("xl/styles.xml", $"<styleSheet {S}><numFmts><numFmt numFmtId=\"164\" formatCode=\"[$-C09]dd/mm/yyyy;@\"/><numFmt numFmtId=\"165\" formatCode=\"&quot;days&quot; 0\"/></numFmts><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"164\"/><xf numFmtId=\"9\"/><xf numFmtId=\"165\"/></cellXfs></styleSheet>"),
            ("xl/sharedStrings.xml", $"<sst {S}><si><t>unused</t></si><si><r><t>Tim</t></r><r><t>ber</t></r></si></sst>"),
            ("xl/worksheets/sheet2.xml", $"<worksheet {S}><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>1</v></c><c r=\"C1\"><v>0.30000000000000004</v></c></row><row r=\"3\"><c r=\"A3\" s=\"1\"><v>46013</v></c><c r=\"B3\" s=\"2\"><v>0.1</v></c><c r=\"C3\" s=\"3\"><v>5</v></c></row></sheetData></worksheet>"));
        var doc = OfficeText.Read(file, ".xlsx");
        Assert.Equal(new[] { "Costs", "Notes" }, doc.Sheets);
        var rows = doc.Blocks[0].Rows;
        Assert.Equal(new[] { "Timber", "", 0.3.ToString() }, rows[0]);
        Assert.Equal(new[] { "", "", "" }, rows[1]);
        Assert.Equal(new[] { new DateTime(2025, 12, 22).ToString("d"), 10 + "%", "5" }, rows[2]);
    }

    [Fact]
    public void A_large_sheet_is_cut()
    {
        string rows = string.Concat(Enumerable.Range(1, 5000).Select(r => $"<row r=\"{r}\"><c r=\"A{r}\"><v>{r}</v></c><c r=\"ZZ{r}\"><v>1</v></c></row>"));
        using var file = Zip(("xl/workbook.xml", $"<workbook {S}><sheets><sheet name=\"A\" r:id=\"r1\"/></sheets></workbook>"), ("xl/_rels/workbook.xml.rels", Rels(("r1", "worksheets/sheet1.xml"))), ("xl/worksheets/sheet1.xml", $"<worksheet {S}><sheetData>{rows}</sheetData></worksheet>"));
        var doc = OfficeText.Read(file, ".xlsx");
        Assert.True(doc.Cut);
        Assert.Equal(LookDoc.MostRows, doc.Blocks[0].Rows.Count);
        Assert.Single(doc.Blocks[0].Rows[0]);
    }

    [Fact]
    public void PowerPoint_in_the_order_of_the_show()
    {
        static string Slide(string title, string text) => $"<p:sld {P}><p:cSld><p:spTree><p:sp><p:nvSpPr><p:nvPr><p:ph type=\"title\"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>{title}</a:t></a:r></a:p></p:txBody></p:sp><p:sp><p:txBody><a:p><a:pPr lvl=\"1\"/><a:r><a:t>{text}</a:t></a:r></a:p><a:p/></p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
        using var file = Zip(("ppt/presentation.xml", $"<p:presentation {P}><p:sldIdLst><p:sldId r:id=\"b\"/><p:sldId r:id=\"a\"/></p:sldIdLst></p:presentation>"),
            ("ppt/_rels/presentation.xml.rels", Rels(("a", "slides/slide1.xml"), ("b", "slides/slide2.xml"))), ("ppt/slides/slide1.xml", Slide("End", "Bye")), ("ppt/slides/slide2.xml", Slide("Start", "Hello")));
        Assert.Equal("H2 1. Start\n>>• Hello\nH2 2. End\n>>• Bye", Outline(OfficeText.Read(file, ".pptx")));
    }

    [Fact]
    public void Files_that_are_something_else_say_so()
    {
        Assert.ThrowsAny<Exception>(() => OfficeText.Read(new MemoryStream(new byte[2000]), ".docx"));
        Assert.ThrowsAny<Exception>(() => OfficeText.Read(Zip(("a.txt", "x")), ".docx"));
        // An entity that swells up, and a part that unpacks to more than allowed.
        Assert.ThrowsAny<Exception>(() => OfficeText.Read(Zip(("word/document.xml", "<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>")), ".docx"));
        Assert.ThrowsAny<Exception>(() => OfficeText.Read(Zip(("word/document.xml", $"<w:document {W}><w:body><!--{new string('x', 26 * 1024 * 1024)}--></w:body></w:document>")), ".docx"));
    }

    // ---------- zip ----------
    [Fact]
    public void What_is_in_a_zip()
    {
        var parts = Enumerable.Range(0, 400).Select(i => ($"b/{i:000}.txt", "12345")).Prepend(("a/", "")).ToArray();
        var list = ZipList.Read(Zip(parts));
        Assert.Equal(400, list.Count);
        Assert.Equal(ZipList.Most, list.Files.Count);
        Assert.Equal("b/000.txt", list.Files[0].Name);
        Assert.Equal(list.Files[0].Bytes * 400, list.Bytes);
    }

    // ---------- colour looks ----------
    private static string Cube(int n, Func<float, float, float, string> colour)
    {
        var s = new StringBuilder($"# made here\nTITLE \"Test\"\nLUT_3D_SIZE {n}\n");
        for (int b = 0; b < n; b++) for (int g = 0; g < n; g++) for (int r = 0; r < n; r++) s.AppendLine(colour(r / (n - 1f), g / (n - 1f), b / (n - 1f)));
        return s.ToString();
    }

    private static string Text(params float[] v) => string.Join(" ", v.Select(x => x.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)));
    private static void Near((float R, float G, float B) want, (float R, float G, float B) got)
    {
        Assert.Equal(want.R, got.R, 0.001f);
        Assert.Equal(want.G, got.G, 0.001f);
        Assert.Equal(want.B, got.B, 0.001f);
    }

    [Fact]
    public void A_3D_look_is_applied_between_its_points()
    {
        var same = CubeLut.Read(new StringReader(Cube(5, (r, g, b) => Text(r, g, b))));
        Assert.Equal(("Test", 5), (same.Title, same.Size));
        Near((0.1f, 0.6f, 0.93f), same.Apply(0.1f, 0.6f, 0.93f));
        Near((1, 0, 1), same.Apply(2, -1, 1));
        Near((0.9f, 0.1f, 0.6f), CubeLut.Read(new StringReader(Cube(3, (r, g, b) => Text(b, r, g)))).Apply(0.1f, 0.6f, 0.9f));   // red is the first to change
    }

    [Fact]
    public void A_1D_look_and_its_domain()
    {
        var lut = CubeLut.Read(new StringReader("LUT_1D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 2 2 2\n1 0 0\n0 1 0.5\n"));
        Near((0.75f, 0.25f, 0.125f), lut.Apply(0.5f, 0.5f, 0.5f));
    }

    [Theory]
    [InlineData("")]
    [InlineData("LUT_3D_SIZE 2\n0 0 0\n")]
    [InlineData("LUT_3D_SIZE 100000\n")]
    [InlineData("LUT_3D_SIZE 0\n")]
    [InlineData("0 0 0\n")]
    [InlineData("LUT_1D_SIZE 2\n0 0 0\n1 1\n")]
    [InlineData("LUT_1D_SIZE 2\n0 0 0\nnan 1 1\n")]
    [InlineData("LUT_1D_SIZE 2\n0 0 0\n1 1 1\n1 1 1\n")]
    [InlineData("LUT_1D_SIZE 2\nDOMAIN_MAX 0 0 0\n0 0 0\n1 1 1\n")]
    public void Not_a_look(string text) => Assert.Null(CubeLut.Read(new StringReader(text)));

    [Fact]
    public void The_test_picture_stays_the_same_under_a_look_that_changes_nothing()
    {
        var (before, after) = CubeLut.Read(new StringReader(Cube(17, (r, g, b) => Text(r, g, b)))).Picture(64, 40);
        for (int i = 0; i < before.Length; i++) Assert.InRange(after[i] - before[i], -1, 1);
        Assert.True(before.Distinct().Count() > 50);
    }
}
