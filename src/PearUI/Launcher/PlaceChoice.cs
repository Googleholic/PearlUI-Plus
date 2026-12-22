namespace PearUI.Launcher;

/// <summary>
/// Which places are searched. Drives of this PC are unless they were turned off; cloud and network places only once they were turned on, because
/// going through them takes long and uses the connection. Plain C# so the tests can link it.
/// </summary>
internal static class PlaceChoice
{
    public static bool Is(IReadOnlyList<string> on, IReadOnlyList<string> off, string path, bool far) =>
        far ? on?.Contains(path, StringComparer.OrdinalIgnoreCase) == true : off?.Contains(path, StringComparer.OrdinalIgnoreCase) != true;

    public static void Set(List<string> on, List<string> off, string path, bool far, bool want)
    {
        on.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        off.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (far && want) on.Add(path);
        if (!far && !want) off.Add(path);
    }
}
