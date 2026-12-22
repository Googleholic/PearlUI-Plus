using System.Windows.Media;
using PearUI.Native;
using PearUI.Shell;
using PearUI.Themes;

namespace PearUI.Dock;

/// <summary>
/// A click-through, non-layered window that only provides the frosted glass behind the dock plate.
/// It is clipped to exactly the plate's rounded rectangle; the plate's anti-aliased border is drawn on top.
/// </summary>
internal sealed class DockBackdropWindow : OverlayWindow
{
    public DockBackdropWindow() : base(SurfaceKind.Bar, noActivate: true, useChrome: false)
    {
        WrapContent = false;
        Width = 10;
        Height = 10;
        Title = "PearUI Dock Backdrop";
        SourceInitialized += (_, _) => Win32.AddExStyle(Handle, Win32.WS_EX_TRANSPARENT);
    }

    protected override Color GlassTint => ThemeManager.DockTint;

    /// <summary>
    /// Acrylic ignores SetWindowRgn, but it IS clipped by DWM's native rounded corners (8 DIP).
    /// The Dock plate uses a 12 DIP radius and this window is inset 1 DIP, which keeps the blur's
    /// corner arc inside the plate's arc: (12 - 8 - 1)·√2 + 8 ≈ 12.2 ≤ 12 + border.
    /// </summary>
    protected override void ApplyGlass()
    {
        base.ApplyGlass();
        Backdrop.SetCorners(Handle, round: true, border: null);
    }

    public const double PlateRadius = 14;
    public const double Inset = 2;

}
