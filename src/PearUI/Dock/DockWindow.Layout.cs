using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PearUI.Core;
using PearUI.Native;
using PearUI.Shell;

namespace PearUI.Dock;

/// <summary>Where everything in the Dock goes: sizes, magnification, the name over an icon and the plate behind them.</summary>
public partial class DockWindow
{
    // ===================== layout & magnification =====================
    private void StartRendering(double forSeconds = 0)
    {
        var until = DateTime.UtcNow.AddSeconds(forSeconds);
        if (forSeconds > 0 && until > _animateUntil) _animateUntil = until;   // a short one never cuts a longer one off
        if (_rendering || Handle == IntPtr.Zero) return;   // no window: closed
        _rendering = true;
        _lastFrameTicks = 0;
        CompositionTarget.Rendering += OnRender;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRender;
    }

    private long _lastFrameTicks;
    private double _frameSeconds = 1 / 60.0;

    private void OnRender(object sender, EventArgs e)
    {
        // The icons ease toward their size by an amount of time, not "per frame", so the magnification feels the same on any display.
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        _frameSeconds = _lastFrameTicks == 0 ? 1 / 60.0 : Math.Clamp((now - _lastFrameTicks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.001, 0.05);
        _lastFrameTicks = now;
        bool settled = Layout(true);
        // A pointer resting on the Dock needs no more frames either: the next move starts them again.
        bool still = !_mouseInside || (DateTime.UtcNow - _lastInside).TotalMilliseconds > 250;
        if (settled && still && DateTime.UtcNow > _animateUntil) StopRendering();
    }

    /// <summary>Positions everything. Returns true when all icons reached their target size.</summary>
    private bool Layout(bool animate)
    {
        if (_items.Count == 0) return true;
        double W = _screen.Bounds.Width / _scale;
        double H = WindowHeightDip;
        double b = IconSize, gap = Gap, mag = MagSize;
        const double sepW = 1;

        // Equilibrium macOS-style magnification: solve the expanded icon centers over 3 fast passes
        // so the icon directly under the pointer always hits 100% peak magnification even near the edges.
        double GapFor(double size) => gap + Math.Max(0, size - b) * 0.06;

        var targets = new double[_items.Count];
        var refCenter = new double[_items.Count];
        for (int i = 0; i < _items.Count; i++) targets[i] = _items[i].Kind == Kind.Separator ? sepW : b;

        const double range = 3.1; // macOS-style wave span in base icon widths
        int passes = (_mouseInside && mag > b && _dragKey == null) ? 3 : 1;
        for (int pass = 0; pass < passes; pass++)
        {
            double span = Pad * 2;
            for (int i = 0; i < _items.Count; i++)
                span += targets[i] + (_items[i].Kind == Kind.Separator ? gap : GapFor(targets[i]));
            span -= _items[^1].Kind == Kind.Separator ? gap : GapFor(targets[^1]);

            double rx = (W - span) / 2 + Pad;
            for (int i = 0; i < _items.Count; i++)
            {
                double w = targets[i];
                refCenter[i] = rx + w / 2;
                rx += w + (_items[i].Kind == Kind.Separator ? gap : GapFor(w));
            }

            if (!(_mouseInside && mag > b && _dragKey == null)) break;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Kind == Kind.Separator) continue;
                double d = Math.Abs(_mouseX - refCenter[i]) / (b + gap);
                if (d < range)
                {
                    double bell = (Math.Cos(Math.PI * d / range) + 1) * 0.5;
                    targets[i] = b + (mag - b) * Math.Pow(bell, 1.15);
                }
                else targets[i] = b;
            }
        }

