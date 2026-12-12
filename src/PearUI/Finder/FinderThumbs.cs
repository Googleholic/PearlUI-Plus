using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearUI.Native;

namespace PearUI.Finder;

/// <summary>
/// The pictures of files in Finder. A folder can hold ten thousand photos, so only what is on screen is loaded, what scrolled away before its
/// turn is skipped, and the memory for what was seen is limited. Files in the cloud get the icon of their kind (see <see cref="CloudFiles"/>).
/// </summary>
internal static class FinderThumbs
{
    private const long MemoryLimit = 96L * 1024 * 1024;

    // The shell's thumbnail handlers want STA threads.
    private static readonly BlockingCollection<Action> Queue = new();
    private static int _started;

    private static void Run(Action job)
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            for (int i = 0; i < 3; i++)
            {
                var t = new Thread(() => { foreach (var j in Queue.GetConsumingEnumerable()) try { j(); } catch { } }) { IsBackground = true, Name = "PearUI.Finder.Thumbs" + i };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        Queue.Add(job);
    }

    // ---- what was loaded, the least recently used forgotten first
    private static readonly LinkedList<(string Key, ImageSource Image, long Bytes)> Recent = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image, long Bytes)>> Known = new(StringComparer.OrdinalIgnoreCase);
    private static long _bytes;

    private static string Key(FinderItem it, int size) => it.Path + "|" + size + "|" + it.Modified.Ticks + "|" + it.Size;

    public static ImageSource TryGet(FinderItem it, int size)
    {
        lock (Known)
        {
            if (!Known.TryGetValue(Key(it, size), out var node)) return null;
            Recent.Remove(node);
            Recent.AddFirst(node);
            return node.Value.Image;
        }
    }

    private static void Keep(string key, ImageSource img)
    {
        long bytes = img is BitmapSource b ? (long)b.PixelWidth * b.PixelHeight * 4 : 4096;
        lock (Known)
        {
            if (Known.ContainsKey(key)) return;
            Known[key] = Recent.AddFirst((key, img, bytes));
            _bytes += bytes;
            while (_bytes > MemoryLimit && Recent.Last is { } last)
            {
                Recent.RemoveLast();
                Known.Remove(last.Value.Key);
                _bytes -= last.Value.Bytes;
            }
        }
    }

    /// <param name="wanted">Asked when its turn comes: false when the item is no longer on screen.</param>
    /// <param name="done">Called on the UI thread.</param>
    public static void Request(FinderItem it, int size, Func<bool> wanted, Action<ImageSource> done)
    {
        var ui = System.Windows.Application.Current.Dispatcher;
        Run(() =>
        {
            if (!wanted()) return;
            var img = Load(it.Path, size);
            if (img == null) return;
            Keep(Key(it, size), img);
            ui.BeginInvoke(() => done(img));
        });
    }

    /// <summary>A picture of what is inside when Windows can make one, otherwise the file's icon. Slow: never on the UI thread.</summary>
    public static ImageSource Load(string path, int size)
    {
        bool cloud = CloudFiles.Is(path);
        return (cloud ? null : Picture(path, size)) ?? Icon(path, cloud, size);
    }

    // Kinds whose icon is inside the file itself; for all others one file's icon does for every file of that kind.
    private static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".lnk", ".ico", ".url", ".scr", ".cur", ".ani", ".msc", ".appref-ms", ".library-ms", ".website", ".cpl", ".theme", "" };
    private static readonly ConcurrentDictionary<string, ImageSource> KindIcons = new(StringComparer.OrdinalIgnoreCase);

    private static ImageSource Icon(string path, bool cloud, int size)
    {
        // A file in the cloud gets the icon of its kind even when it has one of its own.
        bool shared = cloud || !OwnIcon.Contains(Path.GetExtension(path));
        int px = size > 192 ? 256 : 64;
        string key = Path.GetExtension(path) + "|" + px + (cloud ? "|cloud" : "");
        if (shared && KindIcons.TryGetValue(key, out var known)) return known;
        ImageSource img = null;
        try { img = cloud ? KindIcon(Path.GetExtension(path)) : ShellIcons.Get(path, px); } catch { }
        if (img != null && shared) KindIcons[key] = img;
        return img;
    }

    // ---------------------------------------------------------------- Windows' side
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap); }
    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        void Add(); void ReplaceIcon(); void SetOverlayImage(); void Replace(); void AddMasked(); void Draw(); void Remove();   // not used: only their places count
        [PreserveSig] int GetIcon(int index, int flags, out IntPtr icon);
    }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int which, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IImageList list);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    /// <summary>Windows' thumbnail (a photo, a frame of a video, a page), no larger than <paramref name="size"/>, or null.</summary>
    private static ImageSource Picture(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return null;
        try
        {
            const int ThumbnailOnly = 0x8;
            if (factory.GetImage(new SIZE { cx = size, cy = size }, ThumbnailOnly, out IntPtr bitmap) != 0 || bitmap == IntPtr.Zero) return null;
            try
            {
                var img = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                img.Freeze();
                return img;
            }
            finally { DeleteObject(bitmap); }
        }
        catch { return null; }
        finally { Marshal.ReleaseComObject(factory); }
    }

    /// <summary>The icon for files with this extension, without looking at any file.</summary>
    private static ImageSource KindIcon(string ext)
    {
        var info = new SHFILEINFO();
        const uint SysIconIndex = 0x4000, UseFileAttributes = 0x10;
        if (SHGetFileInfo("file" + ext, 0x80, ref info, Marshal.SizeOf<SHFILEINFO>(), SysIconIndex | UseFileAttributes) == IntPtr.Zero) return null;
        var iid = typeof(IImageList).GUID;
        const int Jumbo = 4;   // 256 pixels
        if (SHGetImageList(Jumbo, ref iid, out var list) != 0 || list == null) return null;
        if (list.GetIcon(info.iIcon, 1 /* transparent */, out IntPtr icon) != 0 || icon == IntPtr.Zero) return null;
        try
        {
            var img = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            img.Freeze();
            return img;
        }
        finally { DestroyIcon(icon); }
    }
}

