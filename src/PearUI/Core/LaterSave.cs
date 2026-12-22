namespace PearUI.Core;

/// <summary>
/// Saves one text in the background: waiting for the disk (or for a virus scanner that has the file) must not hold up the UI thread. Saves
/// that follow each other quickly become one, always with the newest text, and never two at the same time. <see cref="Flush"/> before the
/// file is read, and before the program ends. Plain C# so the tests can link it.
/// </summary>
/// <param name="write">Writes the text. When it throws, it is tried twice more, a second apart.</param>
public sealed class LaterSave(Action<string> write, Action<Exception> failed, int delayMs = 250)
{
    private readonly object _gate = new();      // the fields below, never held for long
    private readonly object _writing = new();   // held while the file is written
    private string _next;
    private bool _waiting;
    private int _failures;

    public void Save(string text)
    {
        lock (_gate)
        {
            _next = text;
            _failures = 0;
            Wait(delayMs);
        }
    }

    private void Wait(int ms)
    {
        if (_waiting) return;
        _waiting = true;
        _ = Task.Delay(ms).ContinueWith(_ => { lock (_gate) _waiting = false; WriteNow(retry: true); }, TaskScheduler.Default);
    }

    /// <summary>Returns when everything saved so far is in the file (or could not be written).</summary>
    public void Flush() => WriteNow(retry: false);

    private void WriteNow(bool retry)
    {
        lock (_writing)
        {
            string text;
            lock (_gate) { text = _next; _next = null; }
            if (text == null) return;
            try { write(text); }
            catch (Exception ex)
            {
                failed(ex);
                lock (_gate)
                {
                    if (_next != null || ++_failures > 2) return;   // a newer one is on its way, or it is no use
                    _next = text;
                    if (retry) Wait(1000);
                }
            }
        }
    }
}
