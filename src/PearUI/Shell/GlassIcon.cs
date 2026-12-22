using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace PearUI.Shell;

/// <summary>
/// A filled, rounded symbol for glass surfaces. <see cref="Text"/> takes the same Segoe Fluent Icons character the rest of PearUI uses, so it
/// can stand in for an icon TextBlock; characters without a drawing here are shown from the font. Drawn in a 24 × 24 box, in the text colour.
/// </summary>
public sealed class GlassIcon : FrameworkElement
{
    private sealed record Part(Geometry Shape, bool Fill, double Stroke);

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(GlassIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(GlassIcon),
        new FrameworkPropertyMetadata(18.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(GlassIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>How many parts of the symbol are lit, counted from the last one drawn (the dot of the Wi-Fi fan); the rest are dimmed. All of them by default.</summary>
    public int Level { get; init; } = int.MaxValue;

    public GlassIcon()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
    }

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Text)) return;
        if (!Icons.TryGetValue(Text[0], out var parts))
        {
            var font = TryFindResource("Font.Icons") as FontFamily ?? new FontFamily("Segoe Fluent Icons");
            var ft = new FormattedText(Text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), Size * 0.9, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point((Size - ft.Width) / 2, (Size - ft.Height) / 2));
            return;
        }
        dc.PushTransform(new ScaleTransform(Size / 24, Size / 24));
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            bool dim = parts.Length - i > Level;
            if (dim) dc.PushOpacity(0.28);
            var pen = p.Stroke <= 0 ? null : new Pen(Foreground, p.Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(p.Fill ? Foreground : null, pen, p.Shape);
            if (dim) dc.Pop();
        }
        dc.Pop();
    }

    // ---------------------------------------------------------------- the drawings
    private static Part F(string d, double stroke = 0) => new(G(d), true, stroke);
    private static Part L(string d, double stroke = 2) => new(G(d), false, stroke);
    private static Geometry G(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }
    private static Part Dot(double x, double y, double r, bool fill = true, double stroke = 0)
    {
        var g = new EllipseGeometry(new Point(x, y), r, r);
        g.Freeze();
        return new(g, fill, stroke);
    }
    private static Part Box(double x, double y, double w, double h, double r, bool fill = true, double stroke = 0)
    {
        var g = new RectangleGeometry(new Rect(x, y, w, h), r, r);
        g.Freeze();
        return new(g, fill, stroke);
    }

    private static readonly Part Speaker = F("M3.4,9.4 L6.8,9.4 L11.2,5.6 L11.2,18.4 L6.8,14.6 L3.4,14.6 Z", 1.6);
    private static readonly Part Wave1 = L("M14.8,9.2 A4.2,4.2 0 0 1 14.8,14.8"), Wave2 = L("M17.4,6.6 A7.8,7.8 0 0 1 17.4,17.4"), Wave3 = L("M20,4.2 A11.4,11.4 0 0 1 20,19.8");
    private static readonly Part[] Sun =
    {
        Dot(12, 12, 4.3),
        L("M12,2.6 L12,4.4 M12,19.6 L12,21.4 M2.6,12 L4.4,12 M19.6,12 L21.4,12 M5.35,5.35 L6.6,6.6 M17.4,17.4 L18.65,18.65 M5.35,18.65 L6.6,17.4 M17.4,6.6 L18.65,5.35", 2.1),
    };

    private static readonly Dictionary<char, Part[]> Icons = new()
    {
        ['\uE701'] = new[] { L("M2.9,9.5 A13.2,13.2 0 0 1 21.1,9.5", 2.5), L("M6.3,13.2 A8.4,8.4 0 0 1 17.7,13.2", 2.5), F("M12,19.2 L9.7,16.8 A3.4,3.4 0 0 1 14.3,16.8 Z", 1.4) },   // Wi-Fi
        ['\uE72E'] = new[] { Box(5.2, 10.4, 13.6, 10.4, 2.8), L("M8.2,10.6 L8.2,7.4 A3.8,3.8 0 0 1 15.8,7.4 L15.8,10.6", 2.1) },   // lock
        ['\uE702'] = new[] { L("M6.9,7.5 L17,16.5 L12,20.9 L12,3.1 L17,7.5 L6.9,16.5", 2) },                                   // Bluetooth
        ['\uE708'] = new[] { F("M20,14.6 A8.7,8.7 0 1 1 9.4,4 A7.3,7.3 0 0 0 20,14.6 Z", 1) },                                 // Focus: moon
        ['\uE790'] = new[] { Dot(12, 12, 8.4, false, 2), F("M12,3.6 A8.4,8.4 0 0 1 12,20.4 Z") },                              // Dark Mode: half circle
        ['\uEC15'] = new[] { L("M7.6,15.6 L5.6,15.6 A2.6,2.6 0 0 1 3,13 L3,6.6 A2.6,2.6 0 0 1 5.6,4 L15.4,4 A2.6,2.6 0 0 1 18,6.6 L18,7", 2), Box(9.4, 9.4, 12.2, 10.4, 2.6) },   // Screen Mirroring
        ['\uE722'] = new[] { L("M3.4,8 L3.4,6.2 A2.8,2.8 0 0 1 6.2,3.4 L8,3.4 M16,3.4 L17.8,3.4 A2.8,2.8 0 0 1 20.6,6.2 L20.6,8 M20.6,16 L20.6,17.8 A2.8,2.8 0 0 1 17.8,20.6 L16,20.6 M8,20.6 L6.2,20.6 A2.8,2.8 0 0 1 3.4,17.8 L3.4,16", 2.1), Dot(12, 12, 3.6) },   // Screenshot
        ['\uE81D'] = new[] { Dot(12, 12, 8.8, false, 2), Dot(12, 12, 5.2) },                                                    // Record
        ['\uE709'] = new[] { F("M21.4,12 C21.4,11.1 20.3,10.6 19.2,10.6 L14.9,10.6 L10.2,3.8 L8.5,3.8 L10.6,10.6 L6.3,10.6 L4.6,8.5 L3.2,8.5 L4.2,12 L3.2,15.5 L4.6,15.5 L6.3,13.4 L10.6,13.4 L8.5,20.2 L10.2,20.2 L14.9,13.4 L19.2,13.4 C20.3,13.4 21.4,12.9 21.4,12 Z", 1) },   // Airplane
        ['\uEC3F'] = new[] { Dot(12, 12, 2.5), L("M8.1,15.9 A5.5,5.5 0 0 1 8.1,8.1 M15.9,8.1 A5.5,5.5 0 0 1 15.9,15.9 M5.1,18.9 A9.8,9.8 0 0 1 5.1,5.1 M18.9,5.1 A9.8,9.8 0 0 1 18.9,18.9", 2.1) },   // Hotspot
        ['\uE707'] = new[] { F("M20,4 L13.6,19.6 L11.4,12.6 L4.4,10.4 Z", 1.6) },                                               // Location
        ['\uEC8A'] = new[] { F("M18.6,16.2 A7.7,7.7 0 1 1 9,6.2 A6.6,6.6 0 0 0 18.6,16.2 Z", 1), F("M17,3 L18,5.6 L20.6,6.6 L18,7.6 L17,10.2 L16,7.6 L13.4,6.6 L16,5.6 Z", 0.6) },   // Night Light
        ['\uE706'] = Sun,                                                                                                        // brightness
        ['\uE74F'] = new[] { Speaker, L("M15.2,9.4 L20.4,14.6 M20.4,9.4 L15.2,14.6", 2.1) },                                    // muted
        ['\uE992'] = new[] { Speaker },
        ['\uE993'] = new[] { Speaker, Wave1 },
        ['\uE994'] = new[] { Speaker, Wave1, Wave2 },
        ['\uE995'] = new[] { Speaker, Wave1, Wave2, Wave3 },
        ['\uE767'] = new[] { Speaker, Wave1, Wave2 },
        ['\uE8D6'] = new[] { L("M9.2,17.2 L9.2,6.2 L19,4.2 L19,15.2", 2.1), Dot(6.7, 17.4, 2.7), Dot(16.5, 15.4, 2.7) },       // music
        ['\uE768'] = new[] { F("M7.4,4.8 L19,12 L7.4,19.2 Z", 2) },                                                             // play
        ['\uE769'] = new[] { Box(6, 4, 4.2, 16, 1.5), Box(13.8, 4, 4.2, 16, 1.5) },                                             // pause
        ['\uE892'] = new[] { F("M11.4,7 L4,12 L11.4,17 Z M20.4,7 L13,12 L20.4,17 Z", 1.6) },                                   // previous
        ['\uE893'] = new[] { F("M12.6,7 L20,12 L12.6,17 Z M3.6,7 L11,12 L3.6,17 Z", 1.6) },                                    // next
        ['\uE7C4'] = new[] { Box(9, 4.4, 12.6, 15.2, 3), Box(2.4, 5, 4, 3.6, 1.2), Box(2.4, 10.2, 4, 3.6, 1.2), Box(2.4, 15.4, 4, 3.6, 1.2) },   // Stage Manager
        ['\uE72C'] = new[] { L("M19.34,13.97 A7.6,7.6 0 1 1 17.09,6.35", 2.2), F("M19.6,3.6 L19.6,9.4 L13.8,9.4 Z", 1.4) },                                      // refresh
        ['\uE8A7'] = new[] { L("M10.4,5 L7,5 A3,3 0 0 0 4,8 L4,17 A3,3 0 0 0 7,20 L16,20 A3,3 0 0 0 19,17 L19,13.6", 2.1), L("M11.6,12.4 L18.4,5.6", 2.3), F("M14.6,4 L20,4 L20,9.4 Z", 1.4) },   // open in the browser
        ['\uE713'] = new[] { F("F0 M10.34,5.1 L10.5,2.52 L13.5,2.52 L13.66,5.1 L15.71,5.95 L17.64,4.23 L19.77,6.36 L18.05,8.29 L18.9,10.34 L21.48,10.5 L21.48,13.5 L18.9,13.66 L18.05,15.71 L19.77,17.64 L17.64,19.77 L15.71,18.05 L13.66,18.9 L13.5,21.48 L10.5,21.48 L10.34,18.9 L8.29,18.05 L6.36,19.77 L4.23,17.64 L5.95,15.71 L5.1,13.66 L2.52,13.5 L2.52,10.5 L5.1,10.34 L5.95,8.29 L4.23,6.36 L6.36,4.23 L8.29,5.95 Z M12,8.6 A3.4,3.4 0 1 0 12,15.4 A3.4,3.4 0 1 0 12,8.6 Z", 1.1) },   // settings
    };
}
