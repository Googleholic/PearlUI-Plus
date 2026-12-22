using PearUI.ControlCenter;
using Xunit;

namespace PearUI.Tests;

public class AutoFocusTests
{
    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    [Theory]
    [InlineData("ms-teams", true)]
    [InlineData("MSTeams", true)]
    [InlineData("Microsoft Teams", true)]
    [InlineData("Google Chrome", true)]
    [InlineData("msedge", true)]
    [InlineData("Zoom Meetings", true)]
    [InlineData("SoundRecorder", false)]
    [InlineData("obs64", false)]
    [InlineData("Claude", false)]
    public void Call_apps_are_known_by_the_names_Windows_gives(string app, bool call) =>
        Assert.Equal(call, AutoFocusPolicy.IsCall(new[] { app }, AutoFocusPolicy.DefaultApps));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(" , ,")]
    public void An_empty_list_matches_nothing(string list) => Assert.False(AutoFocusPolicy.IsCall(new[] { "Teams", null }, list));

    [Fact]
    public void Goes_on_after_ten_seconds_and_off_thirty_seconds_after_the_call()
    {
        var p = new AutoFocusPolicy();
        Assert.Equal(FocusMove.None, p.Step(At(100), true, false, false));
        Assert.Equal(At(10), p.Next(At(100)));
        Assert.Equal(FocusMove.On, p.Step(At(110), true, false, false));
        Assert.True(p.Ours);
        Assert.Equal(FocusMove.None, p.Step(At(500), false, true, false));
        Assert.Equal(At(30), p.Next(At(500)));
        Assert.Equal(FocusMove.Off, p.Step(At(530), false, true, false));
        Assert.False(p.Ours);
        Assert.Null(p.Next(At(531)));
    }

    [Fact]
    public void A_short_use_or_a_short_gap_changes_nothing()
    {
        var p = new AutoFocusPolicy();
        p.Step(At(0), true, false, false);
        Assert.Equal(FocusMove.None, p.Step(At(5), false, false, false));
        Assert.Equal(FocusMove.None, p.Step(At(60), false, false, false));
        p.Step(At(100), true, false, false);
        Assert.Equal(FocusMove.On, p.Step(At(110), true, false, false));
        Assert.Equal(FocusMove.None, p.Step(At(200), false, true, false));   // muted: the app lets go of the microphone
        Assert.Equal(FocusMove.None, p.Step(At(220), true, true, false));
        Assert.Equal(FocusMove.None, p.Step(At(400), true, true, false));
        Assert.True(p.Ours);
    }

    [Fact]
    public void Focus_that_was_on_already_stays_on_afterwards()
    {
        var p = new AutoFocusPolicy();
        p.Step(At(0), true, true, false);
        Assert.Equal(FocusMove.None, p.Step(At(10), true, true, false));
        p.Step(At(100), false, true, false);
        Assert.Equal(FocusMove.None, p.Step(At(200), false, true, false));
    }

    [Fact]
    public void Turned_off_by_hand_during_the_call_it_stays_off_until_the_next_one()
    {
        var p = new AutoFocusPolicy();
        p.Step(At(0), true, false, false);
        Assert.Equal(FocusMove.On, p.Step(At(10), true, false, false));
        Assert.Equal(FocusMove.None, p.Step(At(12), true, false, false));    // Windows has not caught up yet
        Assert.True(p.Ours);
        Assert.Equal(FocusMove.None, p.Step(At(60), true, false, false));
        Assert.False(p.Ours);
        Assert.Equal(FocusMove.None, p.Step(At(300), true, false, false));
        p.Step(At(400), false, false, false);
        Assert.Equal(FocusMove.None, p.Step(At(430), false, false, false));
        p.Step(At(500), true, false, false);
        Assert.Equal(FocusMove.On, p.Step(At(510), true, false, false));
    }

    [Fact]
    public void A_mode_chosen_during_the_call_is_left_alone()
    {
        var p = new AutoFocusPolicy();
        p.Step(At(0), true, false, false);
        p.Step(At(10), true, false, false);
        Assert.Equal(FocusMove.None, p.Step(At(12), true, true, true));
        Assert.False(p.Ours);
        p.Step(At(100), false, true, true);
        Assert.Equal(FocusMove.None, p.Step(At(200), false, true, true));
    }

    [Fact]
    public void After_a_restart_it_still_goes_off()
    {
        var p = new AutoFocusPolicy(ours: true);
        Assert.Equal(FocusMove.None, p.Step(At(3), false, true, false));
        Assert.NotNull(p.Next(At(3)));
        Assert.Equal(FocusMove.Off, p.Step(At(33), false, true, false));
    }
}
