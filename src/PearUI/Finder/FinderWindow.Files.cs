using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>What is done with files: open, copy, paste, rename, pack, unpack, and the Recycle Bin.</summary>
internal sealed partial class FinderWindow
{
    // ---------------------------------------------------------------- opening and file actions
    private static readonly string[] ArchiveExts = { ".zip", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".7z", ".rar" };
    private static bool IsArchive(FinderItem it) =>
        it != null && !it.IsDir && !it.IsDrive && ArchiveExts.Contains(Path.GetExtension(it.Path), StringComparer.OrdinalIgnoreCase);

    private void OpenItem(FinderItem it)
    {
        if (it.IsDir) NavigateTo(it.Path);
        else if (IsArchive(it)) ExtractArchive(it.Path);   // like Finder: opening an archive unpacks it next to the archive
        else OpenFile(it.Path);
    }

    private void OpenSelected()
    {
        var sel = Selected.ToList();
        if (sel.Count == 1 && sel[0].IsDir) { NavigateTo(sel[0].Path); return; }
        bool tabs = SettingsStore.Current.FoldersInFinder;   // several folders at once: each in a tab, or in File Explorer when that is in charge
        foreach (var it in sel) { if (!it.IsDir) OpenItem(it); else if (tabs) OpenTab(it.Path, false); else WhenAwake(it.Path, () => Launch.RevealInExplorer(it.Path)); }
    }

    private void QuickLookSelected()
    {
        var it = Selected.FirstOrDefault();
        if (it == null || it.IsDrive) return;
        WhenAwake(it.Path, () => { try { new QuickLookWindow(it.Path, Handle).ShowPreview(); } catch { } });
    }

