using PearUI.Core;

namespace PearUI.Shell;

/// <summary>
/// A volume slider whose speaker is the mute switch, as used for the PC and for each app. Muted shows as all the way down; sliding all the
/// way down mutes. Either way the volume from before is kept, and a click on the speaker brings it back.
/// </summary>
internal sealed class SoundSlider
{
    private const double Fallback = 25;   // unmuting a volume that was already at nothing: something to hear

    private readonly PillSlider _slider;
    private readonly Func<float> _volume;      // 0..1, below 0: no device
    private readonly Action<float, bool> _setVolume;   // the volume, and whether to unmute
    private readonly Func<bool> _muted;
    private readonly Action<bool> _setMuted;
    private double _before;                    // the last volume before it went down

    public SoundSlider(PillSlider slider, Func<float> volume, Action<float, bool> setVolume, Func<bool> muted, Action<bool> setMuted)
    {
        _slider = slider;
        (_volume, _setVolume, _muted, _setMuted) = (volume, setVolume, muted, setMuted);
        slider.IconTip = Loc.T("Mute");
        slider.DragStarted += (_, _) => { if (slider.Value >= 0.5) _before = slider.Value; };
        slider.UserChanged += (_, v) => Changed(v);
        slider.IconClicked += (_, _) => Toggle();
        Refresh();
    }

    /// <summary>Shows the volume as it is now, unless it is being dragged.</summary>
    public void Refresh()
    {
        if (_slider.IsMouseCaptured) return;
        float v = _volume();
        _slider.IsEnabled = v >= 0;
        Show(_muted() ? 0 : Math.Round(Math.Max(v, 0) * 100));
    }

    private void Changed(double v)
    {
        if (v >= 0.5) _setVolume((float)(v / 100), true);
        else
        {
            _setMuted(true);
            if (_before >= 0.5) _setVolume((float)(_before / 100), false);
        }
        _slider.Glyph = Icon(v);
    }

    private void Toggle()
    {
        // What is shown is what was just set: asked straight away, Windows can still give the old answer.
        double v = Math.Round(Math.Max(_volume(), 0) * 100);
        if (!_muted() && v >= 0.5) { _before = v; _setMuted(true); Show(0); return; }
        if (v < 0.5) _setVolume((float)((v = _before >= 0.5 ? _before : Fallback) / 100), true);
        _setMuted(false);
        Show(v);
    }

    private void Show(double v)
    {
        _slider.Value = v;
        _slider.Glyph = Icon(v);
    }

    private static string Icon(double v) => v < 0.5 ? "" : v < 34 ? "" : v < 67 ? "" : "";
}
