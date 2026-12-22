namespace PearUI.Screenshots;

/// <summary>The area taken last on each monitor, in that monitor's own pixels, for taking it again. Kept until PearUI ends.</summary>
public sealed class ShotAreas
{
    private readonly Dictionary<string, (Area Part, double W, double H)> _by = new();
    private string _latest;

    /// <summary>The whole screen is not remembered: Enter takes that anyway.</summary>
    public void Remember(string monitor, Area part, double width, double height)
    {
        if (part.W >= width && part.H >= height) return;
        _by[monitor] = (part, width, height);
        _latest = monitor;
    }

    /// <summary>The area on this monitor, or null when there is none, or when the monitor has another size than it had then: what was there is somewhere else now.</summary>
    public Area? On(string monitor, double width, double height) =>
        _by.TryGetValue(monitor, out var last) && last.W == width && last.H == height && last.Part.Within(new Area(0, 0, width, height)) == last.Part ? last.Part : null;

    /// <summary>Where to take it: on the monitor with the pointer when there is one, otherwise on the one that was used last. Null when there is none that still fits.</summary>
    /// <param name="monitors">All there are now, the one with the pointer first.</param>
    public (string Monitor, Area Part)? Pick(IReadOnlyList<(string Name, double W, double H)> monitors)
    {
        foreach (var m in monitors.Take(1).Concat(monitors.Where(m => m.Name == _latest)))
            if (On(m.Name, m.W, m.H) is { } part) return (m.Name, part);
        return null;
    }
}

/// <summary>Where pinned pictures go, in screen pixels.</summary>
public static class ShotPinMath
{
    public const double Smallest = 60;   // the shorter side
    public const int Most = 8;
    /// <summary>For all of them together: 64 million pixels take 256 MB.</summary>
    public const long MostPixels = 64_000_000;

    public static bool Fits(int pins, long pixels, long more) => pins < Most && (pins == 0 || pixels + more <= MostPixels);

    /// <summary>Its own size, or as much of it as goes well on the screen, near the middle; each next one a little further down.</summary>
    public static Area Start(double width, double height, Area screen, int others)
    {
        double k = Math.Min(1, Math.Min(screen.W * 0.6 / width, screen.H * 0.6 / height));
        double w = Math.Max(1, Math.Round(width * k)), h = Math.Max(1, Math.Round(height * k)), step = others % Most * 28;
        return Reachable(new Area(Math.Round(screen.X + (screen.W - w) / 2 + step), Math.Round(screen.Y + (screen.H - h) / 2 + step), w, h), new[] { screen });
    }

    /// <summary>Larger or smaller around the pointer, with the shape of the picture. It stops at its own size on the way past it, where every pixel is sharp.</summary>
    /// <param name="largest">The longer side can't get longer than this.</param>
    public static Area Resize(Area now, Dot pointer, double factor, double width, double height, double largest)
    {
        double scale = now.W / width, next = scale * factor;
        if ((scale < 0.999 && next > 1) || (scale > 1.001 && next < 1)) next = 1;
        double least = Math.Min(1, Smallest / Math.Min(width, height)), most = Math.Max(least, largest / Math.Max(width, height));
        next = Math.Clamp(next, least, most);
        double w = Math.Max(1, Math.Round(width * next)), h = Math.Max(1, Math.Round(height * next));
        double fx = Math.Clamp((pointer.X - now.X) / now.W, 0, 1), fy = Math.Clamp((pointer.Y - now.Y) / now.H, 0, 1);
        return new Area(Math.Round(now.X + fx * (now.W - w)), Math.Round(now.Y + fy * (now.H - h)), w, h);
    }

    /// <summary>Moved back onto a screen when so little of it is left there that it couldn't be taken hold of (a monitor was switched off).</summary>
    public static Area Reachable(Area pin, IReadOnlyList<Area> screens)
    {
        if (screens.Count == 0 || screens.Any(s => pin.Within(s) is var seen && seen.W >= Math.Min(40, pin.W) && seen.H >= Math.Min(40, pin.H))) return pin;
        var to = screens.MinBy(s => Math.Abs(s.X + s.W / 2 - pin.X - pin.W / 2) + Math.Abs(s.Y + s.H / 2 - pin.Y - pin.H / 2));
        return pin with { X = Math.Max(to.X, Math.Min(pin.X, to.Right - pin.W)), Y = Math.Max(to.Y, Math.Min(pin.Y, to.Bottom - pin.H)) };
    }
}
