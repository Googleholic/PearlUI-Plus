namespace PearUI.Tiling;

/// <summary>One virtual desktop on one screen: tiling is switched on and off for each of these.</summary>
internal readonly record struct TileSpot(Guid Desktop, string Screen);

/// <param name="Id">Stays the same when the screen is unplugged and comes back.</param>
/// <param name="Work">What the menu bar and the Dock leave free.</param>
internal sealed record TileScreen(string Id, TileRect Bounds, TileRect Work, double Scale);

/// <summary>A program window as it is right now.</summary>
/// <param name="Frame">The visible edges; for a maximised window where it goes when it is restored.</param>
/// <param name="Desktop">Empty when it is on every desktop, or not known.</param>
internal sealed record TileWindow(long Id, TileRect Frame, string Screen, Guid Desktop)
{
    /// <summary>It is the kind of window that can be a tile (see <see cref="TileRules"/>).</summary>
    public bool CanTile { get; init; } = true;
    /// <summary>Too small to be worth tiling when it first appears.</summary>
    public bool Small { get; init; }
    public bool Minimized { get; init; }
    public bool Maximized { get; init; }
    public bool FullScreen { get; init; }
    /// <summary>Kept out of sight by Windows, usually because its desktop is not in front.</summary>
    public bool Cloaked { get; init; }
}

/// <summary>Everything <see cref="TileManager"/> needs from Windows, so its logic can be tested without any real windows.</summary>
internal interface ITileHost
{
    /// <summary>Milliseconds, always rising.</summary>
    long Now { get; }
    /// <summary>The desktop in front; empty when Windows does not say.</summary>
    Guid Desktop { get; }
    /// <summary>A game or full-screen program is in front: hands off.</summary>
    bool Paused { get; }
    bool MouseDown { get; }
    /// <summary>The window being worked in.</summary>
    long Focused { get; }
    IReadOnlyList<TileScreen> Screens();
    /// <summary>Every program window, the front one first.</summary>
    IReadOnlyList<TileWindow> Windows();
    /// <summary>The visible edges of a window; false when it is gone or minimised.</summary>
    bool TryFrame(long id, out TileRect frame);
    bool IsMaximized(long id);
    bool IsHung(long id);
    /// <summary>The smallest size the window says it can have (0 = it did not say).</summary>
    TileSize MinSize(long id);
    /// <summary>Moves windows (restoring maximised ones) without waiting for them, all at once. Returns the ones that may not be moved.</summary>
    IReadOnlyList<long> Place(IReadOnlyList<(long Id, TileRect Frame)> moves);
    /// <summary>Puts a window back where it was before it became a tile; a minimised one stays minimised.</summary>
    void PutBack(long id, TileRect frame, bool maximized);
}

/// <summary>What tells a window to tile from one to leave alone.</summary>
internal sealed record TileFacts
{
    public bool Own { get; init; }
    public bool Owned { get; init; }
    public bool Titled { get; init; } = true;
    public bool Resizable { get; init; } = true;
    public bool ToolWindow { get; init; }
    public bool NoActivate { get; init; }
    public bool Topmost { get; init; }
    public bool DialogFrame { get; init; }
    public bool Game { get; init; }
    /// <summary>Runs as administrator while PearUI does not: Windows does not let it be moved.</summary>
    public bool Elevated { get; init; }
    public string Class { get; init; } = "";
    /// <summary>The program's file name.</summary>
    public string Exe { get; init; } = "";
}

internal static class TileRules
{
    private static readonly HashSet<string> Never = new(StringComparer.Ordinal)
    {
        "#32770", "OperationStatusWindow", "Credential Dialog Xaml Host", "NativeHWNDHost",      // dialogs and progress windows
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
        "ForegroundStaging", "MultitaskingViewFrame",
    };

    /// <summary>Always-on-top windows (picture in picture, notes pinned to the front) float: that is what they are for.</summary>
    public static bool CanTile(TileFacts f, IReadOnlyCollection<string> floatingApps) =>
        !f.Own && !f.Owned && f.Titled && f.Resizable && !f.ToolWindow && !f.NoActivate && !f.Topmost && !f.DialogFrame && !f.Game && !f.Elevated
        && !Never.Contains(f.Class) && !floatingApps.Any(a => SameApp(a, f.Exe));

    /// <summary>Smaller than this (in device-independent pixels) is a little helper, not a window to fill a screen with.</summary>
    public static bool IsSmall(TileRect frame, double scale) => frame.W < 360 * scale || frame.H < 240 * scale;

    /// <summary>"obs64", "OBS64.exe" and a whole path all mean the same program.</summary>
    public static bool SameApp(string entry, string exe)
    {
        static string Name(string s)
        {
            s = (s ?? "").Trim().Trim('"');
            s = s[(s.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
        }
        string name = Name(entry);
        return name.Length > 0 && name.Equals(Name(exe), StringComparison.OrdinalIgnoreCase);
    }
}
