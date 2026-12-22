
namespace PearUI.Tiling;

/// <summary>Remembers the layouts of a set of displays and brings them back.</summary>
internal sealed partial class TileManager
{
    // ---------- screens that come and go ----------

    private void Remember()
    {
        long now = _host.Now;
        if (_displaysChanged || _spaces.Values.Any(s => s.RecoverUntil > now)) return;
        _edited = false;
        _history.Add(new(now, _spaces.Values.Select(s => (s.Spot, s.Layout.Copy())).ToList()));
        // Only the last calm one matters, and what came after it.
        int calm = _history.FindLastIndex(h => h.At <= now - CalmMs);
        if (calm > 0) _history.RemoveRange(0, calm);
        if (_history.Count > 50) _history.RemoveRange(1, _history.Count - 50);
    }

    /// <summary>Brings back the layouts this set of screens had. The windows may still be on their way.</summary>
    private void Recover()
    {
        if (!_arrangements.TryGetValue(_screensId, out var saved)) return;
        foreach (var (spot, layout) in saved.Spaces)
        {
            if (!_on.TryGetValue(spot, out var style) || layout.Count == 0) continue;
            if (!_spaces.TryGetValue(spot, out var s)) _spaces[spot] = s = new Space { Spot = spot, Layout = TileLayout.New(style) };
            foreach (long id in s.Layout.Ids.ToList()) Take(id);
            var back = layout.Copy();
            foreach (long id in back.Ids.ToList())
            {
                if (_floating.Contains(id)) { back.Remove(id); continue; }
                Take(id);       // it waited on another screen
                _left.Remove(id);
                _stuck.Remove(id);
                _tiles[id] = new Tile { Space = s, Age = ++_age, Rough = true };
            }
            s.Layout = back.As(style);
            s.Past.Clear();
            s.NoRoom.Clear();
            s.RecoverUntil = _host.Now + RecoverMs;
        }
    }
}
