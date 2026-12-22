using System.IO;
using System.Runtime.InteropServices;

namespace PearUI.Shell;

/// <summary>One selected file or folder: where it really is, and the name Windows shows for it (which may leave the extension out).</summary>
internal readonly record struct ShellItem(string Path, string Name)
{
    /// <summary>Whether this can be the item Windows shows under this name.</summary>
    public bool IsShownAs(string shown) =>
        !string.IsNullOrEmpty(shown) && Path != null &&
        (string.Equals(Name, shown, StringComparison.CurrentCultureIgnoreCase) ||
         string.Equals(System.IO.Path.GetFileName(Path.TrimEnd('\\')), shown, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>
/// What is selected in a File Explorer window or on the desktop, asked from the window itself. The name on the screen is not enough to act on:
/// "Report" can be Report.docx or Report.pdf, on your own desktop or the shared one, and Move to Trash must not have to guess.
/// Needs an STA thread, and not the UI's: the shell can take a while to answer.
/// </summary>
internal static class ShellSelection
{
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider { [PreserveSig] int QueryService(in Guid service, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object result); }
    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow { [PreserveSig] int GetWindow(out IntPtr hwnd); }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);

    private static readonly Guid TopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");   // SID_STopLevelBrowser

    /// <summary>The view (its "Document") of the desktop, or of the tab in front of an Explorer window. Null when it can't be told.</summary>
    private static dynamic View(IntPtr window, bool desktop)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        dynamic windows = shell.Windows();
        if (desktop)
        {
            object nothing = null;
            int hwnd = 0;
            return windows.FindWindowSW(0 /* the desktop folder */, nothing, 8 /* SWC_DESKTOP */, ref hwnd, 1 /* SWFO_NEEDDISPATCH */)?.Document;
        }

        // Every tab is a window of its own to the shell, all with the same handle. The tab in front is the topmost one inside the window.
        IntPtr front = FindWindowExW(window, IntPtr.Zero, "ShellTabWindowClass", null);
        dynamic only = null;
        int found = 0;
        foreach (dynamic w in windows)
        {
            try
            {
                if (w == null || (long)w.HWND != window.ToInt64()) continue;
                if (front != IntPtr.Zero && TabOf(w) == front) return w.Document;
                only = w;
                found++;
            }
            catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }   // a window that is just closing
        }
        return found == 1 ? only.Document : null;   // no tabs, or a Windows without them
    }

    private static IntPtr TabOf(object window)
    {
        if (window is not IServiceProvider services) return IntPtr.Zero;
        if (services.QueryService(TopLevelBrowser, typeof(IOleWindow).GUID, out object browser) < 0) return IntPtr.Zero;
        return browser is IOleWindow w && w.GetWindow(out IntPtr hwnd) >= 0 ? hwnd : IntPtr.Zero;
    }

    /// <summary>The selected items, or null when they can't be told.</summary>
    public static List<ShellItem> Selected(IntPtr window, bool desktop)
    {
        if (View(window, desktop) is not { } view) return null;
        dynamic items = view.SelectedItems();
        var list = new List<ShellItem>();
        int count = items.Count;
        for (int i = 0; i < count; i++) list.Add(ToItem(items.Item(i)));
        return list;
    }

    /// <summary>The item the keyboard is on, selected or not.</summary>
    public static ShellItem? Focused(IntPtr window, bool desktop)
    {
        if (View(window, desktop) is not { } view) return null;
        dynamic item = view.FocusedItem;
        return item == null ? null : ToItem(item);
    }

    /// <summary>The folder an Explorer window shows, in the tab in front. Null for places that are not a real folder.</summary>
    public static string Folder(IntPtr window)
    {
        if (View(window, false) is not { } view) return null;
        string path = view.Folder.Self.Path;
        return IsFile(path) && Directory.Exists(path) ? path : null;
    }

    private static ShellItem ToItem(dynamic item) => new((string)item.Path, (string)item.Name);

    /// <summary>A path on a drive, not "::{…}" (This PC, the Recycle Bin).</summary>
    private static bool IsFile(string path) => !string.IsNullOrEmpty(path) && System.IO.Path.IsPathFullyQualified(path);

    /// <summary>
    /// The files a right-click on the item called <paramref name="shown"/> is about, or null when that is not certain; then Windows' own menu
    /// opens. Asked after the item was selected if it was not yet.
    /// </summary>
    /// <param name="wasSelected">It was selected already: the click is about everything selected. Otherwise exactly this one item may be.</param>
    /// <param name="exists">Whether a path is there: a file inside a zip has a path that is not.</param>
    public static List<string> ClickedOn(string shown, bool wasSelected, List<ShellItem> selected, Func<string, bool> exists)
    {
        if (selected == null || selected.Count == 0 || !wasSelected && selected.Count != 1) return null;
        if (!selected.Any(i => i.IsShownAs(shown))) return null;
        return selected.All(i => IsFile(i.Path) && exists(i.Path)) ? selected.Select(i => i.Path).ToList() : null;
    }
}