internal sealed partial class FinderItem
{
    /// <summary>Asked for when the item is first drawn, so only what is on screen is loaded. The small one is for rows.</summary>
    public ImageSource Icon => Picture(ref _icon, 192, nameof(Icon));
    public ImageSource SmallIcon => Picture(ref _small, 64, nameof(SmallIcon));

    private ImageSource _icon, _small;
    private int _turn;    // goes up when the item leaves the screen, which makes what is still waiting for it out of date
    private bool _iconAsked, _smallAsked;

    private ImageSource Picture(ref ImageSource slot, int size, string name)
    {
        bool small = size == 64;
        if (slot != null || IsDir || IsDrive || (small ? _smallAsked : _iconAsked)) return slot;
        if ((slot = FinderThumbs.TryGet(this, size)) != null) return slot;
        if (small) _smallAsked = true; else _iconAsked = true;
        int turn = _turn;
        FinderThumbs.Request(this, size, () => Volatile.Read(ref _turn) == turn, img =>
        {
            if (_turn != turn) return;
            if (small) _small = img; else _icon = img;
            Tell(name);
        });
        return null;
    }

    /// <summary>The item scrolled out of view: its pictures stay only in the limited memory of <see cref="FinderThumbs"/>.</summary>
    public void LeftScreen()
    {
        _turn++;
        _iconAsked = _smallAsked = false;
        _icon = _small = null;
    }

    public Visibility ChevronVisibility => IsDir ? Visibility.Visible : Visibility.Collapsed;
    public ImageSource TagDots => TagArt.Dots(FinderTags.Book.Of(OriginalPath ?? Path));
    public void TagsChanged() => Tell(nameof(TagDots));

    private void Tell(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
