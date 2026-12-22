using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

/// <summary>An update must keep people's settings: new defaults arrive once, and a damaged or busy file never means starting over.</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private static string FilePath => Path.Combine(SettingsStore.Folder, "settings.json");

    public SettingsStoreTests()
    {
        Assert.Equal(TestFolder.Data, SettingsStore.Folder);   // or these tests would write over real settings
        SettingsStore.Flush();
        TestFolder.Delete(SettingsStore.Folder);
        Directory.CreateDirectory(SettingsStore.Folder);
    }

    public void Dispose()
    {
        SettingsStore.Flush();
        TestFolder.Delete(SettingsStore.Folder);
    }

    private static AppSettings Load(string json)
    {
        File.WriteAllText(FilePath, json);
        SettingsStore.Load();
        return SettingsStore.Current;
    }

    [Fact]
    public void A_file_from_before_versions_gets_every_new_default_once()
    {
        var s = Load("""{"PinnedApps":[],"Theme":"Dark","DockEnabled":false,"HideTaskbar":false,"WindowControlsEnabled":false,"WindowControlsPosition":"Left","InjectWindowControls":false}""");
        Assert.True(s.DockEnabled);
        Assert.True(s.HideTaskbar);
        Assert.True(s.WindowControlsEnabled);
        Assert.True(s.InjectWindowControls);
        Assert.Equal("Auto", s.WindowControlsPosition);
        Assert.Equal("Dark", s.Theme);   // the user's own choice stays

        // Switched off afterwards: the next start leaves it off.
        s.DockEnabled = false;
        SettingsStore.Save(raiseEvent: false);
        SettingsStore.Load();
        Assert.False(SettingsStore.Current.DockEnabled);
    }

    [Theory]
    [InlineData(1, true, true, "Auto")]     // 2 and 3 are still to come
    [InlineData(2, false, false, "Auto")]   // only 3
    [InlineData(3, false, false, "Right")]  // none: "Right" was chosen
    public void Only_the_steps_a_file_has_not_had_are_run(int version, bool dock, bool taskbar, string position)
    {
        var s = Load($$"""{"SettingsVersion":{{version}},"PinnedApps":[],"DockEnabled":false,"HideTaskbar":false,"WindowControlsEnabled":false,"WindowControlsPosition":"Right"}""");
        Assert.Equal((dock, taskbar, position), (s.DockEnabled, s.HideTaskbar, s.WindowControlsPosition));
        Assert.False(s.WindowControlsEnabled);   // step 1 has been, in all three
    }

    [Fact]
    public void The_side_chosen_for_the_window_buttons_survives_the_last_step() =>
        Assert.Equal("Left", Load("""{"SettingsVersion":2,"PinnedApps":[],"WindowControlsPosition":"Left"}""").WindowControlsPosition);

    [Fact]
    public void Settings_of_a_newer_or_other_version_do_not_stop_it() =>
        Assert.Equal("Light", Load("""{"SettingsVersion":99,"PinnedApps":[],"Theme":"Light","SomethingNew":{"a":1}}""").Theme);

    [Fact]
    public void A_damaged_file_gives_the_settings_from_the_save_before()
    {
        Load("""{"SettingsVersion":3,"PinnedApps":[],"Theme":"Dark"}""");
        SettingsStore.Save(raiseEvent: false);
        SettingsStore.Flush();
        SettingsStore.Save(raiseEvent: false);
        SettingsStore.Flush();
        Assert.Equal("Dark", Load("{ \"Theme\": \"Li").Theme);
    }

    [Fact]
    public void A_file_in_use_is_not_written_over()
    {
        const string mine = """{"SettingsVersion":3,"PinnedApps":[],"Theme":"Dark"}""";
        File.WriteAllText(FilePath, mine);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) SettingsStore.Load();
        SettingsStore.Current.Theme = "Light";
        SettingsStore.Save(raiseEvent: false);
        SettingsStore.Flush();
        Assert.Equal(mine, File.ReadAllText(FilePath));
    }
}
