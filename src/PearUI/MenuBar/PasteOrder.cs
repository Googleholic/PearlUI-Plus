namespace PearUI.MenuBar;

/// <summary>What was chosen to be pasted, in the order it was chosen, and how far that has come. Plain C# so the tests can link it.</summary>
internal sealed class PasteOrder<T> where T : class
{
    private readonly List<T> _items = new();
    private int _at;

    public int Count => _items.Count;
    /// <summary>The number of the one that is next, from 1.</summary>
    public int Number => _at + 1;
    public T Current => _at < _items.Count ? _items[_at] : null;
    public IReadOnlyList<T> Items => _items;

    /// <summary>Adds it at the end, or takes it out again.</summary>
    public void Toggle(T item) { if (!_items.Remove(item)) _items.Add(item); }

    /// <summary>Its place in the order from 1; 0 when it is not chosen.</summary>
    public int PlaceOf(T item) => _items.IndexOf(item) + 1;

    /// <returns>Whether there is another one.</returns>
    public bool Next() => ++_at < _items.Count;

    /// <summary>All of them as one text, each on lines of its own.</summary>
    public static string Join(IEnumerable<string> texts) => string.Join(Environment.NewLine, texts.Where(t => !string.IsNullOrEmpty(t)).Select(t => t.TrimEnd('\r', '\n')));
}
