using System.Windows;
using System.Windows.Media;
using PearUI.Core;
using Microsoft.Win32;

namespace PearUI.Themes;

/// <summary>
/// Owns the color palette. Every control binds with DynamicResource so switching
/// light/dark/accent at runtime updates the whole UI instantly.
/// </summary>
public static class ThemeManager
{
    public static bool IsDark { get; private set; }
    public static Color Accent { get; private set; } = Color.FromRgb(0x0A, 0x84, 0xFF);

    // Tints laid over the acrylic blur (alpha = how much of the color covers the blurred background).
    // Kept light so the desktop really shows through, like macOS vibrancy.
    public static Color BarTint => IsDark ? Color.FromArgb(0x70, 0x1A, 0x1A, 0x1C) : Color.FromArgb(0x60, 0xF2, 0xF2, 0xF5);
    /// <summary>
    /// Tint for frosted windows that hold a lot of text (Settings, About This PC, the welcome tour). Dark theme: the usual light touch.
    /// Light theme: a light white (about 28 %), so dark text stays readable whatever wallpaper is behind the blur.
    /// </summary>
    public static Color ReadableGlassTint => IsDark ? Color.FromArgb(0x58, 0x22, 0x22, 0x26) : Color.FromArgb(0x48, 0xF7, 0xF7, 0xF9);
    public static Color PopupTint => IsDark ? Color.FromArgb(0x58, 0x22, 0x22, 0x26) : Color.FromArgb(0x58, 0xF6, 0xF6, 0xF8);
    public static Color DockTint => IsDark ? Color.FromArgb(0xA8, 0x10, 0x10, 0x16) : Color.FromArgb(0x92, 0xF3, 0xF4, 0xF8);
    public static Color FullscreenTint => IsDark ? Color.FromArgb(0x58, 0x10, 0x10, 0x16) : Color.FromArgb(0x48, 0x20, 0x22, 0x2A);
    public static Color PopupBorderColor => IsDark ? Color.FromRgb(0x55, 0x55, 0x5A) : Color.FromRgb(0xC4, 0xC4, 0xC8);

    public static event Action ThemeChanged;

