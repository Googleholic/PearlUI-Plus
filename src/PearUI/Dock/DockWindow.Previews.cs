using System.Windows.Input;
using PearUI.Core;

namespace PearUI.Dock;

/// <summary>The previews of an app's windows, over its icon.</summary>
public partial class DockWindow
{
    // ===================== window previews =====================
    private void PreviewTick()
    {
        var h = _hovered;
        bool overPopup = _preview != null && _preview.IsMouseOver;
        if (overPopup) { _lastInside = DateTime.UtcNow; _previewLeftAt = DateTime.UtcNow; return; }

        bool wants = h?.Running != null && h.Running.Windows.Count > 0 && h.Kind == Kind.App && !_menuOpen && Mouse.LeftButton != MouseButtonState.Pressed;
        if (wants)
        {
            _previewLeftAt = DateTime.UtcNow;
            if (_preview != null && _previewFor?.Key == h.Key) return;
            double delay = _preview != null ? 120 : 450;
            if ((DateTime.UtcNow - _hoverSince).TotalMilliseconds >= delay) ShowPreview(h);
        }
        else if (_preview != null && (DateTime.UtcNow - _previewLeftAt).TotalMilliseconds > 300) ClosePreview();
    }

    private void ShowPreview(Item it)
    {
        ClosePreview();
        try
        {
            var p = new WindowPreviewPopup(it.Running, it.Name, Handle);
            p.Closed += (_, _) => { if (ReferenceEquals(_preview, p)) { _preview = null; _previewFor = null; _lastInside = DateTime.UtcNow; StartRendering(0.1); } };
            _preview = p;
            _previewFor = it;
            int cx = _winLeftPx + (int)Math.Round((it.X + it.Size / 2) * _scale);
            int bottom = _winTopPx + (int)Math.Round((it.Top - Pad - 10 + Offset) * _scale);
            p.ShowAbove(cx, bottom, _screen);
            StartRendering(0.1);   // the name tip gives way to the preview
        }
        catch { ClosePreview(); }
    }

    private void ClosePreview()
    {
        var p = _preview;
        _preview = null;
        _previewFor = null;
        if (p != null && IsVisible) StartRendering(0.1);   // the name tip comes back
        try { p?.Close(); } catch (Exception quiet) { ErrorLog.Note(quiet); }
    }
}
