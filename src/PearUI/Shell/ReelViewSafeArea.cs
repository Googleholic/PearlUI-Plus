namespace PearUI.Shell;

/// <summary>A rectangle, without WPF so that it can be tested.</summary>
internal readonly record struct ReelViewBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    /// <summary>Where a picture of this shape is in a space it has to fit in, in the middle.</summary>
    public static ReelViewBox Fit(double aspect, double width, double height)
    {
        if (!(aspect > 0) || !(width > 0) || !(height > 0)) return default;
        double w = Math.Min(width, height * aspect), h = w / aspect;
        return new((width - w) / 2, (height - h) / 2, w, h);
    }

    /// <summary>A part of it, given in fractions of its size.</summary>
    public ReelViewBox Part(double left, double top, double right, double bottom) =>
        new(X + Width * left, Y + Height * top, Width * (right - left), Height * (bottom - top));
}

/// <summary>
/// Where Instagram puts its own text and buttons over a 9:16 reel. All the numbers are here, as fractions of the picture.
///
/// Top, Bottom and Side are what Meta's Ads Guide asks advertisers to keep free in Instagram Reels: at least 14% at the top, 35% at the
/// bottom and 6% at each side (as quoted by designtuner.com, which checked the guide on 11 December 2026). Meta publishes nothing for
/// ordinary reels; those have no advertiser's button, so there the bottom is on the careful side.
/// The column of buttons (like, comment, send) has no published size at all: ButtonsLeft and ButtonsTop are our own estimate.
///
/// Instagram moves its buttons from time to time, and phones differ: compare with a real reel now and then, and change it here.
/// </summary>
internal static class ReelViewSafeArea
{
    public const double Top = 0.14, Bottom = 0.35, Side = 0.06;
    public const double ButtonsLeft = 0.86, ButtonsTop = 0.45;

    /// <summary>The parts that can be covered. They don't overlap, so they can be shaded one by one.</summary>
    public static ReelViewBox[] Covered(ReelViewBox picture) => new[]
    {
        picture.Part(0, 0, 1, Top),
        picture.Part(0, 1 - Bottom, 1, 1),
        picture.Part(0, Top, Side, 1 - Bottom),
        picture.Part(1 - Side, Top, 1, ButtonsTop),
        picture.Part(ButtonsLeft, ButtonsTop, 1, 1 - Bottom),
    };

    /// <summary>The corners of what is left, going round. Not a rectangle: the buttons take a bite out of it.</summary>
    public static (double X, double Y)[] Outline(ReelViewBox picture)
    {
        var safe = picture.Part(Side, Top, 1 - Side, 1 - Bottom);
        var bite = picture.Part(ButtonsLeft, ButtonsTop, 1, 1 - Bottom);
        return new[] { (safe.X, safe.Y), (safe.Right, safe.Y), (safe.Right, bite.Y), (bite.X, bite.Y), (bite.X, safe.Bottom), (safe.X, safe.Bottom) };
    }
}
