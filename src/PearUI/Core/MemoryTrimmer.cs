using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PearUI.Core;

/// <summary>
/// Keeps PearUI's memory footprint small: compacts the managed heap and gives what is no longer in use back to Windows while nobody is using the
/// PC (see <see cref="TrimPolicy"/>). Memory that is in use stays where it is: pushing it out only made PearUI slow to wake up afterwards.
/// </summary>
public static class MemoryTrimmer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

    private static readonly TrimPolicy Policy = new();
    private static readonly System.Diagnostics.Stopwatch Running = System.Diagnostics.Stopwatch.StartNew();
    private static DispatcherTimer _timer;

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => { if (Policy.ShouldTrim(Running.Elapsed, Idle())) TrimNow(); };
        _timer.Start();
    }

    private static TimeSpan Idle()
    {
        var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime)) : TimeSpan.Zero;
    }

    public static void TrimNow()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch (Exception ex) { ErrorLog.Note(ex); }
    }
}
