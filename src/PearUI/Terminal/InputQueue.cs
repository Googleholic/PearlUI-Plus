using System.IO;
using System.Text;

namespace PearUI.Terminal;

/// <summary>
/// Sends keys and pasted text to a shell on a thread of its own, in the order they came: a program that does not read its input makes that
/// thread wait, never the one that draws. Plain C# so the tests can link it.
/// </summary>
internal sealed class InputQueue
{
    /// <summary>In characters.</summary>
    public const int DefaultLimit = 4 * 1024 * 1024;

    private readonly Stream _to;
    private readonly Queue<string> _waiting = new();
    private readonly object _gate = new();
    private readonly int _limit;
    private readonly Thread _thread;
    private long _chars;   // waiting, and the one being written
    private bool _closed;

    /// <summary>The stream belongs to the queue from here on.</summary>
    public InputQueue(Stream to, int limit = DefaultLimit)
    {
        _to = to;
        _limit = limit;
        _thread = new Thread(WriteLoop) { IsBackground = true, Name = "PearUI.Terminal.Write" };
        _thread.Start();
    }

    /// <summary>
    /// Never waits. False when too much is waiting already, or the shell is gone: then nothing of the text is sent, as half a paste is worse
    /// than none. One text of any length is taken when nothing else is waiting.
    /// </summary>
    public bool Add(string text)
    {
        if (string.IsNullOrEmpty(text)) return true;
        lock (_gate)
        {
            if (_closed || (_chars > 0 && _chars + text.Length > _limit)) return false;
            _waiting.Enqueue(text);
            _chars += text.Length;
            Monitor.Pulse(_gate);
            return true;
        }
    }

    /// <summary>Stops without waiting; what is not sent yet is dropped. A write the shell holds up ends when its pseudo console closes.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _waiting.Clear();
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>For the tests: true once the thread has ended.</summary>
    internal bool WaitForEnd(int ms) => _thread.Join(ms);

    private void WriteLoop()
    {
        try
        {
            while (true)
            {
                string text;
                lock (_gate)
                {
                    while (!_closed && _waiting.Count == 0) Monitor.Wait(_gate);
                    if (_closed) return;
                    text = _waiting.Dequeue();
                }
                _to.Write(Encoding.UTF8.GetBytes(text));
                _to.Flush();
                lock (_gate) _chars -= text.Length;
            }
        }
        catch { }   // the shell has gone
        finally
        {
            Close();
            try { _to.Dispose(); } catch { }
        }
    }
}
