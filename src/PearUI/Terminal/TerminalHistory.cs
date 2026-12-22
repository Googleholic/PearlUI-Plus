using System.IO;
using PearUI.Core;

namespace PearUI.Terminal;

/// <summary>
/// Commands typed in PearUI Terminal, kept between sessions in %APPDATA%\PearUI\terminal-history.json. Lines that carry a password or a token,
/// or start with a space, are left out (<see cref="HistorySecrets"/>), and nothing is kept while it is off in Settings.
/// </summary>
internal static class TerminalHistory
{
    private const int Max = 2000;
    private static readonly object Gate = new();
    private static List<HistoryEntry> _items;
    private static bool _maySave = true;
    private static Task _saving = Task.CompletedTask;

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PearUI", "terminal-history.json");

    public static bool On => SettingsStore.Current.TerminalKeepHistory;

    private static List<HistoryEntry> Items
    {
        get
        {
            if (_items != null) return _items;
            _items = HistoryFile.Read(FilePath, out var state, out bool cleaned);
            _maySave = state != SafeFileState.Locked;   // it may be perfectly good: don't write over it with a short one
            if (cleaned) Save();
            InBackground(() =>
            {
                HistoryFile.CleanBackup(FilePath, Note);   // after the save above, which made the old file the backup
                HistoryFile.ProtectAll(FilePath, Note);
            });
            return _items;
        }
    }

    /// <summary>Reads the file on another thread, so it is there by the time it is asked for.</summary>
    public static void Load() => Task.Run(() => { lock (Gate) _ = Items; });

    /// <summary>Newest first.</summary>
    public static List<HistoryEntry> All()
    {
        lock (Gate) { var l = new List<HistoryEntry>(Items); l.Reverse(); return l; }
    }

    /// <param name="text">As typed: a space in front means it is not to be kept.</param>
    public static void Add(string text)
    {
        text = (text ?? "").TrimEnd();
        if (!On || text.Length > 2000 || !HistorySecrets.MayKeep(text)) return;
        lock (Gate)
        {
            var items = Items;
            if (items.Count > 0 && items[^1].Text == text) return; // same command twice in a row
            items.Add(new HistoryEntry(text, DateTime.Now));
            if (items.Count > Max) items.RemoveRange(0, items.Count - Max);
            Save();
        }
    }

    public static void Clear()
    {
        lock (Gate) { Items.Clear(); _maySave = true; Save(forget: true); }
    }

    /// <summary>Writes the list on another thread, one save after the other. <paramref name="forget"/>: the older copies go too.</summary>
    private static void Save(bool forget = false)
    {
        if (!_maySave) return;
        var now = _items.ToList();
        InBackground(() =>
        {
            HistoryFile.Write(FilePath, now, Note);
            if (!forget) return;
            File.Delete(SafeFile.BackupOf(FilePath));
            File.Delete(SafeFile.DamagedCopyOf(FilePath));
        });
    }

    private static void InBackground(Action act) => _saving = _saving.ContinueWith(_ =>
    {
        try { act(); }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }, TaskScheduler.Default);

    private static void Note(Exception quiet) => ErrorLog.Note(quiet);
}
