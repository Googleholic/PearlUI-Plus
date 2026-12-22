using System.IO;
using System.Windows;
using PearUI.Actions;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Launcher;

/// <summary>The results that do something: file actions, the user's own actions and their quick keys, timers, units, emoji, windows, quitting apps.</summary>
internal static class SearchActions
{
    /// <summary>Asked inside the search window before the result runs.</summary>
    public sealed record Question(string Text, string Detail, string Button);

    /// <summary>At most this many file, window and user actions, so that they never push the apps out of sight.</summary>
    private const int Most = 5;

    private static bool _warm;

    /// <summary>The first look at all this takes a tenth of a second (compiling, looking for ffmpeg): that happens while search opens, not under the first letter typed.</summary>
    public static void Warm()
    {
        if (_warm) return;
        _warm = true;
        Task.Run(() =>
        {
            try { Units.Convert("1 km to m"); ActionQuery.Duration("1 min", out _, out _); foreach (var k in FileActions.All) { ActionQuery.Match(k.Words, "convert to", k.TakesValue, out _); _ = k.Offered; } _ = WindowActionList.Value; }
            catch { }
        });
    }

    /// <summary>Adds them to the results that were there already, which stay in their order and are all kept.</summary>
    public static void AddTo(List<SearchResult> results, string query, FrontSelection front)
    {
        front ??= FrontSelection.None;
        var direct = new List<SearchResult>();
        Conversion(direct, query);
        SearchAnswers.AddTo(direct, query);
        SearchBookmarks.AddTo(direct, query);
        Emoji(direct, query);
        Timer(direct, query);
        Quit(direct, query);
        SearchClaude.AddTo(direct, query, front);

        var offered = new List<SearchResult>();
        NewThings(offered, query, front);
        Files(offered, query, front);
        Windows(offered, query, front);
        Own(offered, query, front);

        ActionQuery.Merge(results, direct.Concat(offered.OrderByDescending(r => r.Score).Take(Most)), r => r.Score);
    }

    /// <summary>A row that says what to type next, and starts it.</summary>
    private static SearchResult Hint(string glyph, string title, string subtitle, string fill, double score) =>
        new() { Title = title, Subtitle = subtitle, Category = Loc.T("Action"), Glyph = glyph, Score = score, Fill = fill };

    /// <summary>Another program can hold the clipboard; then nothing is copied.</summary>
    internal static void Copy(string text) { try { Clipboard.SetText(text); } catch { } }

    // ---------- answers ----------
    private static void Conversion(List<SearchResult> to, string query)
    {
        if (!char.IsDigit(query[0]) && query[0] is not ('-' or '.') || Units.Convert(query) is not { } c) return;
        to.Add(new SearchResult { Title = "= " + c.Answer, Subtitle = c.Question + "   " + Loc.T("(Enter to copy)"), Category = Loc.T("Conversion"), Glyph = "\uE8EF", Score = 200, Execute = () => Copy(c.Answer[..c.Answer.IndexOf(' ')]) });
    }

    private static void Emoji(List<SearchResult> to, string query)
    {
        string what = null;
        bool emojiOnly = true;
        if (query.Length > 2 && query[0] == ':' && char.IsLetter(query[1])) what = query.Trim(':');
        else if ((ActionQuery.After(query, "emoji") ?? ActionQuery.After(query, "emojis")) is { } e) what = e;
        else if ((ActionQuery.After(query, "symbol") ?? ActionQuery.After(query, "symbols")) is { } s) { what = s; emojiOnly = false; }
        if (what == null) return;
        if (what.Length == 0)
        {
            to.Add(emojiOnly ? Hint("\uE76E", Loc.T("Find an Emoji"), Loc.T("Type its name, such as “emoji heart”"), "emoji ", 95)
                             : Hint("\uE8C1", Loc.T("Find a Symbol"), Loc.T("Type its name, such as “symbol arrow”"), "symbol ", 95));
            return;
        }
        double score = 160;
        foreach (var f in Symbols.Find(what, emojiOnly, 8))
        {
            var picture = f.Emoji ? ColorEmoji.Get(f.Text) : null;
            to.Add(new SearchResult { Title = f.Name, Subtitle = Loc.T("Enter to copy"), Category = Loc.T(f.Emoji ? "Emoji" : "Symbol"), Icon = picture, Glyph = picture == null ? f.Text : null, PlainGlyph = true, Score = score -= 0.1, Execute = () => Copy(f.Text) });
        }
    }

    // ---------- timer ----------
    private static void Timer(List<SearchResult> to, string query)
    {
        string rest = ActionQuery.After(query, "timer") ?? ActionQuery.After(query, "set timer");
        if (rest == null && (query.Length < 3 || !"timer".StartsWith(query, StringComparison.OrdinalIgnoreCase))) return;
        if (rest == null || !ActionQuery.Duration(rest, out var time, out string label))
        {
            to.Add(Hint("\uE916", Loc.T("Start a Timer"), Loc.T("Type how long, such as “timer 10 min”"), "timer ", rest == null ? 70 : 95));
            return;
        }
        to.Add(new SearchResult
        {
            Title = Loc.F("Start a {0} timer", ActionQuery.Describe(time)), Subtitle = label, Category = Loc.T("Timer"), Glyph = "\uE916", Score = 150,
            Execute = () => Timers.Start(time, label),
        });
    }

