using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PearUI.Shell.Look;

/// <summary>
/// The words in Word, Excel and PowerPoint files (docx, xlsx, pptx), which are zip files with XML inside. No Office and none of Windows' preview
/// handlers: those run other programs' code. Reads so much and no more, however large a file claims to be. Plain C# so the tests can link it.
/// </summary>
internal static class OfficeText
{
    private const long MostBytes = 24 * 1024 * 1024;   // of one part, unpacked

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main", A = "http://schemas.openxmlformats.org/drawingml/2006/main",
        P = "http://schemas.openxmlformats.org/presentationml/2006/main", S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
        R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Compat = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    public static bool Reads(string extension) => extension.ToLowerInvariant() is ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm";

    /// <summary>Null when there is nothing to show. Throws when it isn't such a file (one with a password isn't).</summary>
    public static LookDoc Read(Stream file, string extension)
    {
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var doc = extension.ToLowerInvariant() switch { ".docx" or ".docm" => Word(zip), ".xlsx" or ".xlsm" => Excel(zip), _ => PowerPoint(zip) };
        return doc.Blocks.Count > 0 ? doc : null;
    }

    // ---------------------------------------------------------------- parts
    /// <summary>Ends with an error when more comes out than allowed: the size a zip file gives for itself can be a lie.</summary>
    private sealed class Capped(Stream inner, long most) : Stream
    {
        private long _left = most;
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));
        private int Count(int n) { if ((_left -= n) < 0) throw new InvalidDataException("Too large to preview"); return n; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    private static XmlReader Open(ZipArchive zip, string part)
    {
        var entry = zip.GetEntry(part) ?? throw new InvalidDataException("Not an Office file");
        return XmlReader.Create(new Capped(entry.Open(), MostBytes), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });
    }

    private static XElement Load(ZipArchive zip, string part)
    {
        if (zip.GetEntry(part) == null) return null;
        using var reader = Open(zip, part);
        return XElement.Load(reader);
    }

    /// <summary>The elements with this name one by one, so that a long file needn't be read to its end.</summary>
    private static IEnumerable<XElement> Each(XmlReader reader, params XName[] names)
    {
        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && names.Any(n => n.LocalName == reader.LocalName && n.NamespaceName == reader.NamespaceURI)) yield return (XElement)XNode.ReadFrom(reader);
            else reader.Read();
        }
    }

    /// <summary>Which part an id stands for, from the list beside a part.</summary>
    private static Dictionary<string, string> Links(ZipArchive zip, string folder, string part) =>
        (Load(zip, $"{folder}/_rels/{part}.rels")?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => (string)e.Attribute("Id") != null && (string)e.Attribute("TargetMode") != "External")
            .GroupBy(e => (string)e.Attribute("Id")).ToDictionary(g => g.Key, g => (string)g.First().Attribute("Target") is { } t ? t.StartsWith('/') ? t[1..] : folder + "/" + t : "");

    private static bool On(XElement e) => e != null && (string)e.Attribute(W + "val") is not ("0" or "false" or "none");

    // ---------------------------------------------------------------- Word
    private static LookDoc Word(ZipArchive zip)
    {
        // Style names are in English whatever language Word speaks; their ids are not.
        var levels = new Dictionary<string, int>();
        foreach (var style in Load(zip, "word/styles.xml")?.Elements(W + "style") ?? Enumerable.Empty<XElement>())
        {
            string id = (string)style.Attribute(W + "styleId"), name = ((string)style.Element(W + "name")?.Attribute(W + "val") ?? "").ToLowerInvariant();
            if (id == null) continue;
            if (name == "title") levels[id] = 1;
            else if (Regex.Match(name, "^heading ([1-6])$") is { Success: true } m) levels[id] = int.Parse(m.Groups[1].Value);
        }

        var doc = new LookDoc();
        using var reader = Open(zip, "word/document.xml");
        foreach (var e in Each(reader, W + "p", W + "tbl"))
        {
            if (doc.Full) { doc.Cut = true; break; }
            if (e.Name == W + "tbl")
            {
                var rows = e.Elements(W + "tr").Take(LookDoc.MostRows).Select(r => r.Elements(W + "tc").Take(LookDoc.MostColumns)
                    .Select(c => string.Join("\n", c.Elements(W + "p").Select(p => string.Concat(Runs(p).Select(x => x.Text))))).ToArray()).Where(r => r.Length > 0).ToList();
                if (rows.Count > 0) doc.Blocks.Add(new(LookKind.Table, Array.Empty<LookRun>()) { Rows = rows });
                continue;
            }
            var runs = Runs(e);
            if (runs.All(r => string.IsNullOrWhiteSpace(r.Text))) continue;
            var look = e.Element(W + "pPr");
            if ((string)look?.Element(W + "pStyle")?.Attribute(W + "val") is { } used && levels.TryGetValue(used, out int level)) doc.Blocks.Add(new(LookKind.Heading, runs, level));
            else if (look?.Element(W + "numPr") is { } list) doc.Blocks.Add(new(LookKind.Bullet, runs, 1 + Math.Clamp((int?)list.Element(W + "ilvl")?.Attribute(W + "val") ?? 0, 0, 5), "•"));
            else doc.Blocks.Add(new(LookKind.Text, runs));
        }
        return doc;
    }

    private static List<LookRun> Runs(XElement paragraph)
    {
        var runs = new List<LookRun>();
        // Text boxes are in there twice, the second time for old programs. What was deleted with "track changes" has another name than w:t.
        foreach (var r in paragraph.Descendants(W + "r").Where(r => !r.Ancestors(Compat + "Fallback").Any()))
        {
            var text = new StringBuilder();
            foreach (var part in r.Elements())
            {
                if (part.Name == W + "t") text.Append(part.Value);
                else if (part.Name == W + "tab") text.Append('\t');
                else if (part.Name == W + "br" || part.Name == W + "cr") text.Append('\n');
                else if (part.Name == W + "noBreakHyphen") text.Append('-');
            }
            if (text.Length == 0) continue;
            var look = r.Element(W + "rPr");
            var run = new LookRun(text.ToString(), On(look?.Element(W + "b")), On(look?.Element(W + "i")));
            if (runs.Count > 0 && runs[^1] is var last && last.Bold == run.Bold && last.Italic == run.Italic) runs[^1] = last with { Text = last.Text + run.Text };   // Word cuts sentences up
            else runs.Add(run);
        }
        return runs;
    }

    // ---------------------------------------------------------------- PowerPoint
    private static LookDoc PowerPoint(ZipArchive zip)
    {
        const int mostSlides = 60;
        var doc = new LookDoc();
        var links = Links(zip, "ppt", "presentation.xml");
        var ids = (Load(zip, "ppt/presentation.xml") ?? throw new InvalidDataException("Not an Office file")).Element(P + "sldIdLst")?.Elements(P + "sldId").Select(s => (string)s.Attribute(R + "id")).ToList() ?? new();
        int number = 0;
        foreach (string id in ids)
        {
            number++;
            if (number > mostSlides || doc.Full) { doc.Cut = true; break; }
            if (id == null || !links.TryGetValue(id, out string part) || Load(zip, part) is not { } slide) continue;
            string title = null;
            var lines = new List<(string Text, int Level)>();
            foreach (var shape in slide.Descendants(P + "sp").Where(s => !s.Ancestors(Compat + "Fallback").Any()))
            {
                var kind = (string)shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph")?.Attribute("type");
                if (kind is "sldNum" or "dt" or "ftr") continue;
                var text = shape.Descendants(A + "p").Select(p => (Text: Words(p), Level: (int?)p.Element(A + "pPr")?.Attribute("lvl") ?? 0)).Where(t => t.Text.Trim().Length > 0).ToList();
                if (title == null && kind is "title" or "ctrTitle") title = string.Join(" ", text.Select(t => t.Text.Trim()));
                else lines.AddRange(text);
            }
            foreach (var row in slide.Descendants(A + "tr")) lines.Add((string.Join("  ·  ", row.Elements(A + "tc").Select(c => string.Join(" ", c.Descendants(A + "p").Select(Words)))), 0));
            doc.Add(LookKind.Heading, number + (string.IsNullOrWhiteSpace(title) ? "" : ". " + title), 2);
            foreach (var (text, level) in lines) doc.Add(LookKind.Bullet, text.Trim(), 1 + Math.Clamp(level, 0, 5), "•");
        }
        return doc;
    }

    private static string Words(XElement paragraph) => string.Concat(paragraph.Descendants().Select(e => e.Name == A + "t" ? e.Value : e.Name == A + "br" ? " " : ""));

    // ---------------------------------------------------------------- Excel
    private enum Look { Plain, Date, Time, DateTime, Percent }

    private static LookDoc Excel(ZipArchive zip)
    {
        var book = Load(zip, "xl/workbook.xml") ?? throw new InvalidDataException("Not an Office file");
        var sheets = book.Element(S + "sheets")?.Elements(S + "sheet").Where(s => (string)s.Attribute("state") is null or "visible").ToList() ?? new();
        var doc = new LookDoc { Sheets = sheets.Select(s => (string)s.Attribute("name") ?? "").ToList() };
        if (sheets.Count == 0 || (string)sheets[0].Attribute(R + "id") is not { } id || !Links(zip, "xl", "workbook.xml").TryGetValue(id, out string part)) return doc;
        bool from1904 = (string)book.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";
        var looks = Looks(zip);

        var cells = new List<(int Row, int Column, string Text, bool Shared)>();
        using (var reader = Open(zip, part))
        {
            int row = 0;
            foreach (var r in Each(reader, S + "row"))
            {
                row = (int?)r.Attribute("r") ?? row + 1;
                if (row > LookDoc.MostRows) { doc.Cut = true; break; }
                int column = -1;
                foreach (var c in r.Elements(S + "c"))
                {
                    column = Column((string)c.Attribute("r")) ?? column + 1;
                    if (column >= LookDoc.MostColumns) { doc.Cut = true; break; }
                    string kind = (string)c.Attribute("t"), value = (string)c.Element(S + "v");
                    if (kind == "inlineStr") cells.Add((row, column, string.Concat(c.Descendants(S + "t").Select(t => t.Value)), false));
                    else if (value == null) continue;
                    else if (kind == "s") cells.Add((row, column, value, true));
                    else if (kind == "b") cells.Add((row, column, value == "1" ? "TRUE" : "FALSE", false));
                    else if (kind is "str" or "e") cells.Add((row, column, value, false));
                    else cells.Add((row, column, Number(value, (int?)c.Attribute("s") is { } s && s >= 0 && s < looks.Count ? looks[s] : Look.Plain, from1904), false));
                }
            }
        }
        if (cells.Count == 0) return doc;

        // Texts are kept apart from the cells, all in one list: only as far as these cells need it.
        var shared = new Dictionary<int, string>();
        var needed = cells.Where(c => c.Shared).Select(c => int.TryParse(c.Text, out int n) ? n : -1).ToHashSet();
        if (needed.Count > 0 && zip.GetEntry("xl/sharedStrings.xml") != null)
        {
            using var reader = Open(zip, "xl/sharedStrings.xml");
            int n = 0, last = needed.Max();
            foreach (var si in Each(reader, S + "si"))
            {
                if (needed.Contains(n)) shared[n] = string.Concat(si.Descendants(S + "t").Where(t => t.Parent.Name != S + "rPh").Select(t => t.Value));
                if (++n > last) break;
            }
        }
        int width = cells.Max(c => c.Column) + 1;
        var rows = Enumerable.Range(0, cells.Max(c => c.Row)).Select(_ => Enumerable.Repeat("", width).ToArray()).ToList();
        foreach (var c in cells) if (c.Row >= 1) rows[c.Row - 1][c.Column] = c.Shared ? int.TryParse(c.Text, out int n) && shared.TryGetValue(n, out string t) ? t : "" : c.Text;
        doc.Blocks.Add(new(LookKind.Table, Array.Empty<LookRun>()) { Rows = rows });
        return doc;
    }

    /// <summary>"C7" is column 2.</summary>
    private static int? Column(string cell)
    {
        int n = 0, i = 0;
        for (; cell != null && i < cell.Length && i < 4 && cell[i] is >= 'A' and <= 'Z'; i++) n = n * 26 + cell[i] - 'A' + 1;
        return n > 0 ? n - 1 : null;
    }

    /// <summary>For each cell style, whether its numbers are dates or percentages: in the file a date is only a number.</summary>
    private static List<Look> Looks(ZipArchive zip)
    {
        var styles = Load(zip, "xl/styles.xml");
        var own = new Dictionary<int, string>();
        foreach (var f in styles?.Element(S + "numFmts")?.Elements(S + "numFmt") ?? Enumerable.Empty<XElement>())
            if ((int?)f.Attribute("numFmtId") is { } n) own[n] = (string)f.Attribute("formatCode") ?? "";
        return (styles?.Element(S + "cellXfs")?.Elements(S + "xf") ?? Enumerable.Empty<XElement>()).Select(x => (int?)x.Attribute("numFmtId") ?? 0).Select(id =>
            own.TryGetValue(id, out string code) ? Of(code)
            : id switch { 9 or 10 => Look.Percent, >= 14 and <= 17 => Look.Date, >= 18 and <= 21 or >= 45 and <= 47 => Look.Time, 22 => Look.DateTime, _ => Look.Plain }).ToList();

        static Look Of(string code)
        {
            code = Regex.Replace(code.Split(';')[0], "\"[^\"]*\"|\\\\.|\\[[^\\]]*\\]", "").ToLowerInvariant();   // without texts, colours and countries
            bool date = code.Contains('y') || code.Contains('d'), time = code.Contains('h') || code.Contains('s');
            return date && time ? Look.DateTime : date ? Look.Date : time ? Look.Time : code.Contains('%') ? Look.Percent : Look.Plain;
        }
    }

    private static string Number(string value, Look look, bool from1904)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) return value;
        if (look == Look.Percent) return Math.Round(n * 100, 2).ToString(CultureInfo.CurrentCulture) + "%";
        if (look != Look.Plain && n is >= 0 and < 2_958_466)   // the end of the year 9999
        {
            try
            {
                var d = DateTime.FromOADate(n + (from1904 ? 1462 : 0));
                return d.ToString(look switch { Look.Date => "d", Look.Time => "t", _ => "g" }, CultureInfo.CurrentCulture);
            }
            catch (ArgumentException) { }
        }
        return Math.Round(n, 10) is var short10 && Math.Abs(n) < 1e15 ? short10.ToString("0.##########", CultureInfo.CurrentCulture) : n.ToString(CultureInfo.CurrentCulture);
    }
}