    private static readonly Dictionary<string, Color> AccentPresets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Blue"] = Color.FromRgb(0x0A, 0x84, 0xFF),
        ["Purple"] = Color.FromRgb(0xA0, 0x5A, 0xE0),
        ["Pink"] = Color.FromRgb(0xF0, 0x4F, 0x9A),
        ["Red"] = Color.FromRgb(0xF0, 0x44, 0x3A),
        ["Orange"] = Color.FromRgb(0xF7, 0x82, 0x1B),
        ["Yellow"] = Color.FromRgb(0xF5, 0xB4, 0x00),
        ["Green"] = Color.FromRgb(0x34, 0xB8, 0x4A),
        ["Graphite"] = Color.FromRgb(0x8C, 0x8C, 0x8C),
    };

    public static IEnumerable<string> AccentNames => new[] { "System" }.Concat(AccentPresets.Keys);

    /// <summary>The named accent colors (for color pickers).</summary>
    public static IReadOnlyList<(string Name, Color Color)> AccentChoices =>
        AccentPresets.Select(p => (p.Key, p.Value)).ToList();

    public static void Initialize()
    {
        Wheel.TurnOn();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(force: true));   // Windows may have reset our windows' look too
        };
        Apply();
    }

    private static (bool Dark, Color Accent, bool Blur, bool Liquid)? _applied;

    /// <summary>
    /// Sets the colours for the current settings. Every saved setting comes through here, and passing on a theme redraws every window,
    /// so nothing happens when the look is still the same.
    /// </summary>
    public static void Apply() => Apply(force: false);

    private static void Apply(bool force)
    {
        var s = SettingsStore.Current;
        IsDark = s.Theme switch
        {
            "Dark" => true,
            "Light" => false,
            _ => SystemStatus.IsSystemDark(),
        };
        Accent = AccentPresets.TryGetValue(s.Accent ?? "", out var c) ? c : SystemStatus.GetSystemAccent() ?? AccentPresets["Blue"];

        bool blur = Native.Backdrop.BlurAvailable;
        var look = (IsDark, Accent, blur, Shell.LiquidGlass.Available);
        if (!force && _applied == look) return;
        _applied = look;
        var r = Application.Current.Resources;

        Color text = IsDark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F);
        Color secondary = IsDark ? Color.FromArgb(0x99, 0xEB, 0xEB, 0xF5) : Color.FromArgb(0x8C, 0x3C, 0x3C, 0x43);

        Set(r, "Brush.Text", text);
        Set(r, "Brush.GlassText", text);   // the same, for tooltips: the clear menu bar has its own Brush.Text
        Set(r, "Brush.SecondaryText", secondary);
        Set(r, "Brush.Accent", Accent);
        Set(r, "Brush.AccentText", Colors.White);

        // Glass surfaces: the blur + tint come from DWM, WPF only adds a whisper of color.
        Set(r, "Brush.BarGlass", Color.FromArgb(0x00, 0, 0, 0));
        Set(r, "Brush.PopupGlass", Color.FromArgb(0x00, 0, 0, 0));
        Set(r, "Brush.FullscreenGlass", Color.FromArgb(0x00, 0, 0, 0));
        // Fallback surfaces (no blur available): see-through, not opaque.
        Set(r, "Brush.BarBackground", IsDark ? Color.FromArgb(0xC8, 0x1C, 0x1C, 0x1E) : Color.FromArgb(0xC0, 0xF2, 0xF2, 0xF4));
        Set(r, "Brush.PopupBackground", IsDark ? Color.FromArgb(0xE6, 0x26, 0x26, 0x29) : Color.FromArgb(0xE6, 0xF5, 0xF5, 0xF7));
        Set(r, "Brush.FullscreenBackground", Color.FromArgb(0xC8, 0x14, 0x14, 0x1A));
        // Context menus have no blur, keep them nearly opaque.
        Set(r, "Brush.Menu", IsDark ? Color.FromArgb(0xF5, 0x2B, 0x2B, 0x2D) : Color.FromArgb(0xF7, 0xF7, 0xF7, 0xF7));
        Set(r, "Brush.PopupBorder", IsDark ? Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x30, 0x00, 0x00, 0x00));
        Set(r, "Brush.Separator", IsDark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
        Set(r, "Brush.Hover", IsDark ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
        Set(r, "Brush.Pressed", IsDark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2C, 0x00, 0x00, 0x00));
        Set(r, "Brush.Tile", IsDark ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        Set(r, "Brush.TileIcon", IsDark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00));
        Set(r, "Brush.Field", IsDark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        Set(r, "Brush.Track", IsDark ? Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0x00, 0x00, 0x00));
        Set(r, "Brush.SliderTrack", IsDark ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
        Set(r, "Brush.SliderEdge", IsDark ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        Set(r, "Brush.Window", IsDark ? Color.FromRgb(0x1E, 0x1E, 0x20) : Color.FromRgb(0xF2, 0xF2, 0xF4));
        Set(r, "Brush.Card", IsDark ? Color.FromRgb(0x2A, 0x2A, 0x2D) : Colors.White);
        // A faint lift on frosted-glass windows (Settings, About This PC): the blur shows through.
        Set(r, "Brush.GlassCard", IsDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        Set(r, "Brush.Sidebar", IsDark ? Color.FromRgb(0x26, 0x26, 0x28) : Color.FromRgb(0xE8, 0xE8, 0xEB));

        // Liquid glass (menus, popups, Control Center cards): next to nothing over the glass, which has its own tint and rim. Without it these are the surface.
        bool liquid = Shell.LiquidGlass.Available;
        byte fill = liquid ? (byte)0x02 : (byte)0xF2;   // the glass has its own tint; not 0, or clicks would fall through
        r["Brush.LiquidFill"] = Gradient(new Point(0, 0), new Point(0.35, 1),
            (IsDark ? Color.FromArgb(fill, 0x3C, 0x3E, 0x48) : Color.FromArgb(fill, 0xFF, 0xFF, 0xFF), 0),
            (IsDark ? Color.FromArgb(fill, 0x22, 0x23, 0x2A) : Color.FromArgb(fill, 0xF4, 0xF5, 0xF9), 0.45),
            (IsDark ? Color.FromArgb(fill, 0x18, 0x19, 0x1F) : Color.FromArgb(fill, 0xEC, 0xEE, 0xF4), 1));
        // The rim: light catches the top left and, weaker, the bottom right.
        r["Brush.LiquidRim"] = Gradient(new Point(0, 0), new Point(1, 1),
            (Color.FromArgb((byte)(liquid ? 0 : IsDark ? 0x8C : 0xFF), 0xFF, 0xFF, 0xFF), 0),
            (Color.FromArgb((byte)(liquid ? 0 : IsDark ? 0x1C : 0x70), 0xFF, 0xFF, 0xFF), 0.5),
            (Color.FromArgb((byte)(liquid ? 0 : IsDark ? 0x5C : 0xD0), 0xFF, 0xFF, 0xFF), 1));

        // Dock plate: drawn by WPF on top of a separate blurred window.
        Set(r, "Brush.DockPlate", blur
            ? (IsDark ? Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF))
            : (IsDark ? Color.FromArgb(0xD2, 0x1B, 0x1B, 0x21) : Color.FromArgb(0xDA, 0xF1, 0xF2, 0xF6)));
        // The Dock plate when the user picked a corner radius: PearUI draws the glass itself, because Windows' blur cannot take that
        // shape. The same light tint the Settings window has over its blur, with a faint sheen from the top, so it reads as glass.
        var glass = new LinearGradientBrush(
            IsDark ? Color.FromArgb(0xA0, 0x34, 0x34, 0x3C) : Color.FromArgb(0xB4, 0xFC, 0xFC, 0xFE),
            IsDark ? Color.FromArgb(0xA8, 0x1E, 0x1E, 0x24) : Color.FromArgb(0xA8, 0xEC, 0xED, 0xF3),
            new Point(0.5, 0), new Point(0.5, 1));
        glass.Freeze();
        r["Brush.DockPlateGlass"] = glass;
        Set(r, "Brush.DockBorder", IsDark ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC4, 0xFF, 0xFF, 0xFF));
        Set(r, "Brush.DockIndicator", IsDark ? Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xA0, 0x00, 0x00, 0x00));
        Set(r, "Brush.Tooltip", IsDark ? Color.FromArgb(0xF0, 0x3A, 0x3A, 0x3C) : Color.FromArgb(0xF0, 0xEC, 0xEC, 0xEC));

        ThemeChanged?.Invoke();
    }

    private static LinearGradientBrush Gradient(Point from, Point to, params (Color Color, double At)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = from, EndPoint = to };
        foreach (var s in stops) b.GradientStops.Add(new GradientStop(s.Color, s.At));
        b.Freeze();
        return b;
    }

    private static void Set(ResourceDictionary r, string key, Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        r[key] = b;
    }
}
