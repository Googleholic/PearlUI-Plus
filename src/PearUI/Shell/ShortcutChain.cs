using System.Diagnostics;
using System.IO;
using PearUI.Core;
using PearUI.Native;

namespace PearUI.Shell;

/// <summary>
/// Shortcuts that do several things ("Then"). The steps run on the UI thread, one after the other, without ever holding it up; a step that
/// opens a program waits for its window when a later one places it. Everything here has a time limit, so a chain always ends.
/// </summary>
internal static class ShortcutChain
{
    private const int WindowWait = 15_000, UnsureWait = 3_000, StepWait = 40_000, CommandWait = 10_000, DriveWait = 15_000;   // ms

    private static readonly StepRunner Runner = new();

    public static async void Run(ShortcutBinding b)
    {
        try
        {
            if (Runner.Busy) return;   // pressed again while it runs
            var steps = ShortcutRules.StepsOf(b);
            if (!steps.Any(s => s.Action is "copytext" or "screenshot"))   // the popup would be in the picture
                ShortcutToast.Show(b.Keys, Loc.F("{0}, then {1} more", ShortcutActions.Describe(steps[0].Action, steps[0].Arg), steps.Count - 1));

            var ended = await RunSteps(steps);
            if (ended is { FailedAt: >= 0 } bad)
                ShortcutToast.Show(b.Keys, Loc.F("Stopped at step {0}, {1}: {2}", bad.FailedAt + 1, ShortcutActions.Describe(steps[bad.FailedAt].Action, steps[bad.FailedAt].Arg), bad.Why), longer: true);
        }
        catch (Exception quiet) { ErrorLog.Note(quiet); }
    }

    private static TaskCompletionSource _over = new();

    /// <summary>Done when the chain that runs now is over.</summary>
    public static Task Idle => Runner.Busy ? _over.Task : Task.CompletedTask;

