using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PearUI.Shell;

/// <summary>The picture Windows currently uses as the desktop wallpaper.</summary>
internal static class DesktopWallpaper
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint action, uint param, StringBuilder value, uint flags);

    /// <summary>The wallpaper's file (Windows' transcoded copy when the path can't be read), or null.</summary>
    public static string CurrentPath()
    {
        try
        {
            var sb = new StringBuilder(520);
            string path = SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0) ? sb.ToString() : "";
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return File.Exists(path) ? path : null;
        }
        catch { return null; }
    }

    // ---- setting it, for workspaces on a Windows that cannot give each desktop its own ----
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string file);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
    }

    private static IDesktopWallpaper Shell() =>
        (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")));

    /// <summary>Every monitor's picture as "monitor|file" lines, for <see cref="WriteAll"/>.</summary>
    public static string ReadAll()
    {
        try
        {
            var w = Shell();
            var lines = new List<string>();
            if (w.GetMonitorDevicePathCount(out uint n) == 0)
                for (uint i = 0; i < n; i++)
                    if (w.GetMonitorDevicePathAt(i, out string monitor) == 0 && w.GetWallpaper(monitor, out string file) == 0) lines.Add(monitor + "|" + file);
            return string.Join("\n", lines);
        }
        catch { return null; }
    }

    /// <summary>Takes one file for all monitors, or what <see cref="ReadAll"/> gave.</summary>
    public static bool WriteAll(string what)
    {
        if (string.IsNullOrEmpty(what)) return false;
        try
        {
            var w = Shell();
            if (!what.Contains('|')) return w.SetWallpaper(null, what) == 0;
            bool ok = true;
            foreach (string line in what.Split('\n'))
            {
                int bar = line.LastIndexOf('|');
                if (bar > 0 && bar < line.Length - 1) ok &= w.SetWallpaper(line[..bar], line[(bar + 1)..]) == 0;
            }
            return ok;
        }
        catch { return false; }
    }

    /// <summary>A frozen image scaled down to <paramref name="decodeWidth"/> pixels wide, or null when it can't be read.</summary>
    public static ImageSource Load(int decodeWidth)
    {
        try
        {
            var sb = new StringBuilder(520);
            string path = SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0) ? sb.ToString() : "";
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return LoadFile(path, decodeWidth);
        }
        catch { return null; }
    }

    public static ImageSource LoadFile(string path, int decodeWidth)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
