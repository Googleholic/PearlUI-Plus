using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>
/// What every menu bar asks Windows for every few seconds, asked once for all of them: the first bar to refresh reads it and the bars of the other
/// displays, which refresh right after it, get the same answer. UI thread only.
/// </summary>
internal static class StatusFeed
{
    private sealed class Shared<T>(Func<T> read)
    {
        private T _value;
        private long _at = long.MinValue;
        public T Value
        {
            get
            {
                if (_at == long.MinValue || Environment.TickCount64 - _at > 2000) { _value = read(); _at = Environment.TickCount64; }
                return _value;
            }
        }
        public void Forget() => _at = long.MinValue;
    }

    private static readonly Shared<(float Volume, bool Mute)> Sound = new(AudioVolume.GetVolumeAndMute);
    private static readonly Shared<bool> MicMuted = new(AudioVolume.GetMicMute);
    private static readonly Shared<List<string>> Mic = new(() => PrivacyUsage.InUse("microphone")), Camera = new(() => PrivacyUsage.InUse("webcam"));

    public static (float Volume, bool Mute) VolumeAndMute => SoundWatch.Working ? SoundWatch.Sound : Sound.Value;
    public static bool MicMute => SoundWatch.Working ? SoundWatch.MicMute : MicMuted.Value;
    public static List<string> MicUsers => Mic.Value;
    public static List<string> CameraUsers => Camera.Value;

    /// <summary>Read everything afresh next time: something was just changed here.</summary>
    public static void Forget() { Sound.Forget(); MicMuted.Forget(); Mic.Forget(); Camera.Forget(); }
}
