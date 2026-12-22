using System.IO;
using System.Text.RegularExpressions;
using PearUI.Core;

namespace PearUI.Finder;

/// <summary>
/// What is known about the drives. Each is asked by itself, in the background, so one that does not answer keeps only itself waiting;
/// until then, and whenever it is slow, what it said last time is shown. For the UI thread.
/// </summary>
internal static class Drives
{
    /// <param name="Account">Google Drive only: the address in its label. <paramref name="Inside"/> is then where its files start.</param>
    public sealed record Facts(string Root, bool Ready, DriveType Type = DriveType.Unknown, string Label = "", long Total = 0, long Free = 0, string Account = null, string Host = null, string Inside = null);

    public sealed class Drive
    {
        public string Root { get; init; }
        public Facts Facts { get; set; }
        /// <summary>It was asked, and did not answer in time.</summary>
        public bool Late { get; set; }
        public Task Pending { get; set; }
        public bool Waiting => Facts == null || Late;
        public bool Google => Facts?.Account != null;
        public string Name => Facts is { Ready: true } f ? f.Label + " (" + Root.TrimEnd('\\') + ")" : Root.TrimEnd('\\');
    }

    private static List<Drive> _all = new();

    public static IReadOnlyList<Drive> All => _all;

    /// <summary>A drive came, went, or said something new.</summary>
    public static event Action Changed;

    /// <summary>Asks every drive again. Done when all have answered, which can be never: do not simply wait for it.</summary>
    public static Task Refresh()
    {
        string[] letters;
        try { letters = Environment.GetLogicalDrives(); } catch { return Task.CompletedTask; }   // only which letters are in use: no drive is asked
        bool same = letters.SequenceEqual(_all.Select(d => d.Root), StringComparer.OrdinalIgnoreCase);
        if (!same) _all = letters.Select(l => _all.Find(d => string.Equals(d.Root, l, StringComparison.OrdinalIgnoreCase)) ?? new Drive { Root = l }).ToList();
        var asked = Task.WhenAll(_all.Select(Ask).ToList());
        if (!same) Changed?.Invoke();
        return asked;
    }

    /// <summary>The name of the drive with this root as far as it is known, otherwise its letter. The drive is asked again meanwhile.</summary>
    public static string NameOf(string root, bool ask)
    {
        var drive = _all.Find(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
        if (ask && drive != null) _ = Ask(drive);
        return drive?.Name ?? root.TrimEnd('\\');
    }

    private static Task Ask(Drive drive) => drive.Pending is { IsCompleted: false } pending ? pending : drive.Pending = Look(drive);

    private static async Task Look(Drive drive)
    {
        var answer = Disk.Ask(drive.Root, () => Read(drive.Root));
        if (!await Disk.Within(answer)) { drive.Late = true; Changed?.Invoke(); }
        Facts facts;
        try { facts = await answer; } catch { facts = new(drive.Root, false); }
        bool news = drive.Late || facts != drive.Facts;
        (drive.Facts, drive.Late) = (facts, false);
        if (news) Changed?.Invoke();
    }

    /// <summary>Asks the drive itself: never on the UI thread.</summary>
    private static Facts Read(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            if (!d.IsReady) return new(root, false);
            string label = d.VolumeLabel;
            var facts = new Facts(root, true, d.DriveType,
                string.IsNullOrWhiteSpace(label) ? (d.DriveType == DriveType.Removable ? Loc.T("Removable Disk") : Loc.T("Local Disk")) : label, d.TotalSize, d.AvailableFreeSpace);
            if (d.DriveType != DriveType.Fixed || d.DriveFormat != "FAT32") return facts;
            // "name@example.com - Google Drive", cut to 32 characters: a long address leaves only "name@example.com -...".
            var m = Regex.Match(label, @"^([^\s@]+@([^\s@.]+)[^\s@]*?)( -|\.\.\.|$)");
            if (!m.Success) return facts;
            // Straight into My Drive, unless there is something beside it (shared drives).
            string inside = root;
            try
            {
                var folders = d.RootDirectory.EnumerateDirectories().Where(x => (x.Attributes & FileAttributes.Hidden) == 0).Take(2).ToList();
                if (folders.Count == 1) inside = folders[0].FullName;
            }
            catch { }
            return facts with { Account = m.Groups[1].Value, Host = m.Groups[2].Value, Inside = inside };
        }
        catch { return new(root, false); }
    }

    /// <summary>
    /// Google Drive shows each account as a drive letter whose label starts with the account's address. They belong with the cloud folders,
    /// by a name that fits: "Google Drive", or with several accounts "Gmail Drive", "Example Drive".
    /// </summary>
    public static List<(string Name, Drive Drive)> Google()
    {
        var found = _all.Where(d => d.Google).ToList();
        return found.Select(d => (found.Count == 1 ? "Google Drive" : char.ToUpper(d.Facts.Host[0]) + d.Facts.Host[1..] + " Drive", d)).ToList();
    }

    /// <summary>This PC: a card for each drive. One that has not answered is there by its letter.</summary>
    public static List<FinderItem> Items()
    {
        var result = new List<FinderItem>();
        foreach (var d in _all)
        {
            if (d.Facts is { Ready: false } && !d.Late) continue;
            long total = d.Facts?.Total ?? 0, free = d.Facts?.Free ?? 0;
            string usage = d.Waiting ? Disk.Waiting(d.Root, d.Late) : Loc.F("{0} free of {1}", FinderWindow.DriveBytes(free), FinderWindow.DriveBytes(total));
            result.Add(new FinderItem
            {
                Name = d.Name, Path = d.Root, IsDir = true, IsDrive = true, Kind = Loc.T("Drive"),
                Size = total, SizeText = total > 0 || !d.Waiting ? FinderWindow.DriveBytes(total) : "", UsageText = usage, DateText = usage,   // in the list view the usage fills the date column
                UsedFraction = total > 0 ? (double)(total - free) / total : 0,
            });
        }
        return result;
    }
}
