namespace PearUI.Finder;

internal sealed partial class FinderWindow
{
    /// <summary>For search: what is selected in the Finder window, and the folder it shows (null for This PC and the Trash). Null when the window is not Finder's. UI thread only.</summary>
    internal static (IReadOnlyList<string> Paths, string Folder)? SelectionOf(IntPtr hwnd)
    {
        var f = _instance;
        if (f == null || hwnd == IntPtr.Zero || f.Handle != hwnd) return null;
        return (f.InTrash ? new List<string>() : f.Selected.Where(i => !i.IsDrive).Select(i => i.Path).ToList(), f.IsVirtual ? null : f._path);
    }
}