    // ---------- apps ----------
    private static readonly (string Word, bool Force)[] QuitWords = { ("quit", false), ("close", false), ("force quit", true), ("kill", true) };

    private static void Quit(List<SearchResult> to, string query)
    {
        foreach (var (word, force) in QuitWords)
        {
            if (ActionQuery.After(query, word) is not { Length: > 0 } name) continue;
            foreach (var (run, score) in WindowTracker.Instance.Apps.Select(a => (a, SearchProviders.Score(a.Name, name))).Where(a => a.Item2 >= 60).OrderByDescending(a => a.Item2).Take(3))
            {
                // PearUI's own windows are not an app to quit.
                if (run.Windows.Count == 0 || run.Windows.Any(w => w.Pid == (uint)Environment.ProcessId)) continue;
                // The desktop is File Explorer too: ending that would take it along.
                bool hard = force && !string.Equals(Path.GetFileName(run.ExePath), "explorer.exe", StringComparison.OrdinalIgnoreCase);
                to.Add(new SearchResult
                {
                    Title = Loc.F(hard ? "Force Quit {0}" : "Quit {0}", run.Name), Category = Loc.T("Running"), IconSource = run.IconSource, Score = score + 30,
                    Subtitle = run.Windows.Count == 1 ? run.Windows[0].Title : Loc.F("{0} windows", run.Windows.Count),
                    Confirm = new(Loc.F(hard ? "Force {0} to quit?" : "Quit {0}?", run.Name), hard ? Loc.T("Anything you haven't saved will be lost.") : null, Loc.T(hard ? "Force Quit" : "Quit")),
                    Execute = () => { if (hard) WindowTracker.ForceQuitApp(run); else WindowTracker.QuitApp(run); },
                });
            }
            return;
        }
    }

    // ---------- new folder, new note ----------
    private static void NewThings(List<SearchResult> to, string query, FrontSelection front)
    {
        if (query.Length < 3) return;
        foreach (bool folder in new[] { true, false })
        {
            string typed = ActionQuery.After(query, folder ? "new folder" : "new note");
            double score = typed != null ? 140 : SearchProviders.Score(folder ? "New Folder" : "New Note", query) - 25;
            if (score < 50) continue;
            string name = FreeName.Clean(typed);
            to.Add(new SearchResult
            {
                Title = name == null ? Loc.T(folder ? "New Folder" : "New Note") : Loc.F(folder ? "New Folder “{0}”" : "New Note “{0}”", name),
                Subtitle = Loc.F("In {0}", front.Folder == null ? Loc.T("Desktop") : Path.GetFileName(front.Folder.TrimEnd('\\')) is { Length: > 0 } n ? n : front.Folder),
                Category = Loc.T("Action"), Glyph = folder ? "\uE8F4" : "\uE70B", Score = score,
                Execute = () => Make(folder, name, front.Folder),
            });
        }
    }

