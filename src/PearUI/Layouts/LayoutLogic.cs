using PearUI.Layouts;
using PearUI.Tiling;

namespace PearUI.Core
{
    public partial class AppSettings
    {
        /// <summary>The user's named window layouts, in the order of the shortcuts "Window layout 1" to 9.</summary>
        public List<WindowLayout> WindowLayouts { get; set; } = new();
    }
}

namespace PearUI.Layouts
{
    public sealed class WindowLayout
    {
        public string Name { get; set; } = "";
        /// <summary>Start the apps that aren't open.</summary>
        public bool StartMissing { get; set; }
        public List<LaidWindow> Windows { get; set; } = new();
    }

    /// <summary>A rectangle in screen pixels, as the settings file keeps it.</summary>
    public sealed class LaidRect
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        internal static LaidRect Of(TileRect r) => new() { X = r.X, Y = r.Y, W = r.W, H = r.H };
        internal TileRect Tile => new(X, Y, W, H);
    }

    /// <summary>One window of a layout: which app, where, and on which screen.</summary>
    public sealed class LaidWindow
    {
        /// <summary>The app as the window list knows it.</summary>
        public string App { get; set; } = "";
        /// <summary>What starts it: its program, or its entry in the Apps list.</summary>
        public string Start { get; set; } = "";
        public string Title { get; set; } = "";
        /// <summary>The monitor, and its work area at the time.</summary>
        public string Screen { get; set; } = "";
        public LaidRect Area { get; set; } = new();
        public LaidRect Place { get; set; } = new();
        public bool Maximized { get; set; }
        public bool Minimized { get; set; }
    }

    /// <summary>Which window goes where. Plain C# so the tests can link it.</summary>
    internal static class LayoutLogic
    {
        /// <summary>
        /// Finds the windows of a layout among those that are open: the ones with the same title first, then the app's others in their order.
        /// Gives the place in <paramref name="open"/> for each saved window, -1 for none.
        /// </summary>
        public static int[] Match(IReadOnlyList<(string App, string Title)> saved, IReadOnlyList<(string App, string Title)> open)
        {
            var found = Enumerable.Repeat(-1, saved.Count).ToArray();
            var taken = new bool[open.Count];
            foreach (bool sameTitle in new[] { true, false })
                for (int s = 0; s < saved.Count; s++)
                    for (int o = 0; found[s] < 0 && o < open.Count; o++)
                        if (!taken[o] && string.Equals(saved[s].App, open[o].App, StringComparison.OrdinalIgnoreCase) && (!sameTitle || saved[s].Title == open[o].Title))
                            (found[s], taken[o]) = (o, true);
            return found;
        }

        /// <summary>
        /// Where a saved window goes on the screens there are now. On its own screen it goes where it was; when that screen has another size or
        /// is gone, to the same part of it or of the main one.
        /// </summary>
        /// <param name="screens">The main screen first, each with its work area.</param>
        public static TileRect Place(LaidWindow w, IReadOnlyList<(string Id, TileRect Area)> screens)
        {
            int at = 0;
            for (int i = 0; i < screens.Count; i++) if (screens[i].Id == w.Screen) { at = i; break; }
            var (from, to) = (w.Area.Tile, screens[at].Area);
            return from == to ? w.Place.Tile : w.Place.Tile.Carry(from, to);
        }

        /// <summary>A name no other layout has: "Work", "Work 2"…</summary>
        public static string FreeName(string name, IEnumerable<string> taken)
        {
            var all = taken.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            string free = name;
            for (int n = 2; all.Contains(free); n++) free = name + " " + n;
            return free;
        }
    }
}
