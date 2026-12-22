using System.Text.Json;
using PearUI.Shell;
using Xunit;

namespace PearUI.Tests;

public class ShortcutRulesTests
{
    private static ShortcutBinding B(string action, string app = null, params string[] then) =>
        new() { Keys = "Win+J", Action = action, App = app, Steps = then.Length == 0 ? null : then.Select(a => new ShortcutStep { Action = a }).ToList() };

    private static List<ShortcutStep> Steps(params string[] actions) => actions.Select(a => new ShortcutStep { Action = a }).ToList();

    // ---------- settings.json ----------

    [Fact]
    public void An_old_file_loads_and_is_written_back_the_same()
    {
        const string old = """{"Keys":"F9","Action":"search","Arg":"","Enabled":true}""";
        var b = JsonSerializer.Deserialize<ShortcutBinding>(old);
        Assert.Null(b.App);
        Assert.False(ShortcutRules.IsChain(b));
        Assert.Equal(old, JsonSerializer.Serialize(b));
    }

    [Fact]
    public void App_and_steps_are_kept()
    {
        var b = JsonSerializer.Deserialize<ShortcutBinding>(JsonSerializer.Serialize(B("open", "brave.exe", "win-third-1", "lock")));
        Assert.Equal("brave.exe", b.App);
        Assert.Equal(new[] { "open", "win-third-1", "lock" }, ShortcutRules.StepsOf(b).Select(s => s.Action));
    }

    [Fact]
    public void Steps_written_by_hand_can_be_empty_or_too_many()
    {
        var b = JsonSerializer.Deserialize<ShortcutBinding>("""{"Keys":"Win+S","Action":"search","Steps":[null,{"Action":null},{}]}""");
        Assert.False(ShortcutRules.IsChain(b));
        Assert.Equal(ShortcutRules.MostSteps, ShortcutRules.StepsOf(B("lock", null, Enumerable.Repeat("lock", 50).ToArray())).Count);
    }

    // ---------- keys and the app in front ----------

