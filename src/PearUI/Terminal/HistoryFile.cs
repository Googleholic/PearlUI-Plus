using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using PearUI.Core;

namespace PearUI.Terminal;

/// <summary>One command and when it was typed.</summary>
internal sealed record HistoryEntry(string Text, DateTime Time);

/// <summary>
/// The command history on disk: only this user (and Windows itself) can read it and its backup, and lines with a secret from before they were
/// left out are taken out of both. Rights that can't be set never stop the history from being saved. Plain C# so the tests can link it.
/// </summary>
internal static class HistoryFile
{
    /// <summary>The kept lines, oldest first, without the ones that carry a secret. <paramref name="cleaned"/>: the file still has some of those.</summary>
    public static List<HistoryEntry> Read(string path, out SafeFileState state, out bool cleaned)
    {
        var all = SafeFile.Read(path, Parse, out state) ?? new();
        var kept = Clean(all);
        cleaned = kept.Count < all.Count;
        return kept;
    }

    private static List<HistoryEntry> Parse(string text) => JsonSerializer.Deserialize<List<HistoryEntry>>(text);

    private static List<HistoryEntry> Clean(List<HistoryEntry> all) => all.Where(e => e?.Text != null && HistorySecrets.MayKeep(e.Text)).ToList();

    public static void Write(string path, List<HistoryEntry> items, Action<Exception> note)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // SafeFile writes over this one and moves it into place, so the text is never in a file that others can read.
        string temp = path + ".tmp";
        Try(note, () => { if (!File.Exists(temp)) File.Create(temp).Dispose(); });
        Protect(temp, note);
        SafeFile.Write(path, JsonSerializer.Serialize(items));
        ProtectAll(path, note);
    }

    /// <summary>Takes lines with a secret out of the backup, which is the file as it was one save ago.</summary>
    public static void CleanBackup(string path, Action<Exception> note)
    {
        string backup = SafeFile.BackupOf(path);
        Try(note, () =>
        {
            if (!File.Exists(backup)) return;
            List<HistoryEntry> all;
            try { all = Parse(File.ReadAllText(backup)); }
            catch (JsonException) { return; }
            if (all == null) return;
            var kept = Clean(all);
            if (kept.Count == all.Count) return;
            string temp = backup + ".tmp";
            File.Create(temp).Dispose();
            Protect(temp, note);
            File.WriteAllText(temp, JsonSerializer.Serialize(kept));
            File.Move(temp, backup, overwrite: true);
        });
    }

    public static void ProtectAll(string path, Action<Exception> note)
    {
        foreach (string file in new[] { path, SafeFile.BackupOf(path), SafeFile.DamagedCopyOf(path) }) Protect(file, note);
    }

    /// <summary>Full access for this user and SYSTEM, nothing for anyone else and nothing from the folder.</summary>
    public static void Protect(string file, Action<Exception> note) => Try(note, () =>
    {
        var info = new FileInfo(file);
        if (!info.Exists) return;
        using var me = WindowsIdentity.GetCurrent();
        var allowed = new[] { me.User, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) };
        if (IsProtected(info.GetAccessControl(AccessControlSections.Access), allowed)) return;

        var rights = new FileSecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in allowed) rights.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, AccessControlType.Allow));
        info.SetAccessControl(rights);
    });

    private static bool IsProtected(FileSecurity now, SecurityIdentifier[] allowed)
    {
        if (!now.AreAccessRulesProtected) return false;
        var rules = now.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        return rules.All(r => r.AccessControlType == AccessControlType.Allow && allowed.Contains(r.IdentityReference))
            && allowed.All(who => rules.Any(r => r.IdentityReference.Equals(who) && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)));
    }

    private static void Try(Action<Exception> note, Action act)
    {
        try { act(); }
        catch (Exception ex) { note?.Invoke(ex); }
    }
}
