using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.AllApps;

/// <summary>
/// All Apps as a panel of liquid glass in the middle of the screen, as in macOS 26. The window is only as large as the panel: a see-through
/// window over a whole large display is slow to draw. A click outside takes the focus away, which closes it.
/// </summary>
public sealed partial class AllAppsWindow
{
    private double Head => IsLiquid ? 74 : 100;   // the search field's row
    private double Foot => IsLiquid ? 44 : 60;    // the page dots' row

    private static (double W, double H) PanelSize(double screenW, double screenH)
    {
        double h = Math.Clamp(screenH * 0.7, Math.Min(460, screenH * 0.9), 880);
        return (Math.Min(Math.Round(h * 1.32), Math.Round(screenW * 0.92)), Math.Round(h));
    }

    /// <summary>On glass a colour of the theme (it can be light or dark); on the blurred wallpaper the white it already has.</summary>
    private void Paint(FrameworkElement el, DependencyProperty property, string key)
    {
        if (IsLiquid) el.SetResourceReference(property, key);
    }

    private void Ink(TextBlock text, double opacity = 1)
    {
        if (!IsLiquid) return;
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        text.Opacity = opacity;
    }

    private static bool IsCut(TextBlock text)
    {
        var whole = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
        whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return whole.DesiredSize.Width > text.ActualWidth + 0.5;
    }

    private void Hover(Border tile)
    {
        if (IsLiquid) tile.SetResourceReference(Border.BackgroundProperty, "Brush.Hover");
        else tile.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    }

    private void OpenPanel(System.Drawing.Rectangle area, double scale)
    {
        var (w, h) = PanelSize(area.Width / scale, area.Height / scale);
        Width = w;
        Height = h;
        ComputeGrid(w, h);
        if (BuildKey() != _builtKey) Rebuild();
        else ResetToFirstPage();

        StopSnap();
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;   // the glass behind follows the window's opacity
        Scale(null, 0.96, 0);
        Show();
        int pw = (int)Math.Round(w * scale), ph = (int)Math.Round(h * scale);
        PlacePx(area.Left + (area.Width - pw) / 2, area.Top + (area.Height - ph) / 2, pw, ph);
        Activate();
        Win32.ActivateWindow(Handle);
        _search.Focus();
        Keyboard.Focus(_search);

        Motion.OnNextFrame(() =>
        {
            if (_closing) return;
            var ease = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            Scale(ease, 1, 210);
        });
        LoadIconsInBackground();
    }

    private void ClosePanel()
    {
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease };
        fade.Completed += (_, _) => { if (_closing) Hide(); };
        BeginAnimation(OpacityProperty, fade);
        Scale(ease, 0.98, 120);
    }

    /// <summary>Scales what stands on the glass, at once (0 ms) or animated.</summary>
    private void Scale(IEasingFunction ease, double to, int ms)
    {
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            _zoom.BeginAnimation(p, ms == 0 ? null : new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
            if (ms == 0) _zoom.SetValue(p, to);
        }
    }
}
