using System.IO;
using System.Text;
using PearUI.MenuBar.ClaudeUsage;
using Xunit;

namespace PearUI.Tests;

public class ClaudeSessionsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static string Json(int pid = 42, string status = "busy", string name = "Fix the bar", string extra = "") =>
        $$"""{"pid":{{pid}},"sessionId":"x","cwd":"F:\\Dev\\PearUI","procStart":"134423825308507676","name":"{{name}}","status":"{{status}}","statusUpdatedAt":{{T0.ToUnixTimeMilliseconds()}}{{extra}}}""";
    private static ClaudeSession Parse(string json, int pid = 42) => ClaudeSession.Parse(Encoding.UTF8.GetBytes(json), pid);

    // ---------- the files
    [Theory]
    [InlineData("busy", SessionState.Working)]
    [InlineData("waiting", SessionState.Waiting)]
    [InlineData("idle", SessionState.Idle)]
    public void A_session_file_is_read(string status, SessionState state) =>
        Assert.Equal(new ClaudeSession(42, "Fix the bar", @"F:\Dev\PearUI", state, T0, 134423825308507676), Parse(Json(status: status, extra: ",\"new\":[1]")));

    [Theory]
    [InlineData("")]
    [InlineData("{\"pid\":42,\"sta")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"pid\":42,\"status\":\"busy\"}")]
    [InlineData("{\"pid\":42,\"status\":3,\"statusUpdatedAt\":1797921309204}")]
    [InlineData("{\"pid\":42,\"status\":\"busy\",\"statusUpdatedAt\":\"yesterday\"}")]
    [InlineData("{\"pid\":42,\"status\":\"busy\",\"statusUpdatedAt\":9223372036854775807}")]
    [InlineData("{\"pid\":\"42\",\"status\":\"busy\",\"statusUpdatedAt\":1797921309204}")]
    public void Anything_unexpected_is_no_session(string json) => Assert.Null(Parse(json));

    [Fact]
    public void An_unknown_state_or_another_process_is_no_session()
    {
        Assert.Null(Parse(Json(status: "dreaming")));
        Assert.Null(Parse(Json(pid: 43)));
    }

    [Fact]
    public void Names_are_one_short_line_and_fall_back_to_the_folder()
    {
        Assert.Equal("a b", Parse(Json(name: " a\\n  b ")).Name);
        Assert.Equal(81, Parse(Json(name: new string('x', 200))).Name.Length);
        Assert.Equal("PearUI", Parse(Json(name: "")).Name);
        Assert.Equal("Claude", Parse("{\"pid\":42,\"status\":\"idle\",\"statusUpdatedAt\":1797921309204}").Name);
    }

    [Theory]
    [InlineData(@"F:\Dev\PearUI", "PearUI")]
    [InlineData(@"F:\Dev\PearUI\.claude\worktrees\agent-1", "PearUI")]
    [InlineData(@"C:\Users\someone\.claude", ".claude")]
    [InlineData("/home/someone/site/", "site")]
    [InlineData("", "")]
    public void The_folder_is_named_after_the_project(string folder, string place) =>
        Assert.Equal(place, new ClaudeSession(1, "n", folder, SessionState.Idle, T0, 0).Place);

    [Fact]
    public void Only_session_files_of_running_processes_count()
    {
        string folder = Directory.CreateTempSubdirectory("claude-sessions-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "42.json"), Json());
            File.WriteAllText(Path.Combine(folder, "43.json"), Json(pid: 43));
            File.WriteAllText(Path.Combine(folder, "44.json"), "{\"pid\":4");
            File.WriteAllText(Path.Combine(folder, "45.key"), Json(pid: 45));
            File.WriteAllText(Path.Combine(folder, "notes.json"), Json());
            var found = ClaudeSession.ReadAll(folder, s => s.Pid != 43, out var unread);
            Assert.Equal(42, Assert.Single(found).Pid);
            Assert.Equal(new[] { 44 }, unread);
            Assert.Empty(ClaudeSession.ReadAll(Path.Combine(folder, "gone"), _ => true, out _));
        }
        finally { TestFolder.Delete(folder); }
    }

    // ---------- from one look to the next
    private readonly SessionTracker _tracker = new();
    private static ClaudeSession S(SessionState state, double minute, int pid = 1, long started = 5) => new(pid, "s" + pid, "", state, T0.AddMinutes(minute), started);
    private int[] Look(double minute, params ClaudeSession[] now) => _tracker.Look(now, T0.AddMinutes(minute), out _).Select(s => s.Pid).ToArray();

    [Fact]
    public void Stopping_wants_you_once_until_it_works_again()
    {
        Assert.Empty(Look(1, S(SessionState.Working, 0)));
        Assert.False(_tracker.AnyNeedsYou);
        Assert.Equal(new[] { 1 }, Look(6, S(SessionState.Idle, 5)));
        Assert.True(_tracker.NeedsYou(1));
        Assert.Empty(Look(7, S(SessionState.Idle, 5)));
        Assert.True(_tracker.NeedsYou(1));
        Assert.Empty(Look(9, S(SessionState.Working, 8)));
        Assert.False(_tracker.NeedsYou(1));
    }

    [Fact]
    public void Seen_is_seen_until_the_next_time()
    {
        Look(1, S(SessionState.Working, 0));
        Look(6, S(SessionState.Idle, 5));
        _tracker.Seen(1);
        _tracker.Seen(99);
        Assert.Empty(Look(7, S(SessionState.Idle, 5)));
        Assert.False(_tracker.AnyNeedsYou);
        Assert.Equal(new[] { 1 }, Look(8, S(SessionState.Waiting, 7.5)));
        Assert.True(_tracker.AnyNeedsYou);
        Assert.Empty(Look(9, S(SessionState.Idle, 8.5)));   // answered or dismissed
        Assert.False(_tracker.AnyNeedsYou);
    }

    [Fact]
    public void The_first_look_tells_nothing_but_shows_who_waits()
    {
        Assert.Empty(Look(1, S(SessionState.Waiting, 0), S(SessionState.Idle, 0, pid: 2)));
        Assert.True(_tracker.NeedsYou(1));
        Assert.False(_tracker.NeedsYou(2));
    }

    [Fact]
    public void A_short_pause_between_steps_is_still_working()
    {
        Look(1, S(SessionState.Working, 0));
        var idle = S(SessionState.Idle, 5);
        Assert.Empty(_tracker.Look(new[] { idle }, idle.Since.AddSeconds(1), out bool again));
        Assert.True(again);
        Assert.Equal(1, _tracker.Working);
        Assert.Single(_tracker.Look(new[] { idle }, idle.Since.AddSeconds(4), out again));
        Assert.False(again);
        Assert.Equal(0, _tracker.Working);
    }

    [Fact]
    public void Sessions_that_end_are_dropped_and_a_reused_number_is_a_new_one()
    {
        Look(1, S(SessionState.Working, 0), S(SessionState.Working, 0, pid: 2));
        Assert.Empty(Look(6, S(SessionState.Idle, 5, started: 9)));
        Assert.Equal(1, Assert.Single(_tracker.Sessions).Pid);
        Assert.False(_tracker.AnyNeedsYou);
    }

    [Fact]
    public void Those_that_want_you_come_first_then_the_ones_at_work()
    {
        Look(1, S(SessionState.Idle, 0, 1), S(SessionState.Working, 0, 2), S(SessionState.Working, 0, 3), S(SessionState.Working, 0.5, 4));
        Look(9, S(SessionState.Idle, 0, 1), S(SessionState.Working, 0, 2), S(SessionState.Idle, 5, 3), S(SessionState.Working, 0.5, 4));
        Assert.Equal(new[] { 3, 4, 2, 1 }, _tracker.Sessions.Select(s => s.Pid));
    }

    // ---------- the window: 10 (the session) was started by 20, that by 30, that by 40 (Explorer)
    private static IntPtr Find(params (uint Pid, int Window)[] windows) => Find(p => p, windows);
    private static IntPtr Find(Func<uint, long> age, params (uint Pid, int Window)[] windows) =>
        SessionWindow.Find(10, p => p < 40 ? p + 10 : 0, p => 100 - age(p), p => p == 40, windows.ToLookup(w => w.Pid, w => (IntPtr)w.Window));

    [Fact]
    public void The_nearest_window_above_the_session_is_its_own()
    {
        Assert.Equal((IntPtr)7, Find((30, 7), (50, 8)));
        Assert.Equal((IntPtr)6, Find((20, 6), (30, 7)));
    }

    [Fact]
    public void Without_a_clear_answer_there_is_no_window()
    {
        Assert.Equal(IntPtr.Zero, Find((30, 7), (30, 8)));                      // either could be it
        Assert.Equal(IntPtr.Zero, Find((40, 7)));                               // Explorer's
        Assert.Equal(IntPtr.Zero, Find(p => p == 30 ? 1 : p, (30, 7)));         // younger than what it is said to have started
        Assert.Equal(IntPtr.Zero, Find(p => p == 20 ? 100 : p, (30, 7)));       // the one in between is gone
        Assert.Equal(IntPtr.Zero, Find());
    }
}
