using PearUI.MenuBar.ClaudeUsage;
using Xunit;

namespace PearUI.Tests;

public class SessionBurstTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
    private static ClaudeSession S(int pid, SessionState state = SessionState.Idle) => new(pid, "Session " + pid, "", state, T0, 0);

    [Fact]
    public void TellsTheFirstAtOnceAndTheRestTogether()
    {
        var burst = new SessionBurst();
        Assert.Null(burst.Wait(T0));
        burst.Add(new[] { S(1) });
        Assert.Equal(TimeSpan.Zero, burst.Wait(T0));
        Assert.Single(burst.Take(T0, _ => true));
        burst.Add(new[] { S(2) });
        burst.Add(new[] { S(3) });
        burst.Add(new[] { S(2) });
        Assert.Equal(TimeSpan.FromSeconds(90), burst.Wait(T0.AddSeconds(30)));
        Assert.Equal(TimeSpan.Zero, burst.Wait(T0 + SessionBurst.RestDone));
        Assert.Equal(2, burst.Take(T0 + SessionBurst.RestDone, _ => true).Count);
        Assert.Null(burst.Wait(T0.AddHours(1)));
    }

    [Fact]
    public void AQuestionWaitsLess()
    {
        var burst = new SessionBurst();
        burst.Add(new[] { S(1) });
        burst.Take(T0, _ => true);
        burst.Add(new[] { S(2), S(3, SessionState.Waiting) });
        Assert.Equal(TimeSpan.FromSeconds(15), burst.Wait(T0.AddSeconds(5)));
        Assert.Equal(3, burst.Take(T0.AddSeconds(20), _ => true)[0].Pid);
    }

    [Fact]
    public void WhatYouHaveSeenIsNotTold()
    {
        var burst = new SessionBurst();
        burst.Add(new[] { S(1) });
        Assert.Empty(burst.Take(T0, _ => false));
        burst.Add(new[] { S(2) });
        Assert.Equal(TimeSpan.Zero, burst.Wait(T0));   // nothing was told, so nothing to rest from
    }
}
