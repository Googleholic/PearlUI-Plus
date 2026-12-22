using PearUI.Core;
using PearUI.Native;

namespace PearUI.MenuBar;

/// <summary>
/// What every menu bar asks Windows for every few seconds, asked once for all of them: the first bar to refresh reads it and the bars of the other
/// displays, which refresh right after it, get the same answer. UI thread only.
/// </summary>
internal static class StatusFeed
{
    private sealed class Shared<T>(Func<T> read, int keepMs = 2000)
    {
        private T _value;
        private long _at = long.MinValue;
        public T Value
        {
            get
            {
                if (_at == long.MinValue || Environment.TickCount64 - _at > keepMs) { _value = read(); _at = Environment.TickCount64; }
                return _value;
            }
        }
        public void Forget() => _at = long.MinValue;
    }

    private static readonly Shared<(float Volume, bool Mute)> Sound = new(AudioVolume.GetVolumeAndMute);
    private static readonly Shared<bool> MicMuted = new(AudioVolume.GetMicMute);
    private static readonly Shared<List<string>> Mic = new(() => PrivacyUsage.InUse("microphone"), 10_000), Camera = new(() => PrivacyUsage.InUse("webcam"), 10_000);
    private static readonly Shared<bool> Quiet = new(SystemStatus.GetDoNotDisturb);
    private static readonly Shared<Dictionary<string, ExternalData>> Outside = new(() => MenuBarWindow.ExternalFiles.Read());
    private static readonly Shared<Task<NetworkInfo>> Network = new(() => Task.Run(SystemStatus.GetNetworkCached));   // Windows can take a while to answer

    private static readonly ChangeGate SongGate = new(TimeSpan.FromSeconds(30));
    private static Task<MediaInfo> _song;
    private static readonly List<RegistryWatcher> Consent = new();
    private static int _consentChanged;

    /// <summary>Before the bars listen to <see cref="SystemStatus.MediaChanged"/>: what they ask then has to be read afresh.</summary>
    public static void Start()
    {
        if (Consent.Count > 0) return;
        SystemStatus.MediaChanged += SongGate.Changed;
        // Windows notes here when an app starts or stops using them. The slower look finds those it doesn't note.
        foreach (string what in new[] { "microphone", "webcam" })
            Consent.Add(new RegistryWatcher(Microsoft.Win32.Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + what,
                () => Interlocked.Exchange(ref _consentChanged, 1)));
    }

    /// <summary>The song, asked again after the player said that something changed (or half a minute).</summary>
    public static Task<MediaInfo> MediaAsync()
    {
        if (_song == null || SongGate.ShouldRead(DateTime.UtcNow))
        {
            SongGate.Read(DateTime.UtcNow);
            _song = SystemStatus.GetMediaAsync();
        }
        return _song;
    }

    private static List<string> Users(Shared<List<string>> of)
    {
        if (Interlocked.Exchange(ref _consentChanged, 0) == 1) { Mic.Forget(); Camera.Forget(); }
        return of.Value;
    }

    public static bool DoNotDisturb => Quiet.Value;
    public static Dictionary<string, ExternalData> External => Outside.Value;
    public static Task<NetworkInfo> NetworkAsync() => Network.Value;

    public static (float Volume, bool Mute) VolumeAndMute => SoundWatch.Working ? SoundWatch.Sound : Sound.Value;
    public static bool MicMute => SoundWatch.Working ? SoundWatch.MicMute : MicMuted.Value;
    public static List<string> MicUsers => Users(Mic);
    public static List<string> CameraUsers => Users(Camera);

    /// <summary>Read everything afresh next time: something was just changed here.</summary>
    public static void Forget() { Sound.Forget(); MicMuted.Forget(); Mic.Forget(); Camera.Forget(); Quiet.Forget(); }
}
