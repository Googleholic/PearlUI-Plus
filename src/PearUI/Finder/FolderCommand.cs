using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace PearUI.Finder;

/// <summary>
/// "PearUI.exe --open-folder path": what Windows starts for every folder while "Open folders in Finder" is on. It hands the folder to the
/// running PearUI and ends, without loading any of the app. When PearUI isn't there to take it, the folder opens in File Explorer.
///
/// "Show in folder" in a browser comes this way too: Windows opens the folder and then looks for the window showing it, to tell it which
/// file to select. It looks for up to 20 seconds, with the browser's request waiting. So for a moment this copy signs up as that window
/// (<see cref="Stand"/>) and passes the file on to Finder.
/// </summary>
public static class FolderCommand   // public, because COM only lets Windows call public classes (Stand)
{
    private const int WaitForFileMs = 2500, WaitForMoreMs = 120;
    private const uint FileNamed = 0x8000;   // WM_APP

    public static int Run(string argument)
    {
        string folder = FolderDefault.FolderFrom(argument);
        if (folder == null) return 1;
        AllowSetForegroundWindow(-1);   // the click was the user's, so Finder may come to the front
        IntPtr finder = FolderRequests.Send(folder, Array.Empty<string>());
        if (finder == IntPtr.Zero)
        {
            // Given a folder by name, File Explorer opens it itself and doesn't come back here.
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + folder + "\"") { UseShellExecute = false });
            return 0;
        }
        try { WaitForFiles(folder, finder); } catch { }   // the folder is open: the rest is a nicety
        return 0;
    }

    private static void WaitForFiles(string folder, IntPtr finder)
    {
        if (SHParseDisplayName(folder, IntPtr.Zero, out var pidl, 0, out _) != 0) return;
        var bytes = new byte[ILGetSize(pidl)];
        Marshal.Copy(pidl, bytes, 0, bytes.Length);
        Marshal.FreeCoTaskMem(pidl);

        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
        var names = new List<string>();
        uint thread = GetCurrentThreadId();
        // Windows names the files on a thread of its own: this one is told, as only its own timers can wake it.
        var stand = new Stand(finder, name => { lock (names) names.Add(name); PostThreadMessageW(thread, FileNamed, IntPtr.Zero, IntPtr.Zero); });
        object place = bytes, none = null;
        // Windows only recognises a window that was first announced for this folder. It knows the two belong together by their thread, so
        // the window signed up is a hidden one of our own. Finder's, of another program, would leave the announcement waiting, and every
        // later request for this folder with it.
        IntPtr own = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (own == IntPtr.Zero) return;
        windows.RegisterPending((int)thread, ref place, ref none, 1 /* SWC_BROWSER */, out int announced);
        int cookie = announced;
        try
        {
            windows.Register(stand, (int)own, 1, out cookie);
            windows.OnNavigate(cookie, ref place);
            SetTimer(IntPtr.Zero, 0, WaitForFileMs, IntPtr.Zero);
            // The first timer ends the wait: the long one when no file was named, or the short one after a file, which leaves time for
            // the others of the same request.
            while (GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.Message == 0x0113 /* WM_TIMER */ && m.Window == IntPtr.Zero) break;
                if (m.Message == FileNamed && m.Window == IntPtr.Zero) SetTimer(IntPtr.Zero, 0, WaitForMoreMs, IntPtr.Zero);
                DispatchMessageW(ref m);
            }
        }
        finally
        {
            windows.Revoke(cookie);
            if (cookie != announced) windows.Revoke(announced);
            DestroyWindow(own);
        }
        string[] files;
        lock (names) files = names.Select(n => Path.Combine(folder, n)).ToArray();
        if (files.Length > 0) FolderRequests.Send(folder, files);
    }

    // ---------------------------------------------------------------- Windows
    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg m, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Msg m);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint ms, IntPtr proc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string kind, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr module, IntPtr param);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr ctx, out IntPtr pidl, uint ask, out uint got);
    [DllImport("shell32.dll")] private static extern uint ILGetSize(IntPtr pidl);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(IntPtr pidl, uint form, out IntPtr name);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object window, int hwnd, int kind, out int cookie);
        void RegisterPending(int thread, ref object place, ref object root, int kind, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object place);
    }

    /// <summary>The window Windows believes it found. Of everything a File Explorer window can do, "select this file" is all that is asked.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class Stand : IBrowserApp, IProvider, IView
    {
        private const int NotImplemented = unchecked((int)0x80004001);
        private readonly IntPtr _window;
        private readonly Action<string> _select;
        internal Stand(IntPtr window, Action<string> select) { _window = window; _select = select; }

        int IBrowserApp.Document(out IntPtr document) { document = Marshal.GetIDispatchForObject(this); return 0; }
        int IBrowserApp.Hwnd(out IntPtr window) { window = _window; return 0; }

        int IProvider.QueryService(ref Guid service, ref Guid iid, out IntPtr result)
        {
            IntPtr me = Marshal.GetIUnknownForObject(this);
            try { return Marshal.QueryInterface(me, in iid, out result); }
            finally { Marshal.Release(me); }
        }

        int IView.GetWindow(out IntPtr window) { window = _window; return 0; }
        int IView.SelectItem(IntPtr item, uint flags)
        {
            if (item == IntPtr.Zero || (flags & 1 /* SVSI_SELECT */) == 0) return 0;
            if (SHGetNameFromIDList(item, 0x80018001 /* the name within its folder, with the extension */, out var text) != 0) return 0;
            string name = Path.GetFileName(Marshal.PtrToStringUni(text));
            Marshal.FreeCoTaskMem(text);
            if (!string.IsNullOrEmpty(name)) _select(name);
            return 0;
        }

        int IBrowserApp.V01() => NotImplemented; int IBrowserApp.V02() => NotImplemented; int IBrowserApp.V03() => NotImplemented; int IBrowserApp.V04() => NotImplemented;
        int IBrowserApp.Navigate(IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e) => NotImplemented;
        int IBrowserApp.V06() => NotImplemented; int IBrowserApp.V07(IntPtr a) => NotImplemented; int IBrowserApp.V08() => NotImplemented;
        int IBrowserApp.V09(IntPtr a) => NotImplemented; int IBrowserApp.V10(IntPtr a) => NotImplemented; int IBrowserApp.V11(IntPtr a) => NotImplemented;
        int IBrowserApp.V13(IntPtr a) => NotImplemented; int IBrowserApp.V14(IntPtr a) => NotImplemented;
        int IBrowserApp.V15(IntPtr a) => NotImplemented; int IBrowserApp.V16(int a) => NotImplemented; int IBrowserApp.V17(IntPtr a) => NotImplemented; int IBrowserApp.V18(int a) => NotImplemented;
        int IBrowserApp.V19(IntPtr a) => NotImplemented; int IBrowserApp.V20(int a) => NotImplemented; int IBrowserApp.V21(IntPtr a) => NotImplemented; int IBrowserApp.V22(int a) => NotImplemented;
        int IBrowserApp.V23(IntPtr a) => NotImplemented; int IBrowserApp.V24(IntPtr a) => NotImplemented; int IBrowserApp.V25(IntPtr a) => NotImplemented;
        int IBrowserApp.V26() => NotImplemented; int IBrowserApp.V27(IntPtr a, IntPtr b) => NotImplemented; int IBrowserApp.PutProperty(IntPtr a, IntPtr b) => NotImplemented;
        int IBrowserApp.V29(IntPtr a, IntPtr b) => NotImplemented; int IBrowserApp.V30(IntPtr a) => NotImplemented;
        int IView.ContextSensitiveHelp(int a) => NotImplemented; int IView.TranslateAccelerator(IntPtr a) => NotImplemented; int IView.EnableModeless(int a) => NotImplemented;
        int IView.UIActivate(uint a) => 0; int IView.Refresh() => 0; int IView.CreateViewWindow(IntPtr a, IntPtr b, IntPtr c, IntPtr d, out IntPtr e) { e = IntPtr.Zero; return NotImplemented; }
        int IView.DestroyViewWindow() => 0; int IView.GetCurrentInfo(IntPtr a) => NotImplemented; int IView.AddPropertySheetPages(uint a, IntPtr b, IntPtr c) => NotImplemented;
        int IView.SaveViewState() => 0; int IView.GetItemObject(uint a, ref Guid b, out IntPtr c) { c = IntPtr.Zero; return NotImplemented; }
    }

    /// <summary>IWebBrowserApp, up to the last member that is asked for. The order is Windows'; V.. are the ones in between.</summary>
    [ComVisible(true), ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IBrowserApp
    {
        [PreserveSig] int V01(); [PreserveSig] int V02(); [PreserveSig] int V03(); [PreserveSig] int V04();                      // GoBack, GoForward, GoHome, GoSearch
        [PreserveSig] int Navigate(IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e);
        [PreserveSig] int V06(); [PreserveSig] int V07(IntPtr a); [PreserveSig] int V08();                                       // Refresh, Refresh2, Stop
        [PreserveSig] int V09(IntPtr a); [PreserveSig] int V10(IntPtr a); [PreserveSig] int V11(IntPtr a);                       // Application, Parent, Container
        [PreserveSig] int Document(out IntPtr document);
        [PreserveSig] int V13(IntPtr a); [PreserveSig] int V14(IntPtr a);                                                        // TopLevelContainer, Type
        [PreserveSig] int V15(IntPtr a); [PreserveSig] int V16(int a); [PreserveSig] int V17(IntPtr a); [PreserveSig] int V18(int a);   // Left, Top
        [PreserveSig] int V19(IntPtr a); [PreserveSig] int V20(int a); [PreserveSig] int V21(IntPtr a); [PreserveSig] int V22(int a);   // Width, Height
        [PreserveSig] int V23(IntPtr a); [PreserveSig] int V24(IntPtr a); [PreserveSig] int V25(IntPtr a);                       // LocationName, LocationURL, Busy
        [PreserveSig] int V26(); [PreserveSig] int V27(IntPtr a, IntPtr b);                                                      // Quit, ClientToWindow
        [PreserveSig] int PutProperty(IntPtr a, IntPtr b); [PreserveSig] int V29(IntPtr a, IntPtr b); [PreserveSig] int V30(IntPtr a);  // GetProperty, Name
        [PreserveSig] int Hwnd(out IntPtr window);
    }

    [ComVisible(true), ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr result); }

    /// <summary>IShellView.</summary>
    [ComVisible(true), ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IView
    {
        [PreserveSig] int GetWindow(out IntPtr window); [PreserveSig] int ContextSensitiveHelp(int a); [PreserveSig] int TranslateAccelerator(IntPtr a);
        [PreserveSig] int EnableModeless(int a); [PreserveSig] int UIActivate(uint a); [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(IntPtr a, IntPtr b, IntPtr c, IntPtr d, out IntPtr e); [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(IntPtr a); [PreserveSig] int AddPropertySheetPages(uint a, IntPtr b, IntPtr c); [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(IntPtr item, uint flags); [PreserveSig] int GetItemObject(uint a, ref Guid b, out IntPtr c);
    }
}
