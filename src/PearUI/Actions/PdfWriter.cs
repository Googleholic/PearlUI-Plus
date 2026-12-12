using System.Globalization;
using System.IO;
using System.Text;

namespace PearUI.Actions;

/// <summary>Writes a PDF with one JPEG on each page, filling it. JPEG data goes in as it is, so nothing is lost.</summary>
internal sealed class PdfWriter
{
    private const double LongSide = 842;   // points: the long side of A4

    private readonly Stream _to;
    private readonly List<long> _offsets = new() { 0, 0, 0 };   // object 0 does not exist; 1 is the catalog and 2 the list of pages, written last
    private readonly List<int> _pages = new();
    private long _at;

    public PdfWriter(Stream to)
    {
        _to = to;
        Text("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
    }

    /// <param name="gray">One channel instead of three.</param>
    public void AddPage(byte[] jpeg, int width, int height, bool gray = false)
    {
        double k = LongSide / Math.Max(width, height);
        string w = (width * k).ToString("0.##", CultureInfo.InvariantCulture), h = (height * k).ToString("0.##", CultureInfo.InvariantCulture);
        int image = Begin();
        Text($"<</Type/XObject/Subtype/Image/Width {width}/Height {height}/ColorSpace/{(gray ? "DeviceGray" : "DeviceRGB")}/BitsPerComponent 8/Filter/DCTDecode/Length {jpeg.Length}>>\nstream\n");
        _to.Write(jpeg);
        _at += jpeg.Length;
        Text("\nendstream\nendobj\n");
        string draw = $"q {w} 0 0 {h} 0 0 cm /I Do Q";
        int content = Begin();
        Text($"<</Length {draw.Length}>>\nstream\n{draw}\nendstream\nendobj\n");
        _pages.Add(Begin());
        Text($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 {w} {h}]/Resources<</XObject<</I {image} 0 R>>>>/Contents {content} 0 R>>\nendobj\n");
    }

    public void Finish()
    {
        _offsets[1] = _at;
        Text("1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj\n");
        _offsets[2] = _at;
        Text($"2 0 obj\n<</Type/Pages/Count {_pages.Count}/Kids[{string.Join(' ', _pages.Select(p => p + " 0 R"))}]>>\nendobj\n");
        long table = _at;
        var s = new StringBuilder($"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
        foreach (long o in _offsets.Skip(1)) s.Append(o.ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        Text(s + $"trailer\n<</Size {_offsets.Count}/Root 1 0 R>>\nstartxref\n{table}\n%%EOF\n");
    }

    private int Begin()
    {
        _offsets.Add(_at);
        Text($"{_offsets.Count - 1} 0 obj\n");
        return _offsets.Count - 1;
    }

    private void Text(string s)
    {
        var b = Encoding.Latin1.GetBytes(s);
        _to.Write(b);
        _at += b.Length;
    }

    /// <summary>The size and number of channels of a JPEG, from its own header; null when it is not a kind every PDF reader shows.</summary>
    public static (int Width, int Height, int Channels)? JpegSize(ReadOnlySpan<byte> b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        for (int at = 2; at + 9 < b.Length;)
        {
            if (b[at] != 0xFF) return null;
            byte kind = b[at + 1];
            if (kind == 0xFF) { at++; continue; }
            int length = b[at + 2] << 8 | b[at + 3];
            if (kind is 0xC0 or 0xC1 or 0xC2)
                return b[at + 4] == 8 ? (b[at + 7] << 8 | b[at + 8], b[at + 5] << 8 | b[at + 6], b[at + 9]) : null;
            if (kind is 0xDA or 0xD9 || length < 2) return null;
            at += 2 + length;
        }
        return null;
    }
}
