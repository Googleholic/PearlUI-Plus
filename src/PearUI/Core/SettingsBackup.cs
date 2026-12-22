using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PearUI.Terminal;

namespace PearUI.Core;

public partial class AppSettings
{
    /// <summary>Keep a copy of the settings for every day they changed, for two weeks.</summary>
    public bool DailySettingsCopy { get; set; } = true;
}

/// <summary>
/// Settings in one file to take to another PC, and a copy for each day they changed. Plain C# so the tests can link it; the user's side of it is
/// in Settings\BackupPanel.
/// </summary>
internal static class SettingsBackup
{
    public const string Extension = ".pearsettings";
    private const string App = "PearlUI+ settings";
    private const int Format = 1;
    private const long Largest = 20 * 1024 * 1024;

    /// <summary>Stands in an exported file where a password or key was. Importing keeps what the PC has there.</summary>
    public const string LeftOut = "(left out)";

    /// <summary>What happened on this PC or belongs to its hardware, rather than what somebody chose. (The monitors: a brightness command they don't obey can harm them.)</summary>
    private static readonly HashSet<string> OfThisPc = new()
    {
        nameof(AppSettings.OnboardingDone), nameof(AppSettings.SkippedUpdate), nameof(AppSettings.LastUpdateCheck), nameof(AppSettings.MacIconsMonth),
        nameof(AppSettings.MacIconsSearches), nameof(AppSettings.ActiveFocus), nameof(AppSettings.QuietBeforeFocus), nameof(AppSettings.MonitorsWithoutBrightness),
    };

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ================= one file to take along =================
    /// <param name="settings">The text of settings.json.</param>
    /// <param name="tags">The text of finder-tags.json, or null.</param>
    /// <param name="secrets">Also passwords and keys, as they are.</param>
    public static string Export(string settings, string tags, bool secrets, out int leftOut)
    {
        var all = JsonNode.Parse(settings).AsObject();
        foreach (string name in OfThisPc) all.Remove(name);
        leftOut = secrets ? 0 : Hide(all);
        var file = new JsonObject { ["App"] = App, ["Format"] = Format, ["Settings"] = all };
        if (tags != null) file["FinderTags"] = JsonNode.Parse(tags);
        return file.ToJsonString(Readable);
    }