    private async void TrashSelected()
    {
        var paths = Selected.Where(i => !i.IsDrive).Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        try
        {
            await FileOps.RecycleAsync(paths);
            AfterTrash(paths);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
        Reload();
    }

    private void CopySelected()
    {
        var paths = Selected.Where(i => !i.IsDrive).Select(i => i.Path).ToList();
        if (paths.Count == 0) return;
        var sc = new StringCollection();
        sc.AddRange(paths.ToArray());
        try { Clipboard.SetFileDropList(sc); } catch { }
    }

    private async void Paste()
    {
        if (IsVirtual) return;
        try
        {
            if (!Clipboard.ContainsFileDropList()) return;
            var files = Clipboard.GetFileDropList().Cast<string>().ToList();
            if (files.Count == 0) return;
            await FileOps.CopyAsync(files, _path);
            Reload();
        }
        catch { }
    }

    private void CopyAsPath()
    {
        var paths = Selected.Select(i => "\"" + i.Path + "\"").ToList();
        if (paths.Count == 0 && !IsVirtual) paths.Add("\"" + _path.TrimEnd('\\') + "\"");
        if (paths.Count > 0) try { Clipboard.SetText(string.Join(Environment.NewLine, paths)); } catch { }
    }

    private async void NewFolder()
    {
        if (IsVirtual) return;
        string folder = _path;
        try
        {
            string made = await Disk.Ask(folder, () =>
            {
                string full = Path.Combine(folder, "untitled folder");
                for (int n = 2; Directory.Exists(full) || File.Exists(full); n++) full = Path.Combine(folder, "untitled folder " + n);
                Directory.CreateDirectory(full);
                return full;
            });
            if (_instance != this || !Same(_path, folder)) return;   // the drive took its time, and the window shows something else
            Reload();
            Rename(made, true);
        }
        catch (Exception ex) { if (_instance == this) MessageBox.Show(this, ex.Message, "Finder"); }
    }

    private static string UniquePath(string folder, string name, string extension = "")
    {
        string full = Path.Combine(folder, name + extension);
        for (int n = 2; Directory.Exists(full) || File.Exists(full); n++) full = Path.Combine(folder, $"{name} {n}{extension}");
        return full;
    }

    /// <summary>
    /// Unpacks an archive next to itself, the way Finder does: a folder named after the archive, or, when the archive holds a single
    /// item, that item itself. Done in a hidden scratch folder first, so a failed unpack leaves nothing half-made.
    /// </summary>
    private async void ExtractArchive(string archive)
    {
        string parent = Path.GetDirectoryName(archive);
        string baseName = Path.GetFileNameWithoutExtension(archive);
        if (baseName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) baseName = Path.GetFileNameWithoutExtension(baseName);   // name.tar.gz
        string scratch = Path.Combine(parent, ".extracting-" + Guid.NewGuid().ToString("N")[..8]);
        _countText.Text = Loc.F("Extracting “{0}”…", Path.GetFileName(archive));
        string error = null, result = null;
        string title = Loc.F("Extracting “{0}”", Path.GetFileName(archive));
        var activity = Activities.Start(title, "\uE7B8");
        try
        {
            result = await Task.Run(() =>
            {
                Directory.CreateDirectory(scratch);
                File.SetAttributes(scratch, FileAttributes.Directory | FileAttributes.Hidden);
                if (string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase))
                    System.IO.Compression.ZipFile.ExtractToDirectory(archive, scratch, overwriteFiles: false);
                else
                {
                    // Windows' own tar reads tar, gz, bz2, xz, 7z and rar archives.
                    string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
                    if (!File.Exists(tar)) throw new InvalidOperationException(Loc.T("This kind of archive can't be opened here."));
                    var psi = new System.Diagnostics.ProcessStartInfo(tar) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
                    psi.ArgumentList.Add("-xf"); psi.ArgumentList.Add(archive); psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(scratch);
                    using var proc = System.Diagnostics.Process.Start(psi);
                    string err = proc.StandardError.ReadToEnd();
                    proc.WaitForExit();
                    if (proc.ExitCode != 0) throw new IOException(string.IsNullOrWhiteSpace(err) ? Loc.T("The archive could not be unpacked.") : err.Trim());
                }
                WebMark.Copy(archive, scratch);   // before the files get their place
                var entries = new DirectoryInfo(scratch).GetFileSystemInfos();
                string target = UniquePath(parent, entries.Length == 1 ? entries[0].Name : baseName);
                if (entries.Length == 1)
                {
                    if (entries[0] is DirectoryInfo d) d.MoveTo(target); else ((FileInfo)entries[0]).MoveTo(target);
                    Directory.Delete(scratch, true);
                }
                else Directory.Move(scratch, target);
                if (Directory.Exists(target)) File.SetAttributes(target, FileAttributes.Directory);
                return target;
            });
        }
        catch (Exception ex) { error = ex.Message; }
        await Disk.Ask(scratch, () => { try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); } catch { } return true; });
        if (error != null) Outcome.Failed(activity, title, "\uE7B8", error);
        else Outcome.Done(activity, title, Loc.F("Saved “{0}”", Path.GetFileName(result)));
        if (result != null && string.Equals(Path.GetDirectoryName(result), _path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) _selectAfter = result;
        Reload();
    }

    /// <summary>Packs the selection into a zip next to it: "Name.zip" for one item, "Archive.zip" for several.</summary>
    private async void CompressSelected()
    {
        var items = Selected.Where(i => !i.IsDrive).ToList();
        if (items.Count == 0 || IsVirtual) return;
        string folder = SelectionFolder;
        string zip = await Disk.Ask(folder, () => UniquePath(folder, items.Count == 1 ? items[0].Name : "Archive", ".zip"));
        _countText.Text = Loc.F("Compressing “{0}”…", Path.GetFileName(zip));
        string error = null;
        string title = Loc.F("Compressing “{0}”", Path.GetFileName(zip));
        var activity = Activities.Start(title, "\uE7B8");
        int packed = 0;
        bool made = false;   // only a zip of our own is taken away again when it fails
        try
        {
            await Task.Run(() =>
            {
                using var fs = new FileStream(zip, FileMode.CreateNew);
                made = true;
                using var archive = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
                foreach (var it in items)
                {
                    activity.Report(items.Count > 1 ? (double)packed++ / items.Count : null);
                    if (it.IsDir) AddFolder(archive, it.Path, it.Name);
                    else System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, it.Path, it.Name, System.IO.Compression.CompressionLevel.Optimal);
                }
            });
        }
        catch (Exception ex) { error = ex.Message; if (made) await Disk.Ask(zip, () => { try { File.Delete(zip); } catch { } return true; }); }
        if (error != null) Outcome.Failed(activity, title, "\uE7B8", error);
        else { Outcome.Done(activity, title, Loc.F("Saved “{0}”", Path.GetFileName(zip))); _selectAfter = zip; }
        Reload();
    }

    /// <summary>A link to a folder that it is itself inside of: following it would never end.</summary>
    private static bool LeadsBack(string path)
    {
        try
        {
            return new DirectoryInfo(path) is { Exists: true, LinkTarget: not null } link && link.ResolveLinkTarget(true)?.FullName.TrimEnd('\\') is { } real
                && (path + "\\").StartsWith(real + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    private static void AddFolder(System.IO.Compression.ZipArchive archive, string folder, string entryRoot)
    {
        bool any = false;
        foreach (var f in Directory.EnumerateFileSystemEntries(folder))
        {
            any = true;
            string entry = entryRoot + "/" + Path.GetFileName(f);
            if (LeadsBack(f)) continue;
            if (Directory.Exists(f)) AddFolder(archive, f, entry);
            else System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, f, entry, System.IO.Compression.CompressionLevel.Optimal);
        }
        if (!any) archive.CreateEntry(entryRoot + "/");   // an empty folder stays a folder
    }

    // ---------------------------------------------------------------- the Recycle Bin
    /// <summary>Puts the selected items back where they were deleted from (under a new name when something is there now).</summary>
    private async void PutBackSelected()
    {
        var items = Selected.Where(i => i.MetaPath != null && !string.IsNullOrEmpty(i.OriginalPath)).ToList();
        if (items.Count == 0) return;
        string error = null;
        var back = new List<(string From, string To)>();
        await Task.Run(() =>
        {
            foreach (var it in items)
            {
                try
                {
                    string target = it.OriginalPath;
                    string folder = Path.GetDirectoryName(target);
                    Directory.CreateDirectory(folder);
                    if (File.Exists(target) || Directory.Exists(target))
                        target = it.IsDir ? UniquePath(folder, Path.GetFileName(target)) : UniquePath(folder, Path.GetFileNameWithoutExtension(target), Path.GetExtension(target));
                    if (it.IsDir) Directory.Move(it.Path, target); else File.Move(it.Path, target);
                    back.Add((it.OriginalPath, target));
                    File.Delete(it.MetaPath);
                }
                catch (Exception ex) { error = ex.Message; }
            }
        });
        AfterPutBack(back);
        if (error != null) MessageBox.Show(this, error, "Finder");
        Reload();
    }

    /// <summary>Deletes the selected items for good, after asking.</summary>
    private async void DeleteNowSelected()
    {
        var items = Selected.Where(i => i.MetaPath != null).ToList();
        if (items.Count == 0) return;
        string question = items.Count == 1 ? Loc.F("Delete “{0}” permanently? This can't be undone.", items[0].Name) : Loc.F("Delete {0} items permanently? This can't be undone.", items.Count);
        if (MessageBox.Show(this, question, "Finder", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        string error = null;
        await Task.Run(() =>
        {
            foreach (var it in items)
            {
                try
                {
                    if (it.IsDir) Directory.Delete(it.Path, true);
                    else { File.SetAttributes(it.Path, FileAttributes.Normal); File.Delete(it.Path); }
                    File.Delete(it.MetaPath);
                }
                catch (Exception ex) { error = ex.Message; }
            }
        });
        if (error != null) MessageBox.Show(this, error, "Finder");
        Reload();
    }

    private async void EmptyBin()
    {
        if (_items.Count == 0) return;
        if (MessageBox.Show(this, Loc.T("Delete everything in the Recycle Bin permanently? This can't be undone."), "Finder", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        // No Windows confirmation and no progress box: the question has been asked.
        await Task.Run(() => Win32.SHEmptyRecycleBin(IntPtr.Zero, null, 0x7));
        if (FinderTags.Book.EmptyBin()) FinderTags.Save();
        Reload();
    }

    private void RenameSelected()
    {
        var sel = Selected.ToList();
        if (sel.Count > 1) BatchRename();
        else if (sel.Count == 1 && !sel[0].IsDrive && !InTrash) Rename(sel[0].Path, sel[0].IsDir);
    }

    private async void Rename(string path, bool dir)
    {
        string old = Path.GetFileName(path.TrimEnd('\\'));
        string name = Ask(Loc.T("Rename"), old, dir ? old.Length : Path.GetFileNameWithoutExtension(old).Length);
        if (string.IsNullOrWhiteSpace(name) || name == old) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)   // "..\x" or "C:\x" would move it somewhere else instead
        {
            MessageBox.Show(this, Loc.T("A name can't contain any of these characters:") + "  \\ / : * ? \" < > |", "Finder");
            return;
        }
        try
        {
            string target = Path.Combine(Path.GetDirectoryName(path.TrimEnd('\\')) ?? "", name);
            await Disk.Ask(path, () => { if (dir) Directory.Move(path, target); else File.Move(path, target); return true; });
            var names = new List<(string From, string To)> { (path.TrimEnd('\\'), target) };
            _undo.Add(names);
            if (Renames.MoveTags(names)) TagsChanged();
            _selectAfter = target;
        }
        catch (Exception ex) { if (_instance == this) MessageBox.Show(this, ex.Message, "Finder"); }
        if (_instance == this) Reload();
    }

    /// <summary>A small box asking for a name; null when cancelled.</summary>
    private string Ask(string title, string initial, int selectLength)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 14), Padding = new Thickness(6, 4, 6, 4), Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
        var ok = new Button { Content = Loc.T("OK"), Width = 80, IsDefault = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = Loc.T("Cancel"), Width = 80, IsCancel = true, Padding = new Thickness(0, 4, 0, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        body.Children.Add(box);
        body.Children.Add(buttons);
        var win = new Window
        {
            Title = title, Content = body, Width = 380, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = new SolidColorBrush(Dark ? Color.FromRgb(0x2B, 0x2B, 0x2E) : Color.FromRgb(0xF3, 0xF3, 0xF5)), Foreground = TextBrush,
        };
        win.SetResourceReference(FontFamilyProperty, "Font.UI");
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { box.Focus(); box.Select(0, Math.Min(selectLength, box.Text.Length)); };
        return win.ShowDialog() == true ? box.Text.Trim() : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize; public uint fMask; public IntPtr hwnd; public string lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow; public IntPtr hInstApp, lpIDList; public string lpClass; public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    /// <summary>Windows' own Properties box (the nearest thing to Get Info).</summary>
    private void GetInfo()
    {
        string path = Selected.FirstOrDefault()?.Path ?? (IsVirtual ? null : _path);
        if (path == null) return;
        WhenAwake(path, () => ShowProperties(path));
    }

    private void ShowProperties(string path)
    {
        var info = new SHELLEXECUTEINFO { cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(), fMask = 0x0000000C, lpVerb = "properties", lpFile = path, nShow = 1, hwnd = Handle };
        ShellExecuteEx(ref info);
    }
}
