using System.Windows;
using System.Windows.Media;
using PearUI.MenuBar.ClaudeUsage;

namespace PearUI.MenuBar.Vpn;

/// <summary>A shield: solid while the VPN protects, hollow while it does not, dimmed while it is on its way, with two bars during a pause.</summary>
internal sealed class VpnMark : InkElement
{
    private static readonly Geometry Shield = Frozen("M12,2.2 L20,5.2 L20,11.2 C20,16.4 16.7,20.2 12,21.9 C7.3,20.2 4,16.4 4,11.2 L4,5.2 Z");
    private static readonly Geometry Bars = Frozen("M9.8,8.6 L9.8,14.6 M14.2,8.6 L14.2,14.6");

    private VpnState _state;
    private bool _paused;

    public VpnMark(double size) { Width = Height = size; VerticalAlignment = VerticalAlignment.Center; HorizontalAlignment = HorizontalAlignment.Center; }

    public void Show(VpnState state, bool paused)
    {
        if (state == _state && paused == _paused) return;
        (_state, _paused) = (state, paused);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool solid = _state == VpnState.Connected;
        var pen = new Pen(Ink, 1.9) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushTransform(new ScaleTransform(Width / 24, Height / 24));
        dc.PushOpacity(_state == VpnState.Unknown || VpnText.Coming(_state) ? 0.5 : 1);
        dc.DrawGeometry(solid ? Ink : null, pen, Shield);
        if (_paused && !solid) dc.DrawGeometry(null, pen, Bars);
        dc.Pop();
        dc.Pop();
    }

    private static Geometry Frozen(string path) { var g = Geometry.Parse(path); g.Freeze(); return g; }
}
