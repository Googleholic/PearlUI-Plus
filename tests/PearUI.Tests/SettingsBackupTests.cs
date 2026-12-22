using System.IO.Compression;
using System.Text.Json;
using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class SettingsBackupTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pear-backup").FullName;
    public void Dispose() => TestFolder.Delete(_folder);

    private static string Json(Action<AppSettings> set = null)
    {
        var s = new AppSettings { SettingsVersion = 3 };
        set?.Invoke(s);
        return JsonSerializer.Serialize(s);
    }

    private static AppSettings Settings(string json) => JsonSerializer.Deserialize<AppSettings>(json);

    [Fact]
    public void What_was_exported_comes_back_and_the_preview_names_what_changes()
    {
        string file = SettingsBackup.Export(Json(s => { s.DockAutoHide = false; s.DockIconSize = 64; }), "{\"a\":1}", false, out int left);
        var import = SettingsBackup.Read(file, Json());
        Assert.Equal(0, left);
        Assert.Equal(new[] { new SettingsBackup.Change("Dock icon size", "48", "64"), new("Dock auto hide", "On", "Off") }, import.Changes);
        Assert.Equal(64, Settings(import.Settings).DockIconSize);
        Assert.Contains("\"a\"", import.Tags);
        Assert.Empty(SettingsBackup.Read(file, import.Settings).Changes);
    }

    [Fact]
    public void Keys_are_left_out_unless_asked_for_and_the_PC_keeps_its_own()
    {
        string mine = Json(s => s.MacIconsApiKey = "abc123");
        string without = SettingsBackup.Export(mine, null, false, out int left);
        Assert.Equal(1, left);
        Assert.DoesNotContain("abc123", without);
        Assert.Equal("own", Settings(SettingsBackup.Read(without, Json(s => s.MacIconsApiKey = "own")).Settings).MacIconsApiKey);
        Assert.Equal("", Settings(SettingsBackup.Read(without, Json()).Settings).MacIconsApiKey);

        var with = SettingsBackup.Read(SettingsBackup.Export(mine, null, true, out _), Json());
        Assert.Equal("abc123", Settings(with.Settings).MacIconsApiKey);
        Assert.DoesNotContain(with.Changes, c => c.To.Contains("abc123"));
    }

    [Fact]
    public void A_secret_inside_a_text_is_found_too()
    {
        string file = SettingsBackup.Export(Json(s => s.ServerPage = "https://user:hunter2@example.com/status"), null, false, out int left);
        Assert.Equal(1, left);
        Assert.DoesNotContain("hunter2", file);
    }

    [Fact]
    public void What_belongs_to_this_PC_stays()
    {
        string file = SettingsBackup.Export(Json(s => { s.MonitorsWithoutBrightness.Clear(); s.SkippedUpdate = "9"; }), null, true, out _)
            .Replace("\"Settings\": {", "\"Settings\": { \"MonitorsWithoutBrightness\": [],");
        var import = SettingsBackup.Read(file, Json(s => s.MonitorsWithoutBrightness.Add("ABC1234")));
        Assert.Equal(new[] { "ABC1234" }, Settings(import.Settings).MonitorsWithoutBrightness);
        Assert.Empty(import.Changes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"App\":\"another\",\"Format\":1,\"Settings\":{}}")]
    [InlineData("{\"App\":\"PearlUI+ settings\",\"Format\":2,\"Settings\":{}}")]
    [InlineData("{\"App\":\"PearlUI+ settings\",\"Settings\":{}}")]
    [InlineData("{\"App\":\"PearlUI+ settings\",\"Format\":1,\"Settings\":{\"SettingsVersion\":99}}")]
    [InlineData("{\"App\":\"PearlUI+ settings\",\"Format\":1,\"Settings\":{\"DockIconSize\":\"big\"}}")]
    public void Other_files_are_refused(string file) => Assert.ThrowsAny<FormatException>(() => SettingsBackup.Read(file, Json()));

    [Fact]
    public void Unknown_names_and_missing_lists_are_skipped()
    {
        var import = SettingsBackup.Read("{\"App\":\"PearlUI+ settings\",\"Format\":1,\"Settings\":{\"Shortcuts\":null,\"Nonsense\":1}}", Json());
        Assert.Empty(import.Changes);
        Assert.NotNull(Settings(import.Settings).Shortcuts);
    }

    [Fact]
    public void One_copy_for_a_day_with_changes_kept_for_two_weeks()
    {
        string settings = Path.Combine(_folder, "settings.json");
        var day = new DateTime(2030, 3, 1, 9, 0, 0);
        void Changed(DateTime when) { File.WriteAllText(settings, Json()); File.SetLastWriteTime(settings, when); }

        Assert.False(SettingsBackup.Daily(_folder, day));   // no settings yet
        Changed(day.AddHours(-1));
        Assert.True(SettingsBackup.Daily(_folder, day));
        Changed(day.AddHours(1));
        Assert.False(SettingsBackup.Daily(_folder, day.AddHours(2)));    // one a day
        Assert.True(SettingsBackup.Daily(_folder, day.AddDays(1)));      // the change of yesterday
        Assert.False(SettingsBackup.Daily(_folder, day.AddDays(2)));     // nothing changed
        Assert.False(SettingsBackup.Daily(_folder, day.AddDays(40)));
        Assert.Single(SettingsBackup.Copies(_folder));                   // the last one is never thrown away
    }

    [Fact]
    public void A_copy_gives_back_only_what_belongs_in_it()
    {
        File.WriteAllText(Path.Combine(_folder, "settings.json"), Json(s => s.DockIconSize = 70));
        string copy = SettingsBackup.Make(_folder, new DateTime(2030, 3, 1), before: true);
        using (var zip = ZipFile.Open(copy, ZipArchiveMode.Update))
            using (var w = new StreamWriter(zip.CreateEntry("../evil.txt").Open())) w.Write("x");
        var files = SettingsBackup.Open(copy);
        Assert.Equal(new[] { "settings.json" }, files.Keys);
        Assert.True(Assert.Single(SettingsBackup.Copies(_folder)).BeforeChange);

        string bad = Path.Combine(_folder, "bad.zip");
        using (var zip = ZipFile.Open(bad, ZipArchiveMode.Create)) zip.CreateEntry("finder-tags.json");
        Assert.Throws<InvalidDataException>(() => SettingsBackup.Open(bad));
    }
}
