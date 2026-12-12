namespace PearUI.Finder;

internal sealed partial class FinderWindow
{
    /// <summary>For search: what is selected in the Finder window, and the folder it shows (null for This PC, the Trash, tags). Null when hwnd is not a Finder window. UI thread.</summary>
    internal static (IReadOnlyList<string> Paths, string Folder)? SelectionOf(IntPtr hwnd)
    {
        if (_instance is not { } f || hwnd == IntPtr.Zero || f.Handle != hwnd) return null;
        return (f.InTrash ? Array.Empty<string>() : f.Selected.Where(i => !i.IsDrive).Select(i => i.Path).ToArray(), f.IsVirtual ? null : f._path);
    }
}
