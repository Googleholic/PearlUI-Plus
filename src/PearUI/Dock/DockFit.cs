namespace PearUI.Dock;

/// <summary>The same icons must fit on every monitor, also a narrow one standing on its side: there the Dock draws them smaller, like macOS.</summary>
public static class DockFit
{
    public const double Smallest = 16;
    private const double Edge = 8;          // kept free on both sides of the plate
    private const double Grown = 3.2;       // how many icons' worth of growth the magnification adds to the row

    /// <summary>The icon size (DIPs) with which the whole Dock fits in <paramref name="width"/>, also while magnified; never more than wanted.</summary>
    public static double IconSize(double wanted, double magnified, int icons, int separators, double pad, double width)
    {
        double size = wanted;
        while (size > Smallest && Width(size, magnified * size / wanted, icons, separators, pad) > width - 2 * Edge)
            size = Math.Max(Smallest, Math.Ceiling(size) - 1);
        return size;
    }

    public static double Gap(double icon) => Math.Round(icon * 0.14);

    private static double Width(double icon, double magnified, int icons, int separators, double pad) =>
        pad * 2 + icons * icon + separators + Math.Max(0, icons + separators - 1) * Gap(icon) + Math.Min(icons, Grown) * Math.Max(0, magnified - icon);
}