        bool settled = true;
        double smoothTime = _mouseInside ? 0.032 : 0.055; // crisp tracking while hovering, soft settle on leave
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Kind == Kind.Separator) continue;
            double target = targets[i];
            if (animate)
            {
                // Critically damped spring: starts and stops smoothly (no sudden first-frame jump) yet reacts fast.
                double omega = 2 / smoothTime, k = omega * _frameSeconds;
                double decay = 1 / (1 + k + 0.48 * k * k + 0.235 * k * k * k);
                double change = it.Size - target;
                double temp = (it.Velocity + omega * change) * _frameSeconds;
                it.Velocity = (it.Velocity - omega * temp) * decay;
                double next = target + (change + temp) * decay;
                if (Math.Abs(target - next) < 0.08 && Math.Abs(it.Velocity) < 0.6) { next = target; it.Velocity = 0; }
                else settled = false;
                it.Size = next;
            }
            else { it.Size = target; it.Velocity = 0; }
        }

        double total = Pad * 2;
        foreach (var it in _items) total += (it.Kind == Kind.Separator ? sepW + gap : it.Size + GapFor(it.Size));
        total -= _items[^1].Kind == Kind.Separator ? gap : GapFor(_items[^1].Size);
        double x0 = (W - total) / 2; // not rounded: rounding makes the whole row step sideways while icons grow
        double plateBottom = H - BottomMargin;
        double plateTop = plateBottom - PlateHeight;

        Canvas.SetLeft(Plate, x0);
        Canvas.SetTop(Plate, plateTop);
        Plate.Width = total;
        Plate.Height = PlateHeight;
        // With real blur the radius must match what DWM can clip (see DockBackdropWindow);
        // the see-through fallback is drawn entirely by WPF and can be rounder.
        double radius = ConfiguredRadius < 0
            ? (_backdrop != null ? DockBackdropWindow.PlateRadius : Math.Min(18, PlateHeight * 0.3))
            : Math.Min(ConfiguredRadius, PlateHeight / 2);   // never more than a capsule
        if (LiquidGlass.GetRadius(Plate) > 0)
        {
            if (ConfiguredRadius < 0) radius = Math.Min(24, PlateHeight * 0.36);
            LiquidGlass.SetRadius(Plate, Math.Max(radius, 1));
        }
        Plate.CornerRadius = new CornerRadius(radius);

        double zoneTop = plateBottom - (mag + Pad * 2 + DotSpace) - 8;
        Canvas.SetLeft(HoverZone, x0 - 24);
        Canvas.SetTop(HoverZone, zoneTop);
        HoverZone.Width = total + 48;
        HoverZone.Height = H - zoneTop;

        bool slideReorder = _dragKey != null || DateTime.UtcNow < _slideUntil;
        double x = x0 + Pad;
        Item hovered = null;
        foreach (var it in _items)
        {
            if (it.Kind == Kind.Separator)
            {
                var line = it.View.Line;
                line.Height = PlateHeight - 18;
                Canvas.SetLeft(line, x);
                Canvas.SetTop(line, plateTop + 9);
                x += sepW + gap;
                continue;
            }
            double s = it.Size;
            double itemGap = GapFor(s);
            it.X = x;
            it.Top = plateBottom - Pad - DotSpace - s;
            var v = it.View;
            v.Root.Width = s;
            v.Root.Height = s;

            // Lock directly to slot during magnification (zero lag/overlap like macOS); slide with spring only during drag-reorder.
            double shownX = x;
            bool isDragged = _dragKey != null && _dragKey == it.Key;
            if (isDragged)
            {
                shownX = Math.Clamp(_dragPointerX - _dragGrab, x0 + Pad, Math.Max(x0 + Pad, x0 + total - Pad - s));
                it.ShownX = shownX;
                it.SlideV = 0;
                settled = false;
            }
            else if (!slideReorder || double.IsNaN(it.ShownX) || !animate) { it.ShownX = shownX = x; it.SlideV = 0; }
            else
            {
                const double slideTime = 0.085;
                double omega = 2 / slideTime, k = omega * _frameSeconds;
                double decay = 1 / (1 + k + 0.48 * k * k + 0.235 * k * k * k);
                double change = it.ShownX - x;
                double temp = (it.SlideV + omega * change) * _frameSeconds;
                it.SlideV = (it.SlideV - omega * temp) * decay;
                double next = x + (change + temp) * decay;
                if (Math.Abs(x - next) < 0.2 && Math.Abs(it.SlideV) < 1) { next = x; it.SlideV = 0; }
                else settled = false;
                it.ShownX = shownX = next;
            }
            Panel.SetZIndex(v.Root, isDragged ? 500 : (int)Math.Round(s));
            Canvas.SetLeft(v.Root, shownX);
            Canvas.SetTop(v.Root, isDragged ? it.Top - 8 : it.Top);
            Canvas.SetLeft(v.Dot, shownX + s / 2 - 1.5);
            Canvas.SetTop(v.Dot, plateBottom - Pad - 1);
            if (_dragKey == null && _mouseInside && _mouseX >= x - itemGap / 2 && _mouseX < x + s + itemGap / 2) hovered = it;
            x += s + itemGap;
        }

        UpdateTooltip(hovered);
        UpdateBackdrop(x0, plateTop, total, PlateHeight);
        return settled;
    }

    private void UpdateTooltip(Item hovered)
    {
        if (!ReferenceEquals(hovered, _hovered)) { _hovered = hovered; _hoverSince = DateTime.UtcNow; }
        if (hovered == null || _menuOpen || (_preview != null && _previewFor?.Key == hovered.Key))
        {
            NameTip.Visibility = Visibility.Collapsed;
            return;
        }
        NameTipText.Text = hovered.Kind is Kind.AllApps or Kind.MissionControl or Kind.Downloads or Kind.Trash ? Loc.T(hovered.Name) : hovered.Name;
        if (_dropHot != null && _dropHot == hovered) UpdateTooltipFor(hovered); // "Move to Recycle Bin" etc.
        NameTip.Visibility = Visibility.Visible;
        NameTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var sz = NameTip.DesiredSize;
        Canvas.SetLeft(NameTip, Math.Round(hovered.X + hovered.Size / 2 - sz.Width / 2));
        Canvas.SetTop(NameTip, Math.Round(hovered.Top - sz.Height - 8));
    }

    private void UpdateBackdrop(double x, double y, double w, double h)
    {
        if (LiquidGlass.GetRadius(Plate) > 0)
        {
            // Slid away: no glass at all, so a hidden Dock costs nothing.
            Plate.Visibility = Offset >= ConcealOffset - 1 ? Visibility.Hidden : Visibility.Visible;
            LiquidGlass.Refresh(Handle);
        }
        if (_backdrop == null || _backdrop.Handle == IntPtr.Zero) return;
        bool show = !_fullScreenHidden && IsVisible;
        double offset = Offset;
        double inset = DockBackdropWindow.Inset;
        int px = _winLeftPx + (int)Math.Round((x + inset) * _scale);
        int py = _winTopPx + (int)Math.Round((y + inset + offset) * _scale);
        int pw = (int)Math.Round((w - inset * 2) * _scale);
        int ph = (int)Math.Round((h - inset * 2) * _scale);
        // Hide the blur when the dock is (almost) fully slid away.
        if (offset >= ConcealOffset - 1) show = false;

        if (!show)
        {
            if (_backdrop.IsVisible) _backdrop.Visibility = Visibility.Hidden;
            return;
        }
        if (!_backdrop.IsVisible) _backdrop.Visibility = Visibility.Visible;
        Win32.SetWindowPos(_backdrop.Handle, IntPtr.Zero, px, py, pw, ph,
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }
}