    [Theory]
    [InlineData(@"C:\Program Files\Brave\Brave.exe", "brave.exe")]
    [InlineData("\"Resolve.exe\"", "resolve.exe")]
    [InlineData(" outlook ", "outlook.exe")]
    [InlineData("paint.net", "paint.net.exe")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void The_app_is_its_file_name(string given, string key) => Assert.Equal(key, ShortcutRules.AppKey(given));

    [Fact]
    public void The_app_in_front_comes_first_and_the_others_get_the_one_for_everywhere()
    {
        var t = new ShortcutTable();
        ShortcutBinding all = B("search"), brave = B("lock", "Brave.exe"), resolve = B("sleep", "resolve");
        foreach (var b in new[] { brave, all, resolve }) t.Add(KeyMods.Win, 'J', b);

        Assert.True(t.TryGet(KeyMods.Win, 'J', "brave.exe", out var got)); Assert.Same(brave, got);
        Assert.True(t.TryGet(KeyMods.Win, 'J', "resolve.exe", out got)); Assert.Same(resolve, got);
        Assert.True(t.TryGet(KeyMods.Win, 'J', "notepad.exe", out got)); Assert.Same(all, got);
        Assert.True(t.TryGet(KeyMods.Win, 'J', null, out got)); Assert.Same(all, got);
        Assert.False(t.TryGet(KeyMods.Win | KeyMods.Shift, 'J', "brave.exe", out _));
    }

    [Fact]
    public void Keys_for_one_app_are_left_alone_everywhere_else()
    {
        var t = new ShortcutTable();
        t.Add(KeyMods.Ctrl, 'K', B("lock", "brave.exe"));
        Assert.True(t.HasKey('K'));
        Assert.False(t.TryGet(KeyMods.Ctrl, 'K', "resolve.exe", out _));
        Assert.False(t.TryGet(KeyMods.Ctrl, 'K', null, out _));
    }

    [Fact]
    public void Our_own_keys_give_way_to_the_users_but_not_to_one_for_a_single_app()
    {
        var t = new ShortcutTable();
        ShortcutBinding mine = B("search"), own = B("desktop-1"), brave = B("lock", "brave.exe");
        t.Add(KeyMods.Win, '1', mine); t.AddOwn(KeyMods.Win, '1', own);
        t.Add(KeyMods.Win, '2', brave); t.AddOwn(KeyMods.Win, '2', own);
        Assert.True(t.TryGet(KeyMods.Win, '1', null, out var got)); Assert.Same(mine, got);
        Assert.True(t.TryGet(KeyMods.Win, '2', "brave.exe", out got)); Assert.Same(brave, got);
        Assert.True(t.TryGet(KeyMods.Win, '2', "resolve.exe", out got)); Assert.Same(own, got);
    }

    [Fact]
    public void The_same_keys_clash_only_in_the_same_place()
    {
        Assert.True(ShortcutRules.SamePlace(null, ""));
        Assert.True(ShortcutRules.SamePlace("Brave", @"C:\x\brave.exe"));
        Assert.False(ShortcutRules.SamePlace("brave.exe", "resolve.exe"));
        Assert.False(ShortcutRules.SamePlace("brave.exe", null));
    }

    [Theory]
    [InlineData(KeyMods.Shift, 'A', true)]
    [InlineData(KeyMods.Shift, '1', true)]
    [InlineData(KeyMods.Shift, 0xBF, true)]          // ?
    [InlineData(KeyMods.Shift, 0x20, true)]
    [InlineData(KeyMods.Shift, 0x70, false)]         // F1
    [InlineData(KeyMods.Shift, 0x2D, false)]         // Insert
    [InlineData(KeyMods.Shift, 0x25, false)]         // Left
    [InlineData(KeyMods.Shift | KeyMods.Ctrl, 'A', false)]
    [InlineData(KeyMods.Shift | KeyMods.Win, 'A', false)]
    [InlineData(KeyMods.Alt, 'A', false)]
    public void Shift_with_a_letter_is_typing(KeyMods mods, int vk, bool typing) => Assert.Equal(typing, ShortcutRules.IsTyping(mods, vk));

    // ---------- chains ----------

    [Fact]
    public void Waits_for_a_window_only_when_it_is_placed_before_the_next_one_opens()
    {
        var s = Steps("open", "win-third-1", "open", "darkmode", "win-third-3", "raise", "raise", "win-middle", "open", "lock");
        Assert.Equal(new[] { 0, 2, 6 }, Enumerable.Range(0, s.Count).Where(i => ShortcutRules.NeedsItsWindow(s, i)));
    }

    [Fact]
    public async Task Steps_run_in_order_and_stop_at_the_first_that_fails()
    {
        var ran = new List<int>();
        var ended = await new StepRunner().Run(Steps("a", "b", "c", "d"), async i =>
        {
            await Task.Yield();
            ran.Add(i);
            return i == 2 ? "no" : null;
        });
        Assert.Equal(new[] { 0, 1, 2 }, ran);
        Assert.Equal((2, "no"), ended);
    }

    [Fact]
    public async Task A_step_that_throws_has_failed_and_the_next_chain_can_run()
    {
        var runner = new StepRunner();
        Assert.Equal((0, "broken"), await runner.Run(Steps("a", "b"), _ => throw new InvalidOperationException("broken")));
        Assert.False(runner.Busy);
        Assert.Equal((-1, null), await runner.Run(Steps("a", "b"), _ => Task.FromResult<string>(null)));
    }

    [Fact]
    public async Task Pressed_again_while_it_runs_does_nothing()
    {
        var runner = new StepRunner();
        var gate = new TaskCompletionSource<string>();
        int ran = 0;
        var first = runner.Run(Steps("a"), _ => { ran++; return gate.Task; });
        Assert.Null(await runner.Run(Steps("a"), _ => { ran++; return gate.Task; }));
        gate.SetResult(null);
        await first;
        Assert.Equal(1, ran);
    }
}
