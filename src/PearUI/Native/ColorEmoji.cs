using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearUI.Native;

/// <summary>Draws an emoji in colour. WPF only draws the black outlines in the emoji font, so Direct2D does it.</summary>
internal static unsafe class ColorEmoji
{
    [DllImport("d2d1.dll")] private static extern int D2D1CreateFactory(int type, in Guid iid, IntPtr options, out IntPtr factory);
    [DllImport("dwrite.dll")] private static extern int DWriteCreateFactory(int type, in Guid iid, out IntPtr factory);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid cls, IntPtr outer, int context, in Guid iid, out IntPtr result);

    private const int Size = 64;
    private static readonly Dictionary<string, ImageSource> Cache = new();

    /// <summary>The picture, or null when it can't be made (then the plain character has to do). UI thread.</summary>
    public static ImageSource Get(string emoji)
    {
        if (Cache.TryGetValue(emoji, out var done)) return done;
        if (Cache.Count > 400) Cache.Clear();
        ImageSource image = null;
        try { image = Draw(emoji); } catch { }
        return Cache[emoji] = image;
    }

    private static void** Table(IntPtr com) => *(void***)com;
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [StructLayout(LayoutKind.Sequential)]
    private struct TargetProperties { public int Type, Format, AlphaMode; public float DpiX, DpiY; public int Usage, MinLevel; }

    private static IntPtr _d2d, _write, _wic;   // made once: a list of notifications or an emoji panel draws dozens in a row

    private static BitmapSource Draw(string text)
    {
        IntPtr bitmap = IntPtr.Zero, target = IntPtr.Zero, format = IntPtr.Zero, brush = IntPtr.Zero;
        try
        {
            if (_d2d == IntPtr.Zero) Check(D2D1CreateFactory(0, new Guid("06152247-6f50-465a-9245-118bfd3b6007"), IntPtr.Zero, out _d2d));
            if (_write == IntPtr.Zero) Check(DWriteCreateFactory(0, new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48"), out _write));
            if (_wic == IntPtr.Zero) Check(CoCreateInstance(new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a"), IntPtr.Zero, 1, new Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), out _wic));
            IntPtr d2d = _d2d, write = _write, wic = _wic;
            Guid pixels = new("6fddc324-4e03-4bfe-b185-3d77768dc910");   // 32 bit BGRA, premultiplied
            // The numbers are places in each interface's table of functions, counted in the Windows headers.
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, Guid*, int, IntPtr*, int>)Table(wic)[17])(wic, Size, Size, &pixels, 2 /*on load*/, &bitmap));   // CreateBitmap
            var p = new TargetProperties { Format = 87 /*B8G8R8A8*/, AlphaMode = 1 /*premultiplied*/, DpiX = 96, DpiY = 96 };
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, TargetProperties*, IntPtr*, int>)Table(d2d)[13])(d2d, bitmap, &p, &target));   // CreateWicBitmapRenderTarget
            fixed (char* font = "Segoe UI Emoji", locale = "en-us", chars = text)
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)Table(write)[15])(write, font, IntPtr.Zero, 400, 0, 5, 46, locale, &format));   // CreateTextFormat
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Table(format)[3])(format, 2);   // centred
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Table(format)[4])(format, 2);
                float* black = stackalloc float[4] { 0, 0, 0, 1 }, clear = stackalloc float[4] { 0, 0, 0, 0 }, box = stackalloc float[4] { 0, 0, Size, Size };
                Check(((delegate* unmanaged[Stdcall]<IntPtr, float*, IntPtr, IntPtr*, int>)Table(target)[8])(target, black, IntPtr.Zero, &brush));   // CreateSolidColorBrush
                ((delegate* unmanaged[Stdcall]<IntPtr, void>)Table(target)[48])(target);   // BeginDraw
                ((delegate* unmanaged[Stdcall]<IntPtr, float*, void>)Table(target)[47])(target, clear);
                ((delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, float*, IntPtr, int, int, void>)Table(target)[27])(target, chars, (uint)text.Length, format, box, brush, 4 /*colour fonts*/, 0);   // DrawText
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)Table(target)[49])(target, IntPtr.Zero, IntPtr.Zero));   // EndDraw
            }
            var data = new byte[Size * Size * 4];
            fixed (byte* d = data)
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, byte*, int>)Table(bitmap)[7])(bitmap, IntPtr.Zero, Size * 4, (uint)data.Length, d));   // CopyPixels
            var image = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Pbgra32, null, data, Size * 4);
            image.Freeze();
            return image;
        }
        finally { foreach (IntPtr com in new[] { brush, format, target, bitmap }) if (com != IntPtr.Zero) Marshal.Release(com); }
    }
}
