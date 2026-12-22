using PearUI.ActivityMonitor;
using Xunit;

namespace PearUI.Tests;

public class QuitRulesTests
{
    private const int Self = 900;

    // explorer(100) → editor(200) → helper(201) → worker(202); editor → PearUI(900) → tool(901); editor → explorer(300) → game(301)
    private static readonly ProcLink[] All =
    {
        new(4, 0, 0, "System"), new(50, 4, 1, "smss.exe"), new(60, 50, 2, "csrss.exe"), new(70, 50, 2, "wininit.exe"),
        new(80, 70, 3, "services.exe"), new(90, 80, 4, "svchost.exe"), new(91, 90, 5, "RuntimeBroker.exe"), new(95, 50, 4, "dwm.exe"),
        new(100, 99, 10, "explorer.exe"), new(200, 100, 20, "editor.exe"), new(201, 200, 21, "helper.exe"), new(202, 201, 22, "worker.exe"),
        new(Self, 200, 23, "PearUI.exe"), new(901, Self, 24, "tool.exe"), new(300, 200, 25, "Explorer.EXE"), new(301, 300, 26, "game.exe"),
        new(203, 200, 5, "older.exe"),   // its parent was another process that had the number 200 before
    };

    private static int[] End(int pid) => QuitRules.ToEnd(pid, All.First(p => p.Pid == pid).Started, Self, All).Select(p => p.Pid).ToArray();

    [Theory]
    [InlineData("csrss.exe"), InlineData("winlogon.exe"), InlineData("wininit.exe"), InlineData("services.exe"), InlineData("LSASS.exe"), InlineData("smss.exe"), InlineData("Registry")]
    public void The_core_of_Windows_is_never_ended(string name)
    {
        Assert.True(QuitRules.PartOfWindows(1234, name));
        Assert.Empty(QuitRules.ToEnd(1234, 1, Self, new ProcLink[] { new(1234, 4, 1, name) }));
    }

    [Fact]
    public void System_is_part_of_Windows_whatever_it_is_called() => Assert.True(QuitRules.PartOfWindows(4, ""));

    [Fact]
    public void An_ordinary_program_is_not() => Assert.False(QuitRules.PartOfWindows(1234, "servicesHelper.exe"));

    [Theory]
    [InlineData(100), InlineData(90), InlineData(95), InlineData(Self)]
    public void Explorer_svchost_dwm_and_PearUI_go_alone(int pid) => Assert.Equal(new[] { pid }, End(pid));

    [Fact]
    public void A_program_takes_along_what_it_started_but_not_PearUI_or_Explorer_and_theirs() => Assert.Equal(new[] { 200, 201, 202 }, End(200));

    [Fact]
    public void A_process_that_got_the_number_of_the_chosen_one_is_left_alone() => Assert.Empty(QuitRules.ToEnd(200, 19, Self, All));

    [Fact]
    public void Two_that_name_each_other_as_parent_do_not_go_round_for_ever()
    {
        var pair = new ProcLink[] { new(10, 11, 5, "a.exe"), new(11, 10, 5, "b.exe") };
        Assert.Equal(2, QuitRules.ToEnd(10, 5, Self, pair).Count);
    }
}
