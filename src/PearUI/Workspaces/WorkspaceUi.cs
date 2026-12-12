using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.ControlCenter;
using PearUI.Shell;

namespace PearUI.Workspaces;

/// <summary>The pieces the switcher, the editor and the settings share.</summary>
internal static class WorkspaceUi
{
    /// <summary>The rounded square with the icon of a workspace, like the icons of macOS System Settings. No colour: a plain desktop.</summary>
    public static Border Plate(string glyph, string color, double size)
    {
        var plate = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.27), VerticalAlignment = VerticalAlignment.Center };
        var icon = new GlassIcon { Text = glyph ?? WorkspaceLook.Plain, Size = Math.Round(size * 0.6) };
        if (Paint(color) is { } brush)
        {
            plate.Background = brush;
            icon.Foreground = Brushes.White;
        }
        else plate.SetResourceReference(Border.BackgroundProperty, "Brush.TileIcon");
        plate.Child = icon;
        return plate;
    }

    public static Border Plate(FocusMode m, double size) => Plate(m?.Glyph, m?.Color, size);

    public static Brush Paint(string color)
    {
        try
        {
            if (string.IsNullOrEmpty(color)) return null;
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    public static Border Row(UIElement child, Action click, double height = 40)
    {
        var row = new Border { Child = child, MinHeight = height, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) => click();
        return row;
    }

    /// <summary>A symbol that is a small button inside a row.</summary>
    public static Border Mark(string glyph, string tip, Action click, double opacity = 0.65)
    {
        var text = new TextBlock { Text = glyph, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        var mark = new Border { Child = text, Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = Brushes.Transparent, Opacity = opacity, Cursor = Cursors.Hand, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
        mark.MouseEnter += (_, _) => mark.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        mark.MouseLeave += (_, _) => mark.Background = Brushes.Transparent;
        mark.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return mark;
    }
}
