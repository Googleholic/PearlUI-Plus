using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace PearUI.Actions;

/// <summary>
/// Takes the GPS position out of a picture without touching the picture itself: the bytes that hold it are blanked where they are,
/// so nothing is compressed again and the camera, the date and the copyright stay.
/// </summary>
internal static class PhotoLocation
{
    /// <summary>Blanks every position found (the embedded previews of a phone or Sony photo have their own). Returns how many there were.</summary>
    public static int Strip(byte[] file)
    {
        int found = 0;
        if (IsPng(file)) return StripPng(file);
        if (IsTiff(file)) found += StripTiff(file.AsSpan());
        foreach (int at in Find(file, "Exif\0\0"u8.ToArray()))
            if (at + 14 < file.Length && IsTiff(file.AsSpan(at + 6))) found += StripTiff(file.AsSpan(at + 6));
        if (IsWebp(file))
            foreach (int at in Find(file, "EXIF"u8.ToArray()))
                if (at + 16 < file.Length && IsTiff(file.AsSpan(at + 8))) found += StripTiff(file.AsSpan(at + 8));
        return found + StripXmp(file);
    }

    private static bool IsTiff(ReadOnlySpan<byte> b) => b.Length > 8 && (b[..4].SequenceEqual("II*\0"u8) || b[..4].SequenceEqual("MM\0*"u8));
    private static bool IsPng(byte[] b) => b.Length > 8 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
    private static bool IsWebp(byte[] b) => b.Length > 12 && b.AsSpan(0, 4).SequenceEqual("RIFF"u8) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8);

    private static List<int> Find(byte[] data, byte[] what)
    {
        var list = new List<int>();
        for (int at = 0; ;)
        {
            int i = data.AsSpan(at).IndexOf(what);
            if (i < 0) return list;
            list.Add(at + i);
            at += i + what.Length;
        }
    }

    /// <summary>Every directory of a TIFF block: the GPS directory is emptied, with the values it points at.</summary>
    private static int StripTiff(Span<byte> t)
    {
        bool little = t[0] == 'I';
        int found = 0;
        var seen = new HashSet<uint>();
        uint next = U32(t, 4, little);
        while (next != 0 && next + 2 <= t.Length && seen.Add(next) && seen.Count < 100)
        {
            int count = U16(t, (int)next, little), start = (int)next + 2;
            if (start + count * 12 + 4 > t.Length) break;
            for (int i = 0; i < count; i++)
                if (U16(t, start + i * 12, little) == 0x8825 && Blank(t, U32(t, start + i * 12 + 8, little), little)) found++;
            next = U32(t, start + count * 12, little);
        }
        return found;
    }

    private static readonly int[] Sizes = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8 };

    private static bool Blank(Span<byte> t, uint ifd, bool little)
    {
        if (ifd < 8 || ifd + 2 > t.Length) return false;
        int count = U16(t, (int)ifd, little), start = (int)ifd + 2;
        if (count == 0 || start + (long)count * 12 > t.Length) return false;
        for (int i = 0; i < count; i++)
        {
            int at = start + i * 12, type = U16(t, at + 2, little);
            long size = type < Sizes.Length ? (long)Sizes[type] * U32(t, at + 4, little) : 0;
            uint where = U32(t, at + 8, little);
            if (size > 4 && where >= 8 && where + size <= t.Length) t.Slice((int)where, (int)size).Clear();
        }
        // No entries left. The directory stays in place, so nothing else in the block moves.
        t.Slice((int)ifd, 2 + count * 12).Clear();
        return true;
    }

    private static int U16(ReadOnlySpan<byte> b, int at, bool little) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt16BigEndian(b[at..]);
    private static uint U32(ReadOnlySpan<byte> b, int at, bool little) => little ? BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt32BigEndian(b[at..]);

    // exif:GPSLatitude="…" or <exif:GPSLatitude>…</exif:GPSLatitude>, as Lightroom and phones write it.
    private static readonly Regex XmpGps = new(@"\b[\w-]+:GPS\w+\s*=\s*(""[^""]*""|'[^']*')|<([\w-]+:GPS\w+)\b[^>]*?(/>|>.*?</\2\s*>)", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>The same position in the XML description. Blanked with spaces, which leaves the XML valid and the file as long as it was.</summary>
    private static int StripXmp(byte[] file)
    {
        int found = 0;
        foreach (int at in Find(file, "<x:xmpmeta"u8.ToArray()))
        {
            int length = file.AsSpan(at).IndexOf("</x:xmpmeta>"u8);
            if (length < 0) continue;
            string xml = Encoding.Latin1.GetString(file, at, length);   // one character for each byte, so places match
            foreach (Match m in XmpGps.Matches(xml)) { file.AsSpan(at + m.Index, m.Length).Fill((byte)' '); found++; }
        }
        return found;
    }

    /// <summary>PNG puts a checksum on each part, so the checksum of the changed ones is made again.</summary>
    private static int StripPng(byte[] file)
    {
        int found = 0;
        for (int at = 8; at + 12 <= file.Length;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            if (length > file.Length - at - 12) break;
            var type = file.AsSpan(at + 4, 4);
            var data = file.AsSpan(at + 8, (int)length);
            int here = 0;
            if (type.SequenceEqual("eXIf"u8) && IsTiff(data)) here = StripTiff(data);
            else if (type.SequenceEqual("iTXt"u8))
            {
                var part = data.ToArray();
                here = StripXmp(part);
                part.CopyTo(data);
            }
            if (here > 0)
            {
                BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at + 8 + (int)length), Crc(file.AsSpan(at + 4, 4 + (int)length)));
                found += here;
            }
            at += 12 + (int)length;
        }
        return found;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return ~c;
    }
}
