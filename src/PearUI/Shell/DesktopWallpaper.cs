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

    // ---- each monitor's own, for workspaces ----
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string file);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Native.Win32.RECT rect);
    }

    private static IDesktopWallpaper Shell() =>
        (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")));

    private static readonly string Themes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes");

    /// <summary>One of Windows' own copies of the wallpaper, which it overwrites with every new one.</summary>
    public static bool IsWindowsCopy(string path) =>
        path != null && path.StartsWith(Themes + "\\", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path).StartsWith("Transcoded", StringComparison.OrdinalIgnoreCase);

    /// <summary>The picture on each connected monitor, on the desktop in front, as files that will still be that picture later. Null when Windows does not answer.</summary>
    public static List<(string Monitor, string File)> Monitors()
    {
        try
        {
            var w = Shell();
            if (w.GetMonitorDevicePathCount(out uint n) != 0) return null;
            var all = new List<(string Monitor, string File)>();
            for (uint i = 0; i < n; i++)
            {
                // Windows also lists monitors that were connected once.
                if (w.GetMonitorDevicePathAt(i, out string monitor) != 0 || string.IsNullOrEmpty(monitor) || w.GetMonitorRECT(monitor, out _) != 0) continue;
                if (w.GetWallpaper(monitor, out string file) != 0) return null;
                all.Add((monitor, file ?? ""));
            }
            bool one = all.All(m => string.Equals(m.File, all[0].File, StringComparison.OrdinalIgnoreCase));
            return all.Select((m, i) => (m.Monitor, Lasting(m.File, one ? -1 : i))).ToList();
        }
        catch { return null; }
    }

    /// <summary>When the picture's own file is gone, Windows' copy is all there is: that is kept in PearUI's folder.</summary>
    private static string Lasting(string file, int monitor)
    {
        if (file == "" || File.Exists(file) && !IsWindowsCopy(file)) return file;
        string copy = IsWindowsCopy(file) && File.Exists(file) ? file : Path.Combine(Themes, monitor < 0 ? "TranscodedWallpaper" : $"Transcoded_{monitor:000}");
        return File.Exists(copy) ? Keep(copy, Path.Combine(Core.SettingsStore.Folder, "Wallpapers")) : file;
    }

    internal static string Keep(string copy, string folder)
    {
        var info = new FileInfo(copy);
        string to = Path.Combine(folder, $"original-{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}.jpg");
        Directory.CreateDirectory(folder);
        if (!File.Exists(to)) File.Copy(copy, to);
        return to;
    }

    /// <summary>One file for all monitors.</summary>
    public static bool Set(string file)
    {
        try { return Shell().SetWallpaper(null, file) == 0; }
        catch { return false; }
    }

    /// <summary>Puts back what <see cref="Monitors"/> gave. A monitor that is no longer connected is skipped.</summary>
    public static bool SetMonitors(IEnumerable<(string Monitor, string File)> pictures)
    {
        try
        {
            var w = Shell();
            bool ok = true;
            foreach (var (monitor, file) in pictures)
                if (w.GetMonitorRECT(monitor, out _) == 0) ok &= w.SetWallpaper(monitor, file) == 0;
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
