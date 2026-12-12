namespace PearUI.Tiling;

/// <summary>The list in the settings of where tiling is on: "desktop id|screen id" to the name of the layout.</summary>
internal static class TileSpots
{
    public static string Key(Guid desktop, string screen) => desktop.ToString("N") + "|" + screen;

    public static bool TryParse(string key, out TileSpot spot)
    {
        spot = default;
        int bar = key.IndexOf('|');
        if (bar <= 0 || !Guid.TryParse(key[..bar], out var desktop)) return false;
        spot = new(desktop, key[(bar + 1)..]);
        return true;
    }

    public static TileStyle Style(string name) => Enum.TryParse(name, out TileStyle s) ? s : TileStyle.Main;

    /// <summary>
    /// Takes out the desktops that were closed. A workspace makes its desktop again when it is next used, with a new id: what was on there
    /// waits in <paramref name="waiting"/> ("workspace id|screen id") and comes back then.
    /// </summary>
    /// <param name="desktops">Every desktop. Empty means Windows did not say, and then nothing is changed.</param>
    /// <param name="workspaces">Their ids, and the desktop each has or had.</param>
    /// <returns>Whether either list changed.</returns>
    public static bool Tidy(Dictionary<string, string> on, Dictionary<string, string> waiting, IReadOnlyCollection<Guid> desktops, Guid current,
        IReadOnlyCollection<(string Id, Guid Desktop)> workspaces, out List<TileSpot> closed, out List<(TileSpot Spot, TileStyle Style)> opened)
    {
        closed = new();
        opened = new();
        if (desktops.Count == 0) return false;
        bool changed = false;
        foreach (var (key, style) in on.ToList())
        {
            bool valid = TryParse(key, out var spot);
            // No id: switched on while Windows did not say which desktop was in front. That counts for as long as it does not.
            if (valid && (spot.Desktop == Guid.Empty ? current == Guid.Empty : desktops.Contains(spot.Desktop))) continue;
            on.Remove(key);
            changed = true;
            if (!valid) continue;
            closed.Add(spot);
            string owner = spot.Desktop == Guid.Empty ? null : workspaces.FirstOrDefault(w => w.Desktop == spot.Desktop).Id;
            if (owner != null) waiting[owner + "|" + spot.Screen] = style;
        }
        foreach (var (key, style) in waiting.ToList())
        {
            int bar = key.IndexOf('|');
            var owner = bar < 0 ? default : workspaces.FirstOrDefault(w => w.Id == key[..bar]);
            if (owner.Id != null && !desktops.Contains(owner.Desktop)) continue;      // not made again yet
            waiting.Remove(key);
            changed = true;
            if (owner.Id == null) continue;                                           // the workspace was deleted
            var spot = new TileSpot(owner.Desktop, key[(bar + 1)..]);
            if (on.TryAdd(Key(spot.Desktop, spot.Screen), style)) opened.Add((spot, Style(style)));
        }
        return changed;
    }
}
