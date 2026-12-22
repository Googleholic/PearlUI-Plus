using PearUI.Core;
using Xunit;

namespace PearUI.Tests;

public class SameProgramTests
{
    private static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows), Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    [Fact]
    public void A_launcher_and_the_program_below_it_are_one_app()
    {
        Assert.True(SameProgram.Is(Local + @"\Discord\app-1.0\Discord.exe", Local + @"\Discord\Update.exe"));
        Assert.True(SameProgram.Is(Local + @"\Discord\Update.exe", Local + @"\discord\app-1.0\Discord.exe"));
        Assert.True(SameProgram.Is(@"C:\App\a.exe", @"C:\App\b.exe"));
        Assert.True(SameProgram.Is(Win + @"\notepad.exe", Win + @"\Notepad.exe"));
    }

    [Fact]
    public void Sharing_a_folder_of_Windows_is_not_enough()
    {
        Assert.False(SameProgram.Is(Win + @"\System32\a.exe", Win + @"\System32\b.exe"));
        Assert.False(SameProgram.Is(Win + @"\System32\a.exe", Win + @"\explorer.exe"));
        Assert.False(SameProgram.Is(Local + @"\Programs\A\a.exe", Local + @"\Programs\b.exe"));
        Assert.False(SameProgram.Is(@"D:\A\a.exe", @"D:\b.exe"));
        Assert.False(SameProgram.Is(@"C:\App\a.exe", @"C:\App2\b.exe"));
        Assert.False(SameProgram.Is(null, @"C:\App\b.exe"));
    }
}
