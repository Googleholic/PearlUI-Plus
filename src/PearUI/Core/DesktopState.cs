using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using PearUI.Native;
using PearUI.Workspaces;

namespace PearUI.Core;

/// <summary>
/// Which Windows virtual desktop is in front, and which one a window is on. Only uses what works on every Windows build: the public
/// IVirtualDesktopManager and the registry values Explorer keeps, watched for changes (nothing is polled).
/// </summary>
public static class DesktopState
{
    private const string Explorer = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer";
    private const string MainKey = Explorer + @"\VirtualDesktops";
    /// <summary>Where Windows 10 keeps the current desktop (per sign-in session).</summary>
    private static readonly string SessionKey = Explorer + @"\SessionInfo\" + System.Diagnostics.Process.GetCurrentProcess().SessionId + @"\VirtualDesktops";

    private sealed record Snapshot(Guid Current, Guid[] All);

    private static readonly object Gate = new();
    private static volatile Snapshot _now;      // replaced as a whole, so any thread can read it
    private static Guid _raised;                // what the last Changed was about (UI thread)
    private static RegistryWatcher _main, _session;
    private static bool _started;

    /// <summary>The id of the desktop in front; empty when Windows does not say.</summary>
    public static Guid Current => Now.Current;

    /// <summary>Every desktop, in the order of Task View.</summary>
    public static IReadOnlyList<Guid> All => Now.All;

    /// <summary>Raised on the UI thread after another desktop came to the front.</summary>
    public static event Action Changed;

    /// <summary>Raised on the UI thread after desktops were added, removed or re-ordered.</summary>
    public static event Action ListChanged;

    /// <summary>The desktop the window is on; empty when it is not known or the window is on all of them. Safe on any thread.</summary>
    public static Guid Of(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return Guid.Empty;
        try
        {
            _manager ??= (IVirtualDesktopManager)new VirtualDesktopManagerClass();
            int hr = _manager.GetWindowDesktopId(hwnd, out var id);
            // Explorer was restarted (RPC server gone, object disconnected): a new one next time.
            if ((hr & 0xFFFF0000) == 0x80070000 && (hr & 0xFFFF) is >= 1700 and < 1900 || (uint)hr == 0x80010108) _manager = null;
            return hr == 0 ? DesktopList.Real(id) : Guid.Empty;
        }
        catch
        {
            _manager = null;
            return Guid.Empty;
        }
    }

    /// <summary>Starts listening. Once, on the UI thread.</summary>
    public static void Start()
    {
        if (_started) return;
        _started = true;
        _main = new RegistryWatcher(Registry.CurrentUser, MainKey, OnRegistryChanged);
        if (Read(SessionKey, "CurrentVirtualDesktop") != null) _session = new RegistryWatcher(Registry.CurrentUser, SessionKey, OnRegistryChanged);
        // A PC on which no second desktop was ever made may not have the key yet. The window list changes with the desktop: look then.
        if (!_main.Watching) WindowTracker.Instance.AppsChanged += OnRegistryChanged;
        _now = ReadNow();     // after the watch is armed, so nothing is missed in between
        _raised = _now.Current;
    }

    private static Snapshot Now => _started ? _now ?? ReadNow() : ReadNow();

    private static Snapshot ReadNow()
    {
        Guid current = DesktopList.One(Read(SessionKey, "CurrentVirtualDesktop"));
        if (current == Guid.Empty) current = DesktopList.One(Read(MainKey, "CurrentVirtualDesktop"));
        var all = DesktopList.Parse(Read(MainKey, "VirtualDesktopIDs"));
        // With a single desktop Windows may not write which one is current.
        return new Snapshot(current == Guid.Empty && all.Length == 1 ? all[0] : current, all);
    }

    private static byte[] Read(string key, string value)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue(value) as byte[];
        }
        catch { return null; }
    }

    /// <summary>On a pool thread. Explorer writes several values for one switch; only a real difference is passed on.</summary>
    private static void OnRegistryChanged()
    {
        lock (Gate)
        {
            var old = _now;
            var now = ReadNow();
            if (old != null && old.Current == now.Current && old.All.AsSpan().SequenceEqual(now.All)) return;
            _now = now;
            bool list = old == null || !old.All.AsSpan().SequenceEqual(now.All);
            Application.Current?.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, () => Raise(list));
        }
    }

    private static void Raise(bool list)
    {
        if (list) ListChanged?.Invoke();
        Guid current = Current;
        if (current == _raised) return;      // two quick switches: the first call already told about the last one
        _raised = current;
        Changed?.Invoke();
    }

    [ThreadStatic] private static IVirtualDesktopManager _manager;

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out bool on);
        [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid id);
        [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid id);
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class VirtualDesktopManagerClass { }
}
