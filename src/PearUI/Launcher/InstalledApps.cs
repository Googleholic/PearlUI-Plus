using System.IO;
using PearUI.Core;
using Windows.ApplicationModel;

namespace PearUI.Launcher;

/// <summary>
/// Reads the app list again when an app is installed or removed: Windows says so itself, through the Start Menu folders for ordinary programs and
/// through its package list for Store apps. Nothing is asked in between.
/// </summary>
internal static class InstalledApps
{
    private const int Settle = 6000;   // an installer makes and replaces several shortcuts, one after the other

    private static readonly List<object> Kept = new();   // what watches, so that it stays
    private static readonly object Gate = new();
    private static bool _started, _waiting, _more;

    public static void Watch()
    {
        if (_started) return;
        _started = true;
        Task.Run(() =>
        {
            foreach (var place in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms }) Folder(Environment.GetFolderPath(place));
            try
            {
                var packages = PackageCatalog.OpenForCurrentUser();
                packages.PackageInstalling += (_, e) => { if (e.IsComplete) Changed(); };
                packages.PackageUninstalling += (_, e) => { if (e.IsComplete) Changed(); };
                Kept.Add(packages);
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
        });
    }

    private static void Folder(string path)
    {
        try
        {
            var w = new FileSystemWatcher(path) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            w.Created += (_, _) => Changed();
            w.Deleted += (_, _) => Changed();
            w.Renamed += (_, _) => Changed();
            w.Error += (_, _) => Changed();
            w.EnableRaisingEvents = true;
            Kept.Add(w);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>Waits until it has been quiet for a while. At most one reading at a time.</summary>
    private static void Changed()
    {
        lock (Gate)
        {
            _more = true;
            if (_waiting) return;
            _waiting = true;
        }
        Task.Run(async () =>
        {
            while (true)
            {
                lock (Gate) _more = false;
                await Task.Delay(Settle);
                lock (Gate) if (_more) continue;
                try { if (await Actions.WpfThread.Run(Differs)) await AppCatalog.Instance.LoadAsync(); }
                catch (Exception quiet) { ErrorLog.Note(quiet); }
                lock (Gate) if (!_more) { _waiting = false; return; }
            }
        });
    }

    private static string _names;

    /// <summary>Programs that update themselves often put back the very same shortcut: reading the list again, with every icon, is not needed for that.</summary>
    private static bool Differs()
    {
        string now = Names();
        bool same = now != null && now == _names;
        _names = now;
        return !same;
    }

    /// <summary>The shell's list wants an STA thread.</summary>
    private static string Names()
    {
        dynamic shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            var names = new List<string>();
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items()) names.Add((string)item.Path);
            names.Sort(StringComparer.Ordinal);
            return string.Join('\n', names);
        }
        catch { return null; }
        finally { if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }
}