    /// <summary>Runs the steps without a word on screen. Which step failed and why, or -1; null when another chain is running: nothing was done.</summary>
    public static async Task<(int FailedAt, string Why)?> RunSteps(IReadOnlyList<ShortcutStep> steps)
    {
        if (Runner.Busy) return null;
        var over = _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return await Runner.Run(steps, i => Step(steps, i).WaitAsync(TimeSpan.FromMilliseconds(StepWait))); }
        finally { over.TrySetResult(); }
    }

    /// <summary>Does one step. Gives the reason when it failed, otherwise null.</summary>
    private static async Task<string> Step(IReadOnlyList<ShortcutStep> steps, int index)
    {
        var step = steps[index];
        var action = ShortcutActions.Find(step.Action);
        if (action == null) return Loc.T("Unknown action");
        if (ShortcutRules.ActsOnWindow(action.Id) && WindowActions.Target() == IntPtr.Zero) return WindowActions.NoWindow.Message;

        // Listening starts before it opens: a quick program is there before the step is over.
        using var window = ShortcutRules.NeedsItsWindow(steps, index) ? new WindowWatch(action.Id, step.Arg) : null;
        Task<bool> arrived = null;
        if (action.Do == null) action.Run(step.Arg ?? "");
        else
        {
            var doing = action.Do(step.Arg ?? "");
            // A command that is a program with a window goes on for as long as that is open.
            if (window == null || action.Id != "run" || await Task.WhenAny(doing, arrived = window.Arrived()) == doing)
            {
                var result = await doing;
                if (!result.Ok) return result.Message;
                if (action.SaysResult && result.Message != null) ShortcutToast.Show(null, result.Message);
            }
        }
        if (window != null && !await (arrived ?? window.Arrived())) return Loc.T("Its window didn't open in time");
        if (index < steps.Count - 1) await Task.Delay(ShortcutRules.PauseAfter(action.Id));
        return null;
    }

    // ---------- opening, with an answer ----------

    /// <summary>Like Launch.Open, which shows a message box when it fails: a chain has to know.</summary>
    public static async Task<ActionResult> Open(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return ActionResult.Failed(Loc.T("Nothing to open"));
        if (Path.IsPathFullyQualified(target))
        {
            var there = Task.Run(() => File.Exists(target) || Directory.Exists(target));   // a sleeping drive takes its time
            if (await Task.WhenAny(there, Task.Delay(DriveWait)) != there) return ActionResult.Failed(Loc.F("{0} isn't answering", Path.GetPathRoot(target)?.TrimEnd('\\')));
            if (!there.Result) return ActionResult.Failed(Loc.T("It isn't there any more"));
        }
        else if (!target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            try { using var p = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return ActionResult.Done(); }
            catch (Exception ex) { return ActionResult.Failed(ex.Message); }
        }
        Launch.Open(target);
        return ActionResult.Done();
    }

    public static async Task<ActionResult> Raise(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) return ActionResult.Failed(Loc.T("Nothing to open"));
        return ShortcutActions.Raise(app) ? ActionResult.Done() : await Open(app);
    }

    /// <summary>Waits for the command, so that the next step can count on it, but not for one that goes on running.</summary>
    public static async Task<ActionResult> RunCommand(string command)
    {
        using var p = ShortcutActions.RunCommand(command);
        if (p == null) return ActionResult.Failed(Loc.T("Nothing to open"));
        using var enough = new CancellationTokenSource(CommandWait);
        try { await p.WaitForExitAsync(enough.Token); }
        catch (OperationCanceledException) { return ActionResult.Done(); }
        return p.ExitCode == 0 ? ActionResult.Done() : ActionResult.Failed(Loc.F("The command ended with error {0}", p.ExitCode));
    }

    /// <summary>
    /// Waits for the window a step brings up. Told by the window tracker, not by asking again and again. A window that opened behind the
    /// others (Windows doesn't always let a new program come forward) is brought to the front.
    /// </summary>
    private sealed class WindowWatch : IDisposable
    {
        private static WindowTracker Tracker => WindowTracker.Instance;

        private readonly string _action, _app;     // the program it has to be, or null when that can't be known (a document, a web address)
        private readonly IntPtr _before = Tracker.ForegroundWindow;
        private readonly HashSet<IntPtr> _had = Tracker.Apps.SelectMany(a => a.Windows).Select(w => w.Hwnd).ToHashSet();
        private readonly bool _web;                // a web address while a browser is in front: it may only get a new tab
        private long _start;
        private bool _pushed;
        private TaskCompletionSource _news = New();
        private bool _title;                       // the title of the window in front changed

        private static readonly HashSet<string> Browsers = new() { "brave.exe", "chrome.exe", "msedge.exe", "firefox.exe", "vivaldi.exe", "opera.exe", "arc.exe", "zen.exe" };

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WindowWatch(string action, string arg)
        {
            _action = action;
            arg = arg?.Trim().Trim('"') ?? "";
            _app = action switch
            {
                "raise" => arg,
                "explorer" => "explorer.exe",
                "taskmanager" => "taskmgr.exe",
                "open" when arg.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) => Path.GetFileName(arg),
                _ => null,
            };
            _web = action == "open" && arg.StartsWith("http", StringComparison.OrdinalIgnoreCase) && Browsers.Contains(ShortcutRules.AppKey(Tracker.ForegroundApp?.ExePath));
            Tracker.ForegroundChanged += OnFront;
            Tracker.ForegroundTitleChanged += OnFront;
            Tracker.AppsChanged += OnNews;
        }

        public void Dispose()
        {
            Tracker.ForegroundChanged -= OnFront;
            Tracker.ForegroundTitleChanged -= OnFront;
            Tracker.AppsChanged -= OnNews;
        }

        private void OnNews() => _news.TrySetResult();

        private void OnFront()
        {
            if (Tracker.ForegroundWindow == _before) _title = true;
            OnNews();
        }

        /// <summary>True once its window is in front and has stayed there for a moment (not a splash screen).</summary>
        public async Task<bool> Arrived()
        {
            bool unsure = _action == "run";   // most commands open nothing: then what is in front is meant
            int limit = unsure ? UnsureWait : WindowWait;
            _start = Environment.TickCount64;
            while (Environment.TickCount64 - _start < limit)
            {
                _news = New();
                IntPtr h = Found();
                if (h != IntPtr.Zero)
                {
                    await Task.Delay(300);
                    if (Found() == h && WindowActions.Target() == h) return true;
                    Win32.GetWindowThreadProcessId(h, out uint pid);
                    if (pid == (uint)Environment.ProcessId) return true;   // it opened in Finder: the next step says that it can't place that
                    Push(h);
                }
                else if (Behind() is var hidden && hidden != IntPtr.Zero)
                {
                    await Task.Delay(500);   // it may still come forward by itself
                    if (Found() == IntPtr.Zero) Push(hidden);
                }
                await Task.WhenAny(_news.Task, Task.Delay(500));
            }
            return unsure && WindowActions.Target() != IntPtr.Zero;
        }

        /// <summary>Once: the user may have gone on with something else.</summary>
        private void Push(IntPtr h)
        {
            if (_pushed || !Win32.IsWindow(h)) return;
            _pushed = true;
            Win32.ActivateWindow(h);
        }

        private IntPtr Found()
        {
            IntPtr h = Tracker.ForegroundWindow;
            if (h == IntPtr.Zero || !Tracker.IsStageWindow(h)) return IntPtr.Zero;
            bool right = _app == null || Tracker.ForegroundApp is { } a && ShortcutActions.IsApp(a, _app);
            // A new window counts under another name too: many programs are started by a small one that isn't them.
            if (h != _before) return right || !_had.Contains(h) ? h : IntPtr.Zero;
            // It was in front already. Switching to it changes nothing; opening it again can, so that gets a moment. A web page can be a new tab.
            bool waited = Environment.TickCount64 - _start > 2000;
            return _action is "raise" or "explorer" ? (right ? h : IntPtr.Zero) : _app != null ? (right && waited ? h : IntPtr.Zero) : _web && _title ? h : IntPtr.Zero;
        }

        private IntPtr Behind() => Tracker.Apps.Where(a => _app == null || ShortcutActions.IsApp(a, _app)).SelectMany(a => a.Windows)
            .Where(w => !_had.Contains(w.Hwnd) && !w.Minimized && Tracker.IsStageWindow(w.Hwnd)).Select(w => w.Hwnd).FirstOrDefault();
    }
}
