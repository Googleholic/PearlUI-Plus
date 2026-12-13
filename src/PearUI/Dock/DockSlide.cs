using System.Drawing;

namespace PearUI.Dock;

/// <summary>Where an auto-hiding Dock is while it slides in or out.</summary>
public static class DockSlide
{
    public const double InMs = 200, OutMs = 260;

    /// <summary>In: quick, then settling. Out: slow, then quick.</summary>
    public static double At(double from, double to, double ms, out bool done)
    {
        bool away = to > from;
        double t = Math.Clamp(ms / (away ? OutMs : InMs), 0, 1);
        done = t >= 1;
        return done ? to : from + (to - from) * (away ? t * t * t : 1 - Math.Pow(1 - t, 3));
    }

    /// <summary>Is there another display directly below this one?</summary>
    public static bool ScreenBelow(Rectangle screen, IEnumerable<Rectangle> all) =>
        all.Any(s => s != screen && s.Bottom > screen.Bottom && s.Left < screen.Right && s.Right > screen.Left);
}
