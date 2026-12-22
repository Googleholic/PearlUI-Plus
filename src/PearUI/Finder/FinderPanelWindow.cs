using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Finder;

/// <summary>An ordinary glass window beside Finder: its name at the top, a list on a solid plate, and a line of text with buttons at the bottom.</summary>
internal abstract class FinderPanelWindow : OverlayWindow
{
    protected const double Edge = 20;

    protected readonly StackPanel Top = new() { Margin = new Thickness(0, 0, 0, 12) };
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal };
    protected readonly Border Plate = new() { CornerRadius = new CornerRadius(12) };
    private readonly TextBlock _status = new() { FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) };

    /// <summary>Frosted glass that stays readable in the light theme.</summary>
    protected override Color GlassTint => ThemeManager.ReadableGlassTint;

    protected FinderPanelWindow(string title, double width, double height) : base(SurfaceKind.Popup, noActivate: false)
    {
        Title = title;
        Width = width;
        Height = height;
        Topmost = false;        // an ordinary window, not an overlay
        ShowInTaskbar = true;
        ToolWindow = false;
        OwnAppWindow.Track(this, title);   // so it can be found again from the Dock and Alt+Tab
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var head = new Grid { Height = 48 };
        head.Children.Add(new TextBlock { Text = Loc.T(title), FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var lights = new StackPanel();
        GlassChrome.AddCaptionButtons(lights, this);
        head.Children.Add(lights);

        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(Buttons, System.Windows.Controls.Dock.Right);
        bottom.Children.Add(Buttons);
        bottom.Children.Add(_status);

        var body = new DockPanel { Margin = new Thickness(Edge, 0, Edge, 18) };
        DockPanel.SetDock(Top, System.Windows.Controls.Dock.Top);
        DockPanel.SetDock(bottom, System.Windows.Controls.Dock.Bottom);
        body.Children.Add(Top);
        body.Children.Add(bottom);
        body.Children.Add(Plate);

        var root = new DockPanel { Background = Brushes.Transparent };
        if (Loc.Current == "he") root.FlowDirection = FlowDirection.RightToLeft;
        DockPanel.SetDock(head, System.Windows.Controls.Dock.Top);
        root.Children.Add(head);
        root.Children.Add(body);
        Content = root;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.OriginalSource is not DependencyObject source || IsControl(source)) return;
            try { DragMove(); } catch { }
        };
        // As solid as Finder itself: names are hard to read over glass with bright photos behind it.
        void Paint() => Plate.Background = new SolidColorBrush(ThemeManager.IsDark ? Color.FromArgb(0xF0, 0x1C, 0x1C, 0x20) : Color.FromArgb(0xF0, 0xFC, 0xFC, 0xFD));
        Paint();
        ThemeManager.ThemeChanged += Paint;
        Closed += (_, _) => ThemeManager.ThemeChanged -= Paint;
    }

    /// <summary>True when the click landed on something clickable, which must not start a window drag.</summary>
    private static bool IsControl(DependencyObject d)
    {
        while (d != null)
        {
            if (d is ListBox or ButtonBase or ScrollBar || (d as FrameworkElement)?.Tag as string == "nodrag") return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    protected void Say(string text) => _status.Text = text ?? "";

    /// <summary>To the front, out of the Dock when it is there.</summary>
    protected void Present()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowControls.WindowAnimator.Restore(Handle, activate: true);
        else OwnAppWindow.BringForward(this);
    }

    protected Button AddButton(string text, Action click, bool accent = false)
    {
        var b = new Button { Content = Loc.T(text), Style = (Style)Application.Current.FindResource(accent ? "AccentButton" : "FlatButton"), Margin = new Thickness(8, 0, 0, 0) };
        b.Click += (_, _) => click();
        Buttons.Children.Add(b);
        return b;
    }
}
