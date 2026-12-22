using System.IO;
using System.Text.Json.Serialization;

namespace PearUI.Shell;

/// <summary>One user-defined shortcut: a key combination that runs an action, like a key binding in a Linux window manager.</summary>
public sealed class ShortcutBinding
{
    /// <summary>For example "Win+Alt+Left" or "Ctrl+Shift+F1".</summary>
    public string Keys { get; set; } = "";
    /// <summary>The id of an action from ShortcutActions.</summary>
    public string Action { get; set; } = "";
    /// <summary>The program, command or address for the actions that need one.</summary>
    public string Arg { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Only while this program is in front ("brave.exe"); null = everywhere.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string App { get; set; }
    /// <summary>What it does after <see cref="Action"/>, in order; null = nothing more.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<ShortcutStep> Steps { get; set; }
}

/// <summary>One more thing a shortcut does. It has no steps of its own, so a chain can't hold another chain.</summary>
public sealed class ShortcutStep
{
    public string Action { get; set; } = "";
    public string Arg { get; set; } = "";
}

[Flags]
public enum KeyMods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>How an action went: with a message when there is something to say, always when it failed.</summary>
internal readonly record struct ActionResult(bool Ok, string Message)
{
    public static ActionResult Done(string message = null) => new(true, message);
    public static ActionResult Failed(string why) => new(false, why);
}

/// <summary>What the keyboard hook looks shortcuts up in. Never changed once it is made: a new one takes its place.</summary>
internal sealed class ShortcutTable
{
    private readonly Dictionary<(KeyMods, int), ShortcutBinding> _everywhere = new();
    private readonly Dictionary<(KeyMods, int, string), ShortcutBinding> _inApp = new();
    private readonly HashSet<int> _keys = new();

    /// <summary>The last one added for the same keys and app counts.</summary>
    public void Add(KeyMods mods, int vk, ShortcutBinding b)
    {
        _keys.Add(vk);
        if (ShortcutRules.AppKey(b.App) is { } app) _inApp[(mods, vk, app)] = b; else _everywhere[(mods, vk)] = b;
    }

    /// <summary>Adds one of PearUI's own, unless the user gave these keys another job.</summary>
    public void AddOwn(KeyMods mods, int vk, ShortcutBinding b)
    {
        if (!_everywhere.ContainsKey((mods, vk))) Add(mods, vk, b);
    }

    public bool HasKey(int vk) => _keys.Contains(vk);

    /// <param name="front">The program in front, as <see cref="ShortcutRules.AppKey"/> gives it, or null. Its own shortcut comes before the one for everywhere.</param>
    public bool TryGet(KeyMods mods, int vk, string front, out ShortcutBinding b) =>
        front != null && _inApp.TryGetValue((mods, vk, front), out b) || _everywhere.TryGetValue((mods, vk), out b);
}

/// <summary>The rules of shortcuts for one app and of shortcuts that do several things. Plain C# so the tests can link it.</summary>
internal static class ShortcutRules
{
    /// <summary>At most this many things for one shortcut.</summary>
    public const int MostSteps = 10;

    /// <summary>"C:\…\Brave.exe", "Brave.exe" and "brave" are all "brave.exe". Null for no app.</summary>
    public static string AppKey(string app)
    {
        app = app?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(app)) return null;
        app = Path.GetFileName(app).ToLowerInvariant();
        return app.Length == 0 ? null : app.EndsWith(".exe", StringComparison.Ordinal) ? app : app + ".exe";
    }

    /// <summary>The same keys twice are only a problem for the same app, or twice for everywhere: an app's own shortcut comes before the other.</summary>
    public static bool SamePlace(string app, string other) => AppKey(app) == AppKey(other);

    /// <summary>Everything the shortcut does, in order.</summary>
    public static List<ShortcutStep> StepsOf(ShortcutBinding b)
    {
        var steps = new List<ShortcutStep> { new() { Action = b.Action, Arg = b.Arg } };
        if (b.Steps != null) steps.AddRange(b.Steps.Where(s => !string.IsNullOrEmpty(s?.Action)));
        return steps.Take(MostSteps).ToList();
    }

    public static bool IsChain(ShortcutBinding b) => StepsOf(b).Count > 1;

    /// <summary>Shift with a letter, a digit, a sign, Space, Enter, Tab or Backspace is ordinary typing: as a shortcut it would eat capitals.</summary>
    public static bool IsTyping(KeyMods mods, int vk) =>
        (mods & ~KeyMods.Shift) == 0 && vk is 0x08 or 0x09 or 0x0D or 0x20 or (>= '0' and <= '9') or (>= 'A' and <= 'Z')
            or (>= 0x60 and <= 0x6F) /* number pad */ or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2 /* signs */;

    // ---------- chains ----------

    /// <summary>These may bring a window of another program to the front.</summary>
    public static bool OpensWindow(string action) => action is "open" or "raise" or "run" or "explorer" or "taskmanager";

    /// <summary>These do something with the window in front.</summary>
    public static bool ActsOnWindow(string action) =>
        action != null && (action.StartsWith("win-", StringComparison.Ordinal) || action.StartsWith("movedesktop-", StringComparison.Ordinal)
            || action.StartsWith("moveworkspace-", StringComparison.Ordinal) || action.StartsWith("tile-", StringComparison.Ordinal));

    /// <summary>The window this step opens is needed: something is done with the window in front before the next one opens.</summary>
    public static bool NeedsItsWindow(IReadOnlyList<ShortcutStep> steps, int index)
    {
        if (!OpensWindow(steps[index].Action)) return false;
        for (int i = index + 1; i < steps.Count && !OpensWindow(steps[i].Action); i++)
            if (ActsOnWindow(steps[i].Action)) return true;
        return false;
    }

    /// <summary>Milliseconds before the next step: longer after one that changes which window is in front.</summary>
    public static int PauseAfter(string action) =>
        action is "desktop" or "win-min" or "win-close" or "win-display" || new[] { "desktop-", "movedesktop-", "workspace-", "moveworkspace-", "slot-" }.Any(p => action.StartsWith(p, StringComparison.Ordinal)) ? 400 : 80;
}

/// <summary>Does the steps of a chain one after another and stops at the first that fails. One chain at a time. UI thread.</summary>
internal sealed class StepRunner
{
    public bool Busy { get; private set; }

    /// <param name="step">Does one step; gives the reason when it failed, otherwise null.</param>
    /// <returns>The step that failed and why, or -1. Null when a chain was running already: nothing was done.</returns>
    public async Task<(int FailedAt, string Why)?> Run(IReadOnlyList<ShortcutStep> steps, Func<int, Task<string>> step)
    {
        if (Busy) return null;
        Busy = true;
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                string why;
                try { why = await step(i); } catch (Exception ex) { why = ex.Message; }
                if (why != null) return (i, why);
            }
            return (-1, null);
        }
        finally { Busy = false; }
    }
}
