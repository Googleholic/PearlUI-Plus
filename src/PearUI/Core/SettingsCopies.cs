using System.IO;
using System.Text;

namespace PearUI.Core;

/// <summary>Makes the daily copies of the settings, and puts other settings in place (see <see cref="SettingsBackup"/>).</summary>
internal static class SettingsCopies
{
    private static Timer _hourly;

    /// <summary>A minute after the start and then once an hour, off the UI thread.</summary>
    public static void Start() => _hourly ??= new Timer(_ => Daily(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));

    private static void Daily()
    {
        if (!SettingsStore.Current.DailySettingsCopy) return;
        try { SettingsBackup.Daily(SettingsStore.Folder, DateTime.Now); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    /// <summary>Puts a copy back, after making one of how things are now. PearUI has to start again after it.</summary>
    public static void Restore(string copy)
    {
        var files = SettingsBackup.Open(copy);   // throws when it is damaged, with nothing changed yet
        Before();
        foreach (var (name, data) in files.Where(f => f.Key != "settings.json")) AtomicFile.Write(Path.Combine(SettingsStore.Folder, name), data);
        Use(new UTF8Encoding(false).GetString(files["settings.json"]));
    }

    public static void Import(SettingsBackup.Import import)
    {
        Before();
        if (import.Tags != null) SafeFile.Write(Path.Combine(SettingsStore.Folder, "finder-tags.json"), import.Tags);
        Use(import.Settings);
    }

    private static void Before()
    {
        SettingsStore.Flush();
        SettingsBackup.Make(SettingsStore.Folder, DateTime.Now, before: true);
    }

    private static void Use(string settings)
    {
        bool atSignIn = SettingsStore.Current.StartWithWindows;
        SettingsStore.ReplaceFile(settings);
        var now = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(settings);
        if (now.StartWithWindows != atSignIn) StartupManager.Apply(now.StartWithWindows);   // Windows keeps this one, not the file
    }
}
