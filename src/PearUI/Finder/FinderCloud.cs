using System.IO;
using Microsoft.Win32;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// The folders under Cloud in Finder's sidebar besides the personal OneDrive and the Google Drives. Nothing about them is fixed here:
/// they are what OneDrive reports for its work and school accounts (each one's own folder, and the folder holding the SharePoint
/// libraries it syncs), named as OneDrive names them, plus folders added in Settings. Each can be renamed or taken off there.
/// </summary>
internal static class CloudFolders
{
    public sealed record Folder(string Name, string Path, bool Found);

    private static AppSettings S => SettingsStore.Current;

    /// <summary>The personal OneDrive, which Finder shows by itself. Not asked whether it is there: see <see cref="Places"/>.</summary>
    public static string Personal()
    {
        string p = Environment.GetEnvironmentVariable("OneDrive") ?? Environment.GetEnvironmentVariable("OneDriveConsumer");
        return string.IsNullOrEmpty(p) ? null : p;
    }

    /// <summary>Asks in the background which of them are there; <see cref="Places.Changed"/> says when that is news.</summary>
    public static void Look()
    {
        var all = FromOneDrive().Select(f => f.Path).Concat((S.FinderCloudFolders ?? new()).Select(f => f.Path)).Append(Personal())
            .Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Disk.SetApart(all);
        Places.Ask(all);
    }

    /// <summary>What the sidebar shows, in order: found folders first, then the ones added by hand. Those nobody has heard from yet are in it.</summary>
    public static List<Folder> Shown() => All().Where(f => Places.There(f.Path) != false).ToList();

    private static List<Folder> All()
    {
        var list = new List<Folder>();
        if (S.FinderCloudFindOneDrive)
            foreach (var f in FromOneDrive())
                if (!(S.FinderCloudHidden ?? new()).Any(h => Same(h, f.Path)))
                    list.Add(f with { Name = NameOf(f) });
        foreach (var f in S.FinderCloudFolders ?? new())
            if (!string.IsNullOrEmpty(f.Path) && !list.Any(x => Same(x.Path, f.Path)))
                list.Add(new(string.IsNullOrWhiteSpace(f.Name) ? Leaf(f.Path) : f.Name, f.Path, false));
        return list;
    }

    /// <summary>Found folders that were taken off, so Settings can put them back.</summary>
    public static List<Folder> Hidden() =>
        S.FinderCloudFindOneDrive ? FromOneDrive().Where(f => Places.There(f.Path) != false && (S.FinderCloudHidden ?? new()).Any(h => Same(h, f.Path))).ToList() : new();

    public static async void Add(string path)
    {
        if (string.IsNullOrEmpty(path) || !await Disk.Ask(path, () => Directory.Exists(path))) return;
        (S.FinderCloudHidden ??= new()).RemoveAll(h => Same(h, path));
        var mine = S.FinderCloudFolders ??= new();
        if (!mine.Any(f => Same(f.Path, path)) && !FromOneDrive().Any(f => Same(f.Path, path)))
            mine.Add(new FinderCloudFolder { Name = Leaf(path), Path = path });
        SettingsStore.Save();
    }

    public static void Remove(Folder f)
    {
        if (f.Found) { if (!(S.FinderCloudHidden ??= new()).Any(h => Same(h, f.Path))) S.FinderCloudHidden.Add(f.Path); }
        else (S.FinderCloudFolders ??= new()).RemoveAll(x => Same(x.Path, f.Path));
        SettingsStore.Save();
    }

    public static void Restore(Folder f)
    {
        (S.FinderCloudHidden ??= new()).RemoveAll(h => Same(h, f.Path));
        SettingsStore.Save();
    }

    /// <summary>A new name; an empty one goes back to the name OneDrive gives it, or the folder's own.</summary>
    public static void Rename(Folder f, string name)
    {
        name = (name ?? "").Trim();
        if (f.Found)
        {
            var names = S.FinderCloudNames ??= new();
            if (name == "" || name == FromOneDrive().FirstOrDefault(x => Same(x.Path, f.Path))?.Name) names.Remove(Key(f.Path));
            else names[Key(f.Path)] = name;
        }
        else if ((S.FinderCloudFolders ??= new()).FirstOrDefault(x => Same(x.Path, f.Path)) is { } mine) mine.Name = name == "" ? Leaf(f.Path) : name;
        SettingsStore.Save();
    }

    /// <summary>
    /// OneDrive's own records (HKCU\Software\Microsoft\OneDrive\Accounts): a work or school account's folder is its UserFolder,
    /// and each organisation it syncs SharePoint libraries from has a Tenants key, whose values are the libraries' folders. Their
    /// common parent is the organisation's folder, the one File Explorer shows under the organisation's name.
    /// </summary>
    private static List<Folder> FromOneDrive()
    {
        var found = new List<Folder>();
        string personal = Personal();
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            if (accounts == null) return found;
            var homes = new List<string>();
            foreach (var a in accounts.GetSubKeyNames())
            {
                using var account = accounts.OpenSubKey(a);
                if (account?.GetValue("UserFolder") is string home && home != "")
                {
                    homes.Add(home);
                    string org = account.GetValue("DisplayName") as string;
                    found.Add(new(string.IsNullOrEmpty(org) ? Leaf(home) : "OneDrive - " + org, home, true));
                }
            }
            foreach (var a in accounts.GetSubKeyNames())
            {
                using var tenants = accounts.OpenSubKey(a + @"\Tenants");
                if (tenants == null) continue;
                foreach (var t in tenants.GetSubKeyNames())
                {
                    using var tenant = tenants.OpenSubKey(t);
                    var roots = (tenant?.GetValueNames() ?? Array.Empty<string>())
                        .Where(v => System.IO.Path.IsPathRooted(v))
                        .Select(v => System.IO.Path.GetDirectoryName(v.TrimEnd('\\')))
                        .Where(r => r != null && System.IO.Path.GetPathRoot(r) != r)
                        .Where(r => !homes.Any(h => Inside(r, h)))   // a library added as a shortcut inside an account's own folder
                        .Distinct(StringComparer.OrdinalIgnoreCase);
                    foreach (var r in roots) found.Add(new(t, r, true));
                }
            }
        }
        catch { }
        return found.Where(f => (personal == null || !Same(f.Path, personal)))
                    .DistinctBy(f => Key(f.Path)).ToList();
    }

    private static string NameOf(Folder f) =>
        (S.FinderCloudNames ?? new()).TryGetValue(Key(f.Path), out var n) && !string.IsNullOrWhiteSpace(n) ? n : f.Name;

    private static string Key(string path) { try { return System.IO.Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant(); } catch { return path.ToLowerInvariant(); } }
    private static bool Same(string a, string b) => a != null && b != null && Key(a) == Key(b);
    private static bool Inside(string path, string folder) => Key(path).StartsWith(Key(folder) + "\\", StringComparison.Ordinal) || Same(path, folder);
    private static string Leaf(string path) => System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : path;
}