    private static void Make(bool folder, string name, string where)
    {
        where ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string title = Loc.T(folder ? "New Folder" : "New Note");
        // On another thread: the folder in front can be on a network drive.
        Task.Run(() =>
        {
            try
            {
                string path = FreeName.In(where, name ?? (folder ? "untitled folder" : "Note"), folder ? "" : ".txt");
                if (folder) Directory.CreateDirectory(path); else new FileStream(path, FileMode.CreateNew).Dispose();
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (folder) ShortcutToast.Show(null, Loc.F("Made “{0}”", Path.GetFileName(path))); else Launch.Open(path);
                });
            }
            catch (Exception ex) { Outcome.Failed(null, title, "\uE8F4", ex.Message); }
        });
    }

    // ---------- files ----------
    private static void Files(List<SearchResult> to, string query, FrontSelection front)
    {
        foreach (var kind in FileActions.All)
        {
            double score = ActionQuery.Match(kind.Words, query, kind.TakesValue, out int? value);
            if (score <= 0 || !kind.Offered) continue;
            string title = Loc.T(kind.Name);
            if (kind.TakesValue)
            {
                if (value is 2048 or 1080) continue;   // these have a row of their own
                if (value == null) { to.Add(Hint(kind.Glyph, title, Loc.T("Type a size, such as “resize 1600”"), "resize ", score - 25)); continue; }
                title = Loc.F("Resize to {0} px", value);
            }
            to.Add(File(kind, title, value, score, front, Loc.T("Action")));
        }
    }

    private static SearchResult File(FileActions.Kind kind, string title, int? value, double score, FrontSelection front, string category)
    {
        var fit = front.Paths.Where(kind.Fits).ToList();
        if (front.Paths.Count > 0) score += fit.Count > 0 ? 3 : -15;
        return new SearchResult
        {
            Title = title, Category = category, Glyph = kind.Glyph, Score = score,
            Subtitle = fit.Count == 0 ? Loc.T("Choose files…") : fit.Count == 1 ? Path.GetFileName(fit[0].TrimEnd('\\')) : Loc.F("{0} selected files", fit.Count),
            Execute = () =>
            {
                if (fit.Count > 0) _ = kind.Run(fit, value); else ChooseAndRun(kind, title, value, front.Folder);
            },
        };
    }

    private static async void ChooseAndRun(FileActions.Kind kind, string title, int? value, string folder)
    {
        string filter = kind.Files == null ? null : Loc.T(kind.Group == "PDF" ? "Images" : kind.Group) + "|" + string.Join(';', kind.Files.Except(kind.Not).Select(e => "*" + e));
        var paths = await Settings.Pick.Files(title, filter, folder);
        if (paths.Length > 0) _ = kind.Run(paths, value);
    }

    // ---------- windows ----------
    private static readonly Lazy<List<(ShortcutAction Action, ActionQuery.Words Words)>> WindowActionList = new(() => ShortcutActions.All
        .Where(a => a.Id.StartsWith("win-", StringComparison.Ordinal))
        .Select(a => (a, new ActionQuery.Words(a.Title, "tile snap window " + a.Title.Split(' ')[0] + (a.Id == "win-center" ? " centre" : ""), a.Id[4..]))).ToList());

    private static void Windows(List<SearchResult> to, string query, FrontSelection front)
    {
        if (front.Window == IntPtr.Zero || query.Length < 3) return;
        foreach (var (action, words) in WindowActionList.Value)
        {
            double score = ActionQuery.Match(words, query, false, out _);
            if (score > 0) to.Add(new SearchResult { Title = Loc.T(action.Title), Category = Loc.T("Window"), Glyph = "\uE737", Score = score - 5, Execute = () => OnWindow(front.Window, action) });
        }
    }

    /// <summary>Window actions go by the window in front, so the one that was has to be back there first.</summary>
    private static async void OnWindow(IntPtr window, ShortcutAction action)
    {
        try
        {
            Win32.ActivateWindow(window);
            for (int i = 0; i < 20 && Win32.GetForegroundWindow() != window; i++) await Task.Delay(15);
            if (Win32.GetForegroundWindow() == window) action.Run("");
        }
        catch { }
    }

    // ---------- the user's own ----------
    private static void Own(List<SearchResult> to, string query, FrontSelection front)
    {
        foreach (var action in UserActions.All)
        {
            var a = action;
            string typed = ActionQuery.After(query, a.Key?.Trim());
            bool byKey = typed != null;
            typed ??= ActionQuery.After(query, a.Name);
            double score = byKey ? 300 : typed != null ? 115 : SearchProviders.Score(a.Name, query) - 5;
            if (score < 55) continue;
            bool asks = ActionTemplate.NeedsQuery(a);
            if (byKey && asks && typed.Length == 0) score = 60;   // "g" can still become any word: nothing to run yet, so the apps come first
            if (typed is { Length: > 0 } && !asks && a.Kind != UserActionKind.Email) continue;   // nowhere for the rest to go, so it was meant for something else

            SearchResult Row(string subtitle, Action run, string fill = null, Question confirm = null, string icon = null) => new()
            {
                Title = a.Name, Subtitle = subtitle, Category = Loc.T(a.Kind == UserActionKind.Text ? "Snippet" : "My Action"), Glyph = icon == null ? UserActions.Glyph(a.Kind) : null, IconSource = icon, Score = score, Execute = run, Fill = fill, Confirm = confirm,
            };
            if (!a.Enabled)
            {
                if (score >= 75) to.Add(Row(Loc.T("Off. Press Enter to check it and turn it on"), () => UserActionEditor.Edit(a)));
            }
            else if (a.Kind == UserActionKind.File)
            {
                if (FileActions.All.FirstOrDefault(k => k.Id == a.Target) is { Offered: true } kind) to.Add(File(kind, a.Name, null, score, front, Loc.T("My Action")));
            }
            else if (asks && string.IsNullOrEmpty(typed))
            {
                string start = string.IsNullOrWhiteSpace(a.Key) ? a.Name : a.Key.Trim();
                to.Add(Row(Loc.F("Type “{0}” and then the rest", start), null, start + " "));
            }
            else
            {
                string words = typed ?? "", about = UserActions.Describe(a);
                to.Add(Row(words.Length > 0 ? words : about, () => UserActions.Run(a, words, front.Window), null,
                    ActionTemplate.AsksFirst(a) ? new(a.Name + "?", words.Length > 0 ? about + "\n" + words : about, Loc.T("Run")) : null,
                    a.Kind == UserActionKind.Open ? IconOf(a.Target) : null));
            }
        }
    }

    /// <summary>An app or a file has an icon of its own; a web address has not.</summary>
    private static string IconOf(string target) =>
        target.Length > 3 && (target[1] == ':' || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) ? target.Trim('"') : null;
}
