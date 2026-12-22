using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PearUI.Themes;

/// <summary>
/// The mouse wheel in everything that scrolls. WPF counts each notch from where the page was last drawn, so all notches that come before the next
/// drawing move it only once, and on a full page most of them were lost. Here they add up, a notch is as far as Windows is set to, and
/// a list at its end or a closed drop-down passes the wheel on to the page around it.
/// </summary>
internal static class Wheel
{
    private static readonly DependencyProperty GoingProperty = DependencyProperty.RegisterAttached("Going", typeof(double?), typeof(Wheel));
    private static readonly DependencyProperty RestProperty = DependencyProperty.RegisterAttached("Rest", typeof(double), typeof(Wheel));
    private static bool _on;

    private enum Unit { Pixels, Rows, Own }

    public static void TurnOn()
    {
        if (_on) return;
        _on = true;
        // These run before the controls' own handling.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnViewer));
        EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnCombo));
    }

    private static void OnViewer(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (e.Delta == 0 || viewer.TemplatedParent is TextBoxBase or PasswordBox) return;   // a text field knows when it has nothing to scroll
        if (UnitOf(viewer) == Unit.Own && CanMove(viewer, e.Delta)) return;   // its panel adds them up itself
        if (Move(viewer, e.Delta)) e.Handled = true;
    }

    /// <summary>A closed drop-down with the focus would change its choice while you scroll past it.</summary>
    private static void OnCombo(object sender, MouseWheelEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (combo.IsDropDownOpen) return;
        for (DependencyObject at = Parent(combo); at != null; at = Parent(at))
            if (at is ScrollViewer { ScrollableHeight: > 0 }) { Move(at, e.Delta); e.Handled = true; return; }
    }

    private static DependencyObject Parent(DependencyObject at) => at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);

    private static double By(ScrollViewer v, int delta) => WheelMath.Distance(delta, SystemParameters.WheelScrollLines, v.ViewportHeight);
    private static double? Going(ScrollViewer v) => (double?)v.GetValue(GoingProperty);
    private static bool CanMove(ScrollViewer v, int delta) => WheelMath.CanMove(v.VerticalOffset, Going(v), UnitOf(v) == Unit.Pixels ? By(v, delta) : -Math.Sign(delta), v.ScrollableHeight);

    /// <summary>What the viewer's offset counts: pixels, or the rows of a list. A panel of our own (Finder's tiles) has its own way.</summary>
    private static Unit UnitOf(ScrollViewer v)
    {
        if (!v.CanContentScroll) return Unit.Pixels;
        var inside = v.Content as DependencyObject;
        if (inside is ItemsPresenter && VisualTreeHelper.GetChildrenCount(inside) > 0) inside = VisualTreeHelper.GetChild(inside, 0);
        return inside switch
        {
            VirtualizingStackPanel p => ItemsControl.GetItemsOwner(p) is { } list && VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Pixel ? Unit.Pixels : Unit.Rows,
            StackPanel => Unit.Rows,
            IScrollInfo => Unit.Own,
            _ => Unit.Pixels,
        };
    }

    /// <summary>Moves the first one, from here outwards, that has more to show.</summary>
    private static bool Move(DependencyObject from, int delta)
    {
        for (var at = from; at != null; at = Parent(at))
            if (at is ScrollViewer v && v.TemplatedParent is not TextBoxBase && CanMove(v, delta))
            {
                switch (UnitOf(v))
                {
                    case Unit.Pixels: Scroll(v, By(v, delta)); break;
                    case Unit.Rows:
                        double rest = (double)v.GetValue(RestProperty);
                        Scroll(v, WheelMath.Rows(delta, SystemParameters.WheelScrollLines, v.ViewportHeight, ref rest));
                        v.SetValue(RestProperty, rest);
                        break;
                    default: if (delta > 0) v.LineUp(); else v.LineDown(); break;
                }
                return true;
            }
        return false;
    }

    /// <summary>Moves it by so many pixels (or rows), on top of what is still to be drawn.</summary>
    public static void Scroll(ScrollViewer v, double by) => To(v, WheelMath.Target(v.VerticalOffset, Going(v), by, v.ScrollableHeight));

    public static void To(ScrollViewer v, double offset)
    {
        bool waiting = Going(v) != null;
        v.SetValue(GoingProperty, (double?)offset);
        v.ScrollToVerticalOffset(offset);
        if (!waiting) v.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => v.ClearValue(GoingProperty));   // after the next drawing
    }
}
