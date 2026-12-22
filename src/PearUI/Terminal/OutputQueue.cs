namespace PearUI.Terminal;

/// <summary>
/// What a shell has printed and the screen has not taken yet. When too much is waiting, <see cref="Add"/> holds the thread that reads from the
/// shell, so a program that prints without end has to wait for the screen instead of filling the memory. Plain C# so the tests can link it.
/// </summary>
internal sealed class OutputQueue
{
    /// <summary>In characters, two bytes each: about 4 MB.</summary>
    public const int DefaultLimit = 2 * 1024 * 1024;

    private readonly Queue<string> _waiting = new();
    private readonly object _gate = new();
    private readonly int _limit;
    private long _chars;
    private bool _closed;

    public OutputQueue(int limit = DefaultLimit) => _limit = limit;

    public bool IsEmpty { get { lock (_gate) return _waiting.Count == 0; } }

    /// <summary>Waits while the queue is full. False when it is closed: the text is thrown away, and the reader can go on emptying the pipe.</summary>
    public bool Add(string text)
    {
        lock (_gate)
        {
            while (!_closed && _chars >= _limit) Monitor.Wait(_gate);
            if (_closed) return false;
            _waiting.Enqueue(text);
            _chars += text.Length;
            return true;
        }
    }

    public bool TryTake(out string text)
    {
        lock (_gate)
        {
            if (!_waiting.TryDequeue(out text)) return false;
            _chars -= text.Length;
            if (_chars < _limit) Monitor.PulseAll(_gate);
            return true;
        }
    }

    /// <summary>Lets a waiting reader go, now and from here on. Nobody will look at what is left.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _waiting.Clear();
            _chars = 0;
            Monitor.PulseAll(_gate);
        }
    }
}
