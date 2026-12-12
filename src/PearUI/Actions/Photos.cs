using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Core;

namespace PearUI.Actions;

/// <summary>Converting, resizing and turning pictures with Windows' own imaging. Every call works on the thread it is made on.</summary>
internal static class Photos
{
    private sealed record Picture(BitmapSource Pixels, BitmapMetadata Metadata, IReadOnlyList<ColorContext> Colors, bool Jpeg) { }

    /// <summary>The picture the right way up, whatever way the camera was held.</summary>
    private static Picture Open(Stream from)
    {
        var decoder = BitmapDecoder.Create(from, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        BitmapMetadata meta = null;
        try { meta = frame.Metadata as BitmapMetadata; } catch { }
        IReadOnlyList<ColorContext> colors = null;
        try { colors = frame.ColorContexts; } catch { }
        return new Picture(Upright(frame, Orientation(meta)), meta, colors, decoder is JpegBitmapDecoder);
    }

    private static int Orientation(BitmapMetadata meta)
    {
        try { return meta?.GetQuery("System.Photo.Orientation") is ushort o ? o : 1; } catch { return 1; }
    }

    private static BitmapSource Upright(BitmapSource s, int orientation)
    {
        bool mirrored = orientation is 2 or 4 or 5 or 7;
        int turn = orientation switch { 3 or 4 => 180, 5 or 8 => 270, 6 or 7 => 90, _ => 0 };
        if (mirrored) s = new TransformedBitmap(s, new ScaleTransform(-1, 1));
        return turn == 0 ? s : new TransformedBitmap(s, new RotateTransform(turn));
    }

    private static FileStream Read(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static void Convert(string path, string to, int quality = 92)
    {
        using var from = Read(path);
        var p = Open(from);
        Write(p.Pixels, p, to, quality);
    }

    /// <param name="side">The longest side of the result, in pixels.</param>
    public static void Resize(string path, string to, int side)
    {
        using var from = Read(path);
        var p = Open(from);
        double k = (double)side / Math.Max(p.Pixels.PixelWidth, p.Pixels.PixelHeight);
        if (k >= 1) throw new NothingToDo(Loc.F("It is already smaller than {0} px.", side));
        // Through a format with room for the in-between colours: a picture with a palette would come out speckled.
        BitmapSource s = p.Pixels.Format.Palettized() ? new FormatConvertedBitmap(p.Pixels, PixelFormats.Bgra32, null, 0) : p.Pixels;
        Write(new TransformedBitmap(s, new ScaleTransform(k, k)), p, to, 90);
    }

    public static void Rotate(string path, string to, int degrees)
    {
        using var from = Read(path);
        var p = Open(from);
        Write(new TransformedBitmap(p.Pixels, new RotateTransform(degrees)), p, to, 95);
    }

    private static bool Palettized(this PixelFormat f) => f == PixelFormats.Indexed1 || f == PixelFormats.Indexed2 || f == PixelFormats.Indexed4 || f == PixelFormats.Indexed8 || f == PixelFormats.BlackWhite;

    private static void Write(BitmapSource pixels, Picture p, string to, int quality)
    {
        string ext = Path.GetExtension(to).ToLowerInvariant();
        bool jpeg = ext is ".jpg" or ".jpeg" or ".jfif";
        if (jpeg) pixels = OnWhite(pixels);
        pixels = Held(pixels);
        var colors = p.Colors == null || !SameKind(pixels, p.Pixels) ? null : new System.Collections.ObjectModel.ReadOnlyCollection<ColorContext>(p.Colors.ToList());
        // Some cameras write descriptions Windows can read but not write back: then the picture goes without.
        try { Encode(Describe(p, jpeg)); }
        catch (Exception ex) when (p.Metadata != null && ex is not IOException and not UnauthorizedAccessException) { Encode(null); }

        void Encode(BitmapMetadata meta)
        {
            BitmapEncoder encoder = ext switch
            {
                ".png" => new PngBitmapEncoder(),
                ".bmp" => new BmpBitmapEncoder(),
                ".tif" or ".tiff" => new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw },
                _ => new JpegBitmapEncoder { QualityLevel = quality },
            };
            encoder.Frames.Add(BitmapFrame.Create(pixels, null, meta, ext == ".bmp" ? null : colors));
            using var file = new FileStream(to, FileMode.Create, FileAccess.ReadWrite);
            encoder.Save(file);
        }
    }

    /// <summary>A colour profile only fits pixels with the channels it was made for (not a CMYK one that was turned into RGB).</summary>
    private static bool SameKind(BitmapSource a, BitmapSource b) => (b.Format == PixelFormats.Cmyk32) == (a.Format == PixelFormats.Cmyk32) && b.Format.Gray() == a.Format.Gray();
    private static bool Gray(this PixelFormat f) => f == PixelFormats.Gray8 || f == PixelFormats.Gray16 || f == PixelFormats.Gray2 || f == PixelFormats.Gray4 || f == PixelFormats.Gray32Float;

    /// <summary>Reads the pixels once, here, so a bad file fails before anything is written.</summary>
    private static BitmapSource Held(BitmapSource s)
    {
        var b = new CachedBitmap(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        b.Freeze();
        return b;
    }

    /// <summary>JPEG has no transparency; what was see-through becomes white, not black.</summary>
    private static BitmapSource OnWhite(BitmapSource s)
    {
        if (!(s.Format == PixelFormats.Bgra32 || s.Format == PixelFormats.Pbgra32 || s.Format == PixelFormats.Rgba64 || s.Format == PixelFormats.Prgba64 ||
              s.Format == PixelFormats.Rgba128Float || s.Format == PixelFormats.Prgba128Float || s.Format.Palettized())) return s;
        var b = new FormatConvertedBitmap(s, PixelFormats.Pbgra32, null, 0);
        int stride = b.PixelWidth * 4;
        var row = new byte[stride];
        var result = new WriteableBitmap(b.PixelWidth, b.PixelHeight, s.DpiX, s.DpiY, PixelFormats.Bgr32, null);
        for (int y = 0; y < b.PixelHeight; y++)
        {
            var line = new Int32Rect(0, y, b.PixelWidth, 1);
            b.CopyPixels(line, row, stride, 0);
            for (int x = 0; x < stride; x += 4)
            {
                int add = 255 - row[x + 3];
                row[x] = (byte)(row[x] + add);
                row[x + 1] = (byte)(row[x + 1] + add);
                row[x + 2] = (byte)(row[x + 2] + add);
                row[x + 3] = 255;
            }
            result.WritePixels(line, row, stride, 0);
        }
        return result;
    }

    /// <summary>Everything the camera wrote when both are JPEG; otherwise (each format keeps it its own way) the date, the camera and whose it is.</summary>
    private static BitmapMetadata Describe(Picture p, bool jpeg)
    {
        if (p.Metadata == null || !jpeg) return null;
        if (p.Jpeg)
        {
            var all = p.Metadata.Clone();
            // The pixels are the right way up now, and the small preview in the file is of the old picture.
            if (Orientation(all) != 1) all.SetQuery("/app1/ifd/{ushort=274}", (ushort)1);
            foreach (string gone in new[] { "/app1/thumb", "/app1/ifd/exif/{ushort=40962}", "/app1/ifd/exif/{ushort=40963}" })
                try { if (all.ContainsQuery(gone)) all.RemoveQuery(gone); } catch { }
            return all;
        }
        var basics = new BitmapMetadata("jpg");
        foreach (string name in new[] { "System.Photo.DateTaken", "System.Photo.CameraManufacturer", "System.Photo.CameraModel", "System.Copyright", "System.Author", "System.Title" })
            try { if (p.Metadata.GetQuery(name) is { } v) basics.SetQuery(name, v); } catch { }
        return basics;
    }

    /// <summary>The picture as PNG data in ordinary (sRGB) colours, for ffmpeg.</summary>
    public static byte[] Png(string path)
    {
        using var from = Read(path);
        var encoder = new PngBitmapEncoder { Interlace = PngInterlaceOption.Off };
        encoder.Frames.Add(BitmapFrame.Create(Plain(Open(from), PixelFormats.Bgra32)));
        using var to = new MemoryStream();
        encoder.Save(to);
        return to.ToArray();
    }

    private static BitmapSource Plain(Picture p, PixelFormat format)
    {
        var s = p.Pixels;
        if (p.Colors is { Count: > 0 })
            try { return Held(new ColorConvertedBitmap(s, p.Colors[0], new ColorContext(PixelFormats.Bgra32), format)); } catch { }
        return Held(s.Format == format ? s : new FormatConvertedBitmap(s, format, null, 0));
    }

    /// <summary>JPEG data for a page of a PDF: the file's own when it can go in as it is.</summary>
    public static (byte[] Data, int Width, int Height, bool Gray) ForPdf(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".jfif")
        {
            var data = File.ReadAllBytes(path);
            int orientation;
            using (var m = new MemoryStream(data))
                orientation = Orientation(BitmapDecoder.Create(m, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0].Metadata as BitmapMetadata);
            if (orientation <= 1 && PdfWriter.JpegSize(data) is { Channels: 1 or 3 } size)
            {
                PhotoLocation.Strip(data);   // nobody expects a PDF to say where it was taken
                return (data, size.Width, size.Height, size.Channels == 1);
            }
        }
        using var from = Read(path);
        var p = Open(from);
        // White first: a see-through PNG has no colours of its own to convert behind it.
        var pixels = Plain(p with { Pixels = OnWhite(p.Pixels) }, PixelFormats.Bgr24);
        var encoder = new JpegBitmapEncoder { QualityLevel = 93 };
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var to = new MemoryStream();
        encoder.Save(to);
        return (to.ToArray(), pixels.PixelWidth, pixels.PixelHeight, false);
    }

    public static void RemoveLocation(string path, string to)
    {
        var data = File.ReadAllBytes(path);
        if (PhotoLocation.Strip(data) == 0)
        {
            if (HasLocation(data)) throw new InvalidOperationException(Loc.T("The location in this kind of picture can't be removed."));
            throw new NothingToDo(Loc.T("There is no location in it."));
        }
        // Never say it is gone without looking.
        if (HasLocation(data)) throw new InvalidOperationException(Loc.T("The location in this kind of picture can't be removed."));
        File.WriteAllBytes(to, data);
    }

    private static bool HasLocation(byte[] data)
    {
        try
        {
            using var m = new MemoryStream(data);
            var meta = BitmapDecoder.Create(m, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None).Frames[0].Metadata as BitmapMetadata;
            return meta?.GetQuery("System.GPS.Latitude") != null || meta?.GetQuery("System.GPS.Longitude") != null;
        }
        catch { return false; }
    }
}
