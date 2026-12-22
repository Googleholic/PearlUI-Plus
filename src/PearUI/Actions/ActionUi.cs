using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;
using Side = System.Windows.Controls.Dock;

namespace PearUI.Actions;

/// <summary>The few pieces the small windows of this folder are made of, in the look of the Focus editor.</summary>
internal static class ActionUi
{
    /// <summary>Shows the window in the middle of the display the pointer is on, a fifth of the way down, like search.</summary>
    public static void ShowCentered(OverlayWindow w)
    {
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var b = screen.WorkingArea;
        double scale = Win32.GetScaleForScreen(screen);   // of the display it goes to, which can differ from the one it opened on
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Show();
        w.UpdateLayout();
        Win32.SetWindowPos(w.Handle, Win32.HWND_TOPMOST, b.Left + (b.Width - (int)(w.ActualWidth * scale)) / 2, b.Top + (int)(b.Height * 0.2), 0, 0, Win32.SWP_NOSIZE);
        w.Activate();
        Win32.ActivateWindow(w.Handle);
    }

    public static FrameworkElement Field(string hint, string text, out TextBox box)
    {
        var b = box = new TextBox { Text = text ?? "", FontSize = 14, BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(10, 0, 10, 0) };
        box.SetResourceReference(Control.ForegroundProperty, "Brush.Text");
        box.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Brush.Text");
        var placeholder = new TextBlock { Text = Loc.T(hint), FontSize = 14, Opacity = 0.45, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        void Look() => placeholder.Visibility = b.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Look();
        Look();
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(placeholder);
        var plate = new Border { Child = grid, Height = 34, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 2, 0, 2) };
        plate.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        System.Windows.Automation.AutomationProperties.SetName(box, Loc.T(hint));
        return plate;
    }

    /// <summary>The buttons at the foot of a window, the main one at the right.</summary>
    public static DockPanel Buttons(params (string Text, bool Accent, Action Click)[] right)
    {
        var row = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        foreach (var (text, accent, click) in right) Add(row, text, accent ? "AccentButton" : "FlatButton", Side.Right, click);
        return row;
    }

    public static Button Add(DockPanel row, string text, string style, Side side, Action click)
    {
        var b = new Button { Content = text, MinWidth = 76, Margin = new Thickness(side == Side.Right ? 8 : 0, 0, side == Side.Left ? 8 : 0, 0) };
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += (_, _) => click();
        DockPanel.SetDock(b, side);
        row.Children.Add(b);
        return b;
    }

    public static TextBlock Icon(string glyph, double size)
    {
        var t = new TextBlock { Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Icons");
        return t;
    }
}
