using Microsoft.Win32;
using PearUI.Actions;

namespace PearUI.Settings;

/// <summary>
/// Windows' own windows to choose a file or a folder. They ask every drive as they open, and one that sleeps or waits for the internet keeps
/// them waiting: on a thread of their own, so that only they wait and not the menu bar, the Dock and everything else.
/// </summary>
internal static class Pick
{
    /// <summary>Null when nothing was chosen.</summary>
    public static async Task<string> Folder(string title) => await Show(() =>
    {
        var d = new OpenFolderDialog { Title = title };
        return d.ShowDialog() == true ? new[] { d.FolderName } : null;
    }) is { Length: > 0 } chosen ? chosen[0] : null;

    public static async Task<string> File(string title, string filter = null, string start = null, bool followLinks = true) =>
        await Files(title, filter, start, many: false, followLinks) is { Length: > 0 } chosen ? chosen[0] : null;

    public static async Task<string[]> Files(string title, string filter = null, string start = null, bool many = true, bool followLinks = true) => await Show(() =>
    {
        var d = new OpenFileDialog { Title = title, CheckFileExists = true, Multiselect = many, DereferenceLinks = followLinks };
        if (filter != null) d.Filter = filter;
        if (start != null) d.InitialDirectory = start;
        return d.ShowDialog() == true ? d.FileNames : null;
    }) ?? Array.Empty<string>();

    private static bool _open;

    /// <summary>One at a time. Not owned by the window that asks: Windows would then tie the two threads together, and both would wait.</summary>
    private static async Task<string[]> Show(Func<string[]> dialog)
    {
        if (_open) return null;
        _open = true;
        try { return await WpfThread.Run(dialog); }
        catch (Exception ex) { Core.ErrorLog.Note(ex); return null; }
        finally { _open = false; }
    }
}
