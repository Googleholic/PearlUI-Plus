namespace PearUI.Core;

/// <summary>
/// When PearUI may clean up its memory. That stops every thread for a moment, also the one the mouse and keyboard pass through, so it waits until
/// nobody is using the PC, and happens once per break. Plain C# so the tests can link it.
/// </summary>
public sealed class TrimPolicy
{
    private static readonly TimeSpan AfterStart = TimeSpan.FromSeconds(45), FirstPause = TimeSpan.FromSeconds(10), Break = TimeSpan.FromMinutes(2);
    private bool _first = true;
    private bool _doneThisBreak;

    /// <param name="running">How long PearUI has been running.</param>
    /// <param name="idle">How long ago the mouse or keyboard was last used.</param>
    public bool ShouldTrim(TimeSpan running, TimeSpan idle)
    {
        var needed = _first ? FirstPause : Break;   // soon after start-up there is a lot to clean up
        if (idle < needed) { _doneThisBreak = false; return false; }
        if (running < AfterStart || _doneThisBreak) return false;
        _first = false;
        _doneThisBreak = true;
        return true;
    }
}
