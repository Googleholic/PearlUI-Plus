using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;
using Forms = System.Windows.Forms;

namespace PearUI.MenuBar;

/// <summary>
/// The see-through menu bar, as on a Mac: no surface at all, just the text and icons over the wallpaper, dark on a light wallpaper and
/// white on a dark one whatever the theme is. Only when the bar has its own strip of the screen: an auto-hiding bar slides over windows,
/// where nothing is sure to be readable, and keeps its frosted surface.
/// </summary>
internal static class ClearBar
{
    private static bool Wanted => Backdrop.BlurAvailable && !SettingsStore.Current.MenuBarAutoHide;

    public static SurfaceKind Kind => Wanted ? SurfaceKind.Clear : SurfaceKind.Bar;

    public static void Attach(MenuBarWindow bar, Forms.Screen screen)
    {
        if (bar.Kind != SurfaceKind.Clear) return;
        string seen = null;
        int failed = 0;
        bool closed = false;
        var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };   // Windows writes the picture in steps
        async void Update()
        {
            soon.Stop();
            try
            {
                string path = WallpaperOf(screen);
                string picture = path + "|" + (path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0) + "|" + screen.Bounds.Size;
                string key = picture + "|" + ThemeManager.IsDark;
                if (key == seen) return;
                seen = key;
                double light;
                if (path == null) light = ThemeManager.IsDark ? 0 : 1;
                else
                {
                    var size = screen.Bounds.Size;
                    double height = MenuBarWindow.BarHeight * Win32.GetScaleForScreen(screen);
                    if (!Read.TryGetValue(picture, out var reading))
                    {
                        if (Read.Count > 8) Read.Clear();
                        // Reading a picture can take a moment, so not on the thread that draws the bar.
                        Read[picture] = reading = Task.Run(() => TopBrightness(path, size.Width, size.Height, height));
                    }
                    try { light = await reading; }
                    catch (Exception quiet)
                    {
                        // Still being written, most likely: the bar stays as it is, and it is tried again a few times.
                        ErrorLog.Note(quiet);
                        Read.Remove(picture);
                        if (seen != key || closed) return;
                        seen = null;
                        if (++failed <= 5) soon.Start();
                        return;
                    }
                }
                failed = 0;
                if (seen == key && !closed) Ink(bar, dark: light > 0.58);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        }

        Ink(bar, dark: !ThemeManager.IsDark);
        soon.Tick += (_, _) => Update();
        void Changed() => bar.Dispatcher.BeginInvoke(() => { if (!closed) { soon.Stop(); soon.Start(); } });
        Watch();
        WallpaperChanged += Changed;
        ThemeManager.ThemeChanged += Changed;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = _watch.Watching ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(15) };   // in case a change went unnoticed
        timer.Tick += (_, _) => { if (bar.IsVisible) Update(); };
        timer.Start();
        bar.Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
            soon.Stop();
            WallpaperChanged -= Changed;
            ThemeManager.ThemeChanged -= Changed;
        };
        Update();
    }

    /// <summary>How light each picture is, for the bars of every display of the same size. UI thread only.</summary>
    private static readonly Dictionary<string, Task<double>> Read = new();

    private static event Action WallpaperChanged;
    private static RegistryWatcher _watch;

    /// <summary>Windows notes every new wallpaper here, also the next one of a slide show.</summary>
    private static void Watch() =>
        _watch ??= new RegistryWatcher(Microsoft.Win32.Registry.CurrentUser, @"Control Panel\Desktop", () => WallpaperChanged?.Invoke());

    private static void Ink(MenuBarWindow bar, bool dark)
    {
        Color C(byte a) => dark ? Color.FromArgb(a, 0, 0, 0) : Color.FromArgb(a, 255, 255, 255);
        void Set(string key, byte alpha) { var b = new SolidColorBrush(C(alpha)); b.Freeze(); bar.Resources[key] = b; }
        Set("Brush.Text", dark ? (byte)0xE6 : (byte)0xFF);
        Set("Brush.SecondaryText", 0xA0);
        Set("Brush.Hover", 0x2A);
        Set("Brush.Pressed", 0x40);
        Set("Brush.Separator", 0);   // no line under a bar that has no surface
        // A breath of the opposite colour from the top edge, for the text over a busy part of the wallpaper.
        byte shade = dark ? (byte)0xFF : (byte)0x00;
        var g = new LinearGradientBrush(Color.FromArgb(dark ? (byte)0x38 : (byte)0x48, shade, shade, shade), Color.FromArgb(0x01, shade, shade, shade), 90);
        g.Freeze();
        bar.Background = g;
    }

    /// <summary>How light the wallpaper is behind the bar: 0 black .. 1 white. Throws when the picture can't be read. Assumes "Fill", which is also close enough for the other fits.</summary>
    private static double TopBrightness(string path, int width, int height, double bar)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;   // Windows writes a new wallpaper to the same file
        bmp.UriSource = new Uri(path);
        bmp.DecodePixelWidth = 480;
        bmp.EndInit();
        var px = new FormatConvertedBitmap(bmp, PixelFormats.Bgr32, null, 0);
        double scale = Math.Max((double)width / px.PixelWidth, (double)height / px.PixelHeight);
        int x = (int)Math.Max(0, (px.PixelWidth - width / scale) / 2), y = (int)Math.Max(0, (px.PixelHeight - height / scale) / 2);
        int w = Math.Max(1, Math.Min((int)(width / scale), px.PixelWidth - x)), h = Math.Max(1, Math.Min((int)Math.Ceiling(bar / scale), px.PixelHeight - y));
        var data = new byte[w * h * 4];
        px.CopyPixels(new Int32Rect(x, y, w, h), data, w * 4, 0);
        double sum = 0;
        for (int i = 0; i < data.Length; i += 4) sum += 0.114 * data[i] + 0.587 * data[i + 1] + 0.299 * data[i + 2];
        return sum / (w * h) / 255;
    }

    // ---------------------------------------------------------------- the wallpaper of one display
    private static string WallpaperOf(Forms.Screen screen)
    {
        try
        {
            var all = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                for (uint i = 0, n = all.GetMonitorDevicePathCount(); i < n; i++)
                {
                    string id = all.GetMonitorDevicePathAt(i);
                    if (all.GetMonitorRECT(id, out var r) != 0 || r.Left != screen.Bounds.Left || r.Top != screen.Bounds.Top) continue;
                    if (all.GetWallpaper(id, out string path) == 0 && File.Exists(path)) return path;
                }
            }
            finally { Marshal.ReleaseComObject(all); }
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        return DesktopWallpaper.CurrentPath();
    }

    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")] private class DesktopWallpaperClass { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
        uint GetMonitorDevicePathCount();
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, out Win32.RECT rect);
    }
}
