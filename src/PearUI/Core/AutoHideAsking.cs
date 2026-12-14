namespace PearUI.Core;

/// <summary>
/// When to ask Windows for an auto-hiding taskbar again. Not while its edge is taken, and after a request that didn't help, less and less often:
/// every request Windows refuses puts a message box on the user's screen.
/// </summary>
public sealed class AutoHideAsking
{
    public const long FirstWaitMs = 5_000, LongestWaitMs = 10 * 60_000;
    private long _wait, _notBefore;

    public bool ShouldAsk(bool autoHideIsOn, long nowMs, Func<bool> edgeIsFree)
    {
        if (autoHideIsOn)
        {
            (_wait, _notBefore) = (0, 0);
            return false;
        }
        if (nowMs < _notBefore || !edgeIsFree()) return false;
        _wait = _wait == 0 ? FirstWaitMs : Math.Min(_wait * 2, LongestWaitMs);
        _notBefore = nowMs + _wait;
        return true;
    }
}
