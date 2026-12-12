using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Actions;
using PearUI.Core;

namespace PearUI.Screenshots;

/// <summary>Where screenshots go: the Screenshots folder Windows uses, and the clipboard.</summary>
internal static class ShotStore
{
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

    /// <summary>The person's own Screenshots folder, wherever they have moved it to.</summary>
    public static string Folder
    {
        get
        {
            if (SHGetKnownFolderPath(new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F"), 0, IntPtr.Zero, out IntPtr p) == 0)
            {
                string path = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(path)) return path;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        }
    }

    /// <summary>Saves a new screenshot and returns where it went.</summary>
    public static string SaveNew(BitmapSource picture)
    {
        string folder = Folder;
        Directory.CreateDirectory(folder);
        string path = FreeName.In(folder, ShotTarget.FileName(DateTime.Now), ".png");
        Write(picture, path);
        return path;
    }

    /// <summary>Writes a picture whole or not at all: an interrupted save never leaves half a file in place of the old one.</summary>
    public static void Write(BitmapSource picture, string path)
    {
        bool jpeg = Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        string part = FreeName.Part(path);
        try
        {
            using (var file = File.Create(part)) encoder.Save(file);
            File.Move(part, path, overwrite: true);
        }
        catch { try { File.Delete(part); } catch (Exception quiet) { ErrorLog.Note(quiet); } throw; }
    }

    /// <summary>The picture in a file, read into memory so the file is free to be written again. Null when it can't be read.</summary>
    public static BitmapSource Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var plain = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            var result = new WriteableBitmap(plain);
            result.Freeze();
            return result;
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return null; }
    }

    /// <summary>The screenshot that was saved at about this moment (for the notification Snipping Tool shows), or null.</summary>
    public static string TakenAt(DateTime when)
    {
        try
        {
            return new DirectoryInfo(Folder).EnumerateFiles()
                .Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                .Select(f => (f.FullName, Off: Math.Abs((f.CreationTime - when).TotalSeconds)))
                .Where(f => f.Off < 20).OrderBy(f => f.Off).Select(f => f.FullName).FirstOrDefault();
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); return null; }
    }

    public static BitmapSource FromGdi(System.Drawing.Bitmap bmp)
    {
        IntPtr h = bmp.GetHbitmap();
        try
        {
            var picture = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            picture.Freeze();
            return picture;
        }
        finally { DeleteObject(h); }
    }

    public static System.Drawing.Bitmap ToGdi(BitmapSource picture)
    {
        using var stream = new MemoryStream();
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        encoder.Save(stream);
        using var read = new System.Drawing.Bitmap(stream);
        return new System.Drawing.Bitmap(read);   // a copy that doesn't need the stream
    }

    /// <summary>Puts a picture on the clipboard, as a plain bitmap and as a PNG (which browsers and chat apps prefer). Another program can hold the clipboard for a moment.</summary>
    public static async Task<bool> CopyAsync(BitmapSource picture)
    {
        var png = await Task.Run(() =>
        {
            var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            encoder.Save(stream);
            return stream;
        });
        var data = new DataObject();
        data.SetImage(picture);
        data.SetData("PNG", png, false);
        for (int i = 0; i < 8; i++)
        {
            try { Clipboard.SetDataObject(data, true); return true; }
            catch { await Task.Delay(80); }
        }
        return false;
    }
}
