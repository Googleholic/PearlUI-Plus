using System.IO;
using System.Text.Json;

namespace PearUI.Tiling;

/// <summary>Tells a window from a later one that got the same handle: Windows uses the numbers of windows and of processes again.</summary>
/// <param name="Started">When its process started; 0 when Windows does not say.</param>
internal readonly record struct WindowMark(uint Process, long Started, string Class)
{
    public bool Same(WindowMark o) => Process != 0 && Process == o.Process && Started == o.Started && !string.IsNullOrEmpty(Class) && Class == o.Class;
}

/// <summary>Where a window was before it became a tile.</summary>
internal sealed record TileOrigin(long Window, WindowMark Mark, TileRect Frame, bool Maximized, TileScreen Screen);

/// <summary>
/// The file with where the tiled windows came from. It is kept up to date while PearUI runs, so a crash does not lose it, and it is only ever
/// replaced as a whole.
/// </summary>
internal sealed class TileOrigins(string file)
{
    private readonly object _gate = new();
    private long _written;

    /// <param name="number">Rises with every list: a write that was overtaken by a later one is skipped.</param>
    public void Write(IReadOnlyList<TileOrigin> list, long number)
    {
        lock (_gate)
        {
            if (number <= _written) return;
            if (list.Count > 0 || File.Exists(file))
            {
                string temp = file + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(list));
                File.Move(temp, file, true);
            }
            _written = number;
        }
    }

    /// <summary>Only what belongs to a window that is still the same one. The file stays.</summary>
    public List<TileOrigin> Read(Func<long, WindowMark> markOf)
    {
        try
        {
            if (!File.Exists(file)) return new();
            return (JsonSerializer.Deserialize<List<TileOrigin>>(File.ReadAllText(file)) ?? new())
                .Where(o => o?.Screen != null && o.Frame.W > 0 && o.Mark.Same(markOf(o.Window))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
}
