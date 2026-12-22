using System.Windows.Media;
using PearUI.Themes;

namespace PearUI.ActivityMonitor;

/// <summary>The faint fill behind buttons, tabs and lines on glass, in Activity Monitor and About This PC.</summary>
internal static class SoftFill
{
    /// <summary>White over the dark theme, black over the light one, each as strong as asked (0 to 1).</summary>
    public static Brush Soft(double darkAlpha, double lightAlpha) =>
        new SolidColorBrush(ThemeManager.IsDark ? Color.FromArgb((byte)(255 * darkAlpha), 255, 255, 255) : Color.FromArgb((byte)(255 * lightAlpha), 0, 0, 0));
}
