using System.IO;
using System.Runtime.InteropServices;
using PearUI.Finder;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Launcher;

/// <summary>What was in front when search opened: the window, and the files selected in it when it is Finder, File Explorer or the desktop.</summary>
internal sealed class FrontSelection
{
    public static readonly FrontSelection None = new();

    /// <summary>The window that window actions are for; zero when there is none (the desktop, PearUI itself).</summary>
    public IntPtr Window { get; private init; }
    public IReadOnlyList<string> Paths { get; private set; } = Array.Empty<string>();
    /// <summary>The folder it shows, or null.</summary>
    public string Folder { get; private set; }

    private static int _asking;   // threads still waiting for Explorer

    /// <summary>Call before search takes the focus. Explorer is asked on another thread; <paramref name="ready"/> runs there if it had something to say.</summary>
    public static FrontSelection Look(Action ready)
    {
        IntPtr front = Win32.GetForegroundWindow();
        var s = new FrontSelection { Window = WindowActions.Target() };
        if (FinderWindow.SelectionOf(front) is { } finder) { s.Paths = finder.Paths; s.Folder = finder.Folder; return s; }
        string cls = Win32.GetClass(front);
        if (cls is not ("CabinetWClass" or "Progman" or "WorkerW")) return s;
        if (Volatile.Read(ref _asking) >= 3) return s;   // Explorer hangs: don't add a waiting thread each time search opens
        Interlocked.Increment(ref _asking);
        var t = new Thread(() =>
        {
            try
            {
                var (paths, folder) = Ask(front, desktop: cls != "CabinetWClass");
                s.Folder = folder;
                s.Paths = paths;
                ready();
            }
            catch { }   // Explorer is busy or closing: the same as nothing selected
            finally { Interlocked.Decrement(ref _asking); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);   // the Shell COM objects want an STA thread
        t.Start();
        return s;
    }

    private static (IReadOnlyList<string>, string) Ask(IntPtr window, bool desktop)
    {
        dynamic windows = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"))).Windows();
        if (desktop)
        {
            object here = 0, none = null;
            int handle = 0;
            dynamic d = windows.FindWindowSW(ref here, ref none, 8 /*SWC_DESKTOP*/, ref handle, 1 /*SWFO_NEEDDISPATCH*/);
            return (Selected(d), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        }

        // Every tab of an Explorer window has the same window handle here; the tab in front is the first one inside the window.
        IntPtr tab = Win32.FindWindowEx(window, IntPtr.Zero, "ShellTabWindowClass", null);
        foreach (dynamic w in windows)
        {
            try
            {
                if ((long)w.HWND != window.ToInt64() || (tab != IntPtr.Zero && TabOf((object)w) is var own && own != IntPtr.Zero && own != tab)) continue;
                string folder = w.Document.Folder.Self.Path;
                return (Selected(w), Directory.Exists(folder) ? folder : null);
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }
        return (Array.Empty<string>(), null);
    }

    private static IReadOnlyList<string> Selected(dynamic window)
    {
        var list = new List<string>();
        dynamic items = window.Document.SelectedItems();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            string path = items.Item(i).Path;
            // Not the Control Panel, a phone, or something inside a zip. Only the name is looked up: a cloud file stays in the cloud.
            if (File.Exists(path) || Directory.Exists(path)) list.Add(path);
        }
        return list;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow { [PreserveSig] int GetWindow(out IntPtr hwnd); }

    private static IntPtr TabOf(object shellWindow)
    {
        Guid browser = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IOleWindow).GUID;
        return shellWindow is IServiceProvider p && p.QueryService(ref browser, ref iid, out object b) == 0 && b is IOleWindow w && w.GetWindow(out IntPtr h) == 0 ? h : IntPtr.Zero;
    }
}