    private static readonly Regex SecretName = new("(api_?key|password|passphrase|secret|token)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static int Hide(JsonNode node, string name = "")
    {
        int n = 0;
        if (node is JsonObject o) foreach (var (key, value) in o.ToList()) n += Hide(value, key);
        else if (node is JsonArray a) foreach (var item in a.ToList()) n += Hide(item, name);
        else if (node is JsonValue v && v.TryGetValue(out string text) && text.Length > 0 && (SecretName.IsMatch(name) || HistorySecrets.HasSecret(text)))
        {
            v.ReplaceWith(LeftOut);
            n++;
        }
        return n;
    }

    public sealed record Change(string Name, string From, string To);

    /// <param name="Settings">The new text of settings.json.</param>
    /// <param name="Tags">The new text of finder-tags.json; null: stays as it is.</param>
    /// <param name="Commands">Commands in search actions that this PC does not have yet: whoever made the file could have put anything there.</param>
    public sealed record Import(string Settings, string Tags, IReadOnlyList<Change> Changes, IReadOnlyList<string> Commands);

    /// <summary>What importing <paramref name="file"/> would make of the settings. Changes nothing.</summary>
    /// <exception cref="FormatException">It is not such a file, or a newer PearlUI+ made it.</exception>
    public static Import Read(string file, string current)
    {
        try
        {
            if (JsonNode.Parse(file) is not JsonObject root || (string)root["App"] != App || root["Settings"] is not JsonObject given) throw new FormatException("other file");
            var defaults = JsonSerializer.SerializeToNode(new AppSettings()).AsObject();
            var now = JsonNode.Parse(current).AsObject();
            const string version = nameof(AppSettings.SettingsVersion);
            if ((int?)root["Format"] is not { } format || format > Format || (int?)given[version] > (int?)now[version]) throw new FormatException("newer");

            var result = now.DeepClone().AsObject();
            var changes = new List<Change>();
            foreach (var (name, value) in given)
            {
                // Unknown: from another version. Null where PearUI always has something: a list it goes through at start-up.
                if (OfThisPc.Contains(name) || !defaults.TryGetPropertyValue(name, out var usual) || value == null && usual != null) continue;
                var before = now[name] ?? usual;
                var after = Fill(value, before);
                if (JsonNode.DeepEquals(before, after)) continue;
                result[name] = after;
                if (name != version) changes.Add(new(Words(name), Show(name, before), Show(name, after)));
            }
            string text = result.ToJsonString(new() { WriteIndented = true });
            if (JsonSerializer.Deserialize<AppSettings>(text) == null) throw new FormatException("other file");

            string tags = null;
            if (root["FinderTags"] is JsonObject t) tags = t.ToJsonString(new() { WriteIndented = true });
            var known = CommandsIn(now).ToHashSet();
            return new(text, tags, changes, CommandsIn(result).Where(c => !known.Contains(c)).Distinct().ToList());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or OverflowException) { throw new FormatException("other file", ex); }
    }

    /// <summary>A copy of <paramref name="given"/> with this PC's own passwords and keys where the file has none.</summary>
    private static JsonNode Fill(JsonNode given, JsonNode mine)
    {
        switch (given)
        {
            case JsonObject o:
                var made = new JsonObject();
                foreach (var (key, value) in o) made[key] = Fill(value, (mine as JsonObject)?[key]);
                return made;
            case JsonArray a:
                // The same thing in both lists has the same id, wherever it is in them.
                return new JsonArray(a.Select(item => Fill(item, item is JsonObject i && i["Id"] is JsonValue id && mine is JsonArray list
                    ? list.FirstOrDefault(m => m is JsonObject x && x["Id"] is JsonValue other && JsonNode.DeepEquals(id, other)) : null)).ToArray());
            case JsonValue v when v.TryGetValue(out string text) && text == LeftOut:
                return mine is JsonValue ? mine.DeepClone() : JsonValue.Create("");
            default:
                return given?.DeepClone();
        }
    }

    private static IEnumerable<string> CommandsIn(JsonObject settings) =>
        from a in (settings["UserActions"] as JsonArray ?? new()).OfType<JsonObject>()
        let target = a["Target"]?.ToString()
        where !string.IsNullOrWhiteSpace(target)
        select a["Name"] + ": " + target;

    /// <summary>DockAutoHide → Dock auto hide</summary>
    private static string Words(string name)
    {
        string spaced = Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])", " ");
        return spaced[..1] + spaced[1..].ToLowerInvariant();
    }

    private static string Show(string name, JsonNode value)
    {
        if (value is JsonArray a) return a.Count.ToString(CultureInfo.CurrentCulture) + " ×";
        if (value is JsonObject o) return o.Count.ToString(CultureInfo.CurrentCulture) + " ×";
        if (value == null) return "–";
        if (value.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return value.GetValue<bool>() ? "On" : "Off";
        string text = value.ToString();
        if (text.Length == 0) return "–";
        if (SecretName.IsMatch(name) || HistorySecrets.HasSecret(text)) return "••••";
        return text.Length > 60 ? text[..60] + "…" : text;
    }

    // ================= copies on this PC =================
    private const int KeepDays = 14;

    /// <summary>What a copy holds. (Not what PearUI only keeps for itself, such as how the banners of other apps were set before it hid them.)</summary>
    private static readonly string[] Files = { "settings.json", "finder-tags.json", "calendars.dat" };

    public sealed record Copy(string Path, DateTime Made, bool BeforeChange);

    private static readonly Regex Name = new(@"^settings-(\d{4}-\d\d-\d\d-\d{6})(-before)?\.zip$", RegexOptions.CultureInvariant);

    public static string BackupsIn(string folder) => Path.Combine(folder, "Backups");

    /// <summary>The copies there are, newest first.</summary>
    public static List<Copy> Copies(string folder)
    {
        if (!Directory.Exists(BackupsIn(folder))) return new();
        return (from path in Directory.EnumerateFiles(BackupsIn(folder), "settings-*.zip")
                let m = Name.Match(Path.GetFileName(path))
                where m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                let made = DateTime.ParseExact(m.Groups[1].Value, "yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture)
                orderby made descending
                select new Copy(path, made, m.Groups[2].Success)).ToList();
    }

    /// <summary>Makes a copy when the settings changed since the last one and that was not today, and lets go of the ones older than two weeks.</summary>
    public static bool Daily(string folder, DateTime now)
    {
        var copies = Copies(folder);
        string settings = Path.Combine(folder, Files[0]);
        bool due = File.Exists(settings) && copies.All(c => c.BeforeChange || c.Made.Date != now.Date)
            && (copies.Count == 0 || File.GetLastWriteTime(settings) > copies[0].Made);
        if (due) Make(folder, now, before: false);
        foreach (var old in Copies(folder).Skip(1).Where(c => c.Made < now.AddDays(-KeepDays))) File.Delete(old.Path);   // the newest stays, however old
        return due;
    }

    public static string Make(string folder, DateTime now, bool before)
    {
        Directory.CreateDirectory(BackupsIn(folder));
        string path = Path.Combine(BackupsIn(folder), "settings-" + now.ToString("yyyy-MM-dd-HHmmss", CultureInfo.InvariantCulture) + (before ? "-before" : "") + ".zip");
        string temp = path + ".tmp";
        using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
            foreach (string name in Files)
            {
                string file = Path.Combine(folder, name);
                if (!File.Exists(file)) continue;
                using var to = zip.CreateEntry(name).Open();
                using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                from.CopyTo(to);
            }
        File.Move(temp, path, overwrite: true);
        return path;
    }

    /// <summary>The files in a copy, only the ones that belong there. Throws when it is damaged, before anything is changed.</summary>
    public static Dictionary<string, byte[]> Open(string copy)
    {
        var found = new Dictionary<string, byte[]>();
        using var zip = ZipFile.OpenRead(copy);
        foreach (var entry in zip.Entries.Where(e => Files.Contains(e.FullName)))
        {
            if (entry.Length > Largest) throw new InvalidDataException(entry.FullName);
            using var from = entry.Open();
            var to = new MemoryStream();
            from.CopyTo(to);
            found[entry.FullName] = to.ToArray();
        }
        if (!found.TryGetValue(Files[0], out var settings) || JsonSerializer.Deserialize<AppSettings>(settings) == null) throw new InvalidDataException(Files[0]);
        return found;
    }
}
