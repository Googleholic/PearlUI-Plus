using Microsoft.Win32;
using PearUI.Finder;
using Xunit;

namespace PearUI.Tests;

/// <summary>Runs against a key of its own, never the one Windows reads.</summary>
public sealed class FolderDefaultTests : IDisposable
{
    private readonly string _name = @"Software\PearUI.Tests\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _root;

    public FolderDefaultTests() => _root = Registry.CurrentUser.CreateSubKey(_name);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_name, false);
        try { Registry.CurrentUser.DeleteSubKey(@"Software\PearUI.Tests", false); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { }   // another run is using it
    }

    private string Default(string kind) { using var k = _root.OpenSubKey($@"Software\Classes\{kind}\shell"); return k?.GetValue("") as string; }
    private void SetDefault(string kind, string verb) { using var k = _root.CreateSubKey($@"Software\Classes\{kind}\shell"); k.SetValue("", verb); }
    private bool Exists(string path) { using var k = _root.OpenSubKey(@"Software\Classes\" + path); return k != null; }

    [Theory]
    [InlineData("Directory")]
    [InlineData("Drive")]
    public void TurningItOffLeavesNothingBehind(string kind)
    {
        FolderDefault.Set(true, _root);
        Assert.Equal(FolderDefault.Verb, Default(kind));
        using (var command = _root.OpenSubKey($@"Software\Classes\{kind}\shell\{FolderDefault.Verb}\command"))
            Assert.Contains(FolderDefault.Argument + " \"%1\"", (string)command.GetValue(""));
        FolderDefault.Set(false, _root);
        Assert.False(Exists(kind));
    }

    [Fact]
    public void AnotherProgramsDefaultComesBackEvenAfterACrash()
    {
        SetDefault("Directory", "other");
        FolderDefault.Set(true, _root);
        FolderDefault.Set(true, _root);   // PearUI crashed and started again: it must not take itself for the one before
        FolderDefault.Set(false, _root);
        Assert.Equal("other", Default("Directory"));
        Assert.False(Exists($@"Directory\shell\{FolderDefault.Verb}"));
    }

    [Fact]
    public void ADefaultChosenSinceIsLeftAlone()
    {
        FolderDefault.Set(true, _root);
        SetDefault("Directory", "other");
        FolderDefault.Set(false, _root);
        Assert.Equal("other", Default("Directory"));
    }

    [Fact]
    public void OtherActionsAreKept()
    {
        _root.CreateSubKey(@"Software\Classes\Directory\shell\terminal").Dispose();
        FolderDefault.Set(true, _root);
        FolderDefault.Set(false, _root);
        Assert.True(Exists(@"Directory\shell\terminal"));
        Assert.Null(Default("Directory"));
    }

    [Theory]
    [InlineData(@"C:\Users\me\My files", @"C:\Users\me\My files")]
    [InlineData("C:\"", @"C:\")]   // how "C:\" arrives
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\server\share\x", @"\\server\share\x")]
    [InlineData("docs", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ReadsTheFolderWindowsPasses(string argument, string folder) => Assert.Equal(folder, FolderDefault.FolderFrom(argument));

    [Fact]
    public void IsStartedTheWayItRuns()
    {
        Assert.Equal("\"C:\\App\\PearUI.exe\" --open-folder \"%1\"", FolderDefault.CommandLine(@"C:\App\PearUI.exe", @"C:\App\PearUI.dll"));
        Assert.Equal("\"C:\\net\\dotnet.exe\" \"C:\\App\\PearUI.dll\" --open-folder \"%1\"", FolderDefault.CommandLine(@"C:\net\dotnet.exe", @"C:\App\PearUI.dll"));
    }
}
