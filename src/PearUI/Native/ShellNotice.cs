using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace PearUI.Native;

/// <summary>Tells when Windows says something changed in the Recycle Bin, so nobody has to keep asking. Use it on the UI thread.</summary>
internal sealed class RecycleBinNotice : IDisposable
{
    private const int Message = 0x0400 + 0x51, BitBucket = 0x000a;
    private const int ShellLevel = 0x0002, InterruptLevel = 0x0001, NewDelivery = 0x8000;
    private const int RecursiveInterrupt = 0x1000, AllEvents = 0x7FFFFFFF;   // a file moved here is told as an "extended event", which no narrower set has

    private readonly Action _changed;
    private HwndSource _ear;
    private uint _registration;

    /// <summary>False: Windows refused, and the caller has to look by itself now and then.</summary>
    public bool Working => _registration != 0;

    public RecycleBinNotice(Action changed)
    {
        _changed = changed;
        if (SHGetSpecialFolderLocation(IntPtr.Zero, BitBucket, out IntPtr bin) != 0) return;
        try
        {
            _ear = new HwndSource(new HwndSourceParameters("PearUI Recycle Bin") { ParentWindow = new IntPtr(-3) /* only messages */, WindowStyle = 0, Width = 0, Height = 0 });
            _ear.AddHook(OnMessage);
            var entry = new Entry { Folder = bin, Recursive = true };
            _registration = SHChangeNotifyRegister(_ear.Handle, ShellLevel | InterruptLevel | RecursiveInterrupt | NewDelivery, AllEvents, Message, 1, ref entry);
        }
        finally { Marshal.FreeCoTaskMem(bin); }
        if (_registration == 0) Dispose();
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Message) return IntPtr.Zero;
        handled = true;
        // Opened and closed at once: what exactly changed does not matter, and Windows frees the message with it.
        IntPtr held = SHChangeNotification_Lock(wParam, (uint)lParam.ToInt64(), out _, out _);
        if (held != IntPtr.Zero) SHChangeNotification_Unlock(held);
        _changed();
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_registration != 0) SHChangeNotifyDeregister(_registration);
        _registration = 0;
        _ear?.Dispose();
        _ear = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { public IntPtr Folder; [MarshalAs(UnmanagedType.Bool)] public bool Recursive; }

    [DllImport("shell32.dll")] private static extern int SHGetSpecialFolderLocation(IntPtr owner, int folder, out IntPtr idList);
    [DllImport("shell32.dll")] private static extern uint SHChangeNotifyRegister(IntPtr hwnd, int sources, int events, int message, int count, ref Entry entry);
    [DllImport("shell32.dll")] private static extern bool SHChangeNotifyDeregister(uint id);
    [DllImport("shell32.dll")] private static extern IntPtr SHChangeNotification_Lock(IntPtr change, uint process, out IntPtr idLists, out int what);
    [DllImport("shell32.dll")] private static extern bool SHChangeNotification_Unlock(IntPtr held);
}
