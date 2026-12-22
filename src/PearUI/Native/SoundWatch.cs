using System.Runtime.InteropServices;
using PearUI.Core;

namespace PearUI.Native;

/// <summary>
/// The volume, whether it is muted and whether every microphone is, kept up to date by Windows itself: it says so at every change (the volume
/// keys, another program, headphones being plugged in), so nobody has to ask every few seconds.
/// </summary>
internal static class SoundWatch
{
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim One = new(1, 1);
    private static int _started, _again;
    private static volatile bool _working;
    private static (float Volume, bool Mute) _sound = (-1, false);
    private static bool _micMute;

    // Kept alive here: Windows only holds the other side of them.
    private static IMMDeviceEnumerator _devices;
    private static readonly DeviceEvents Events = new();
    private static readonly List<(IAudioEndpointVolume Endpoint, VolumeEvents Events)> Watched = new();

    /// <summary>Raised on a thread of Windows' own, once for each change.</summary>
    public static event Action Changed;

    /// <summary>False until Windows has answered, and for good when it can't: then the values here say nothing.</summary>
    public static bool Working => _working;

    /// <summary>0..1 (-1 without an output device), and whether it is muted.</summary>
    public static (float Volume, bool Mute) Sound { get { lock (Gate) return _sound; } }
    public static bool MicMute { get { lock (Gate) return _micMute; } }

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(AttachAsync);
    }

    /// <summary>(Re)connects to the output and the microphones there are now. Never from inside one of Windows' messages: that can lock up.</summary>
    private static async Task AttachAsync()
    {
        Interlocked.Exchange(ref _again, 1);
        if (!await One.WaitAsync(0)) return;   // the one at work goes round again
        try
        {
            // Windows has no answer for a moment while it reshuffles its devices.
            int[] waits = { 150, 400, 900, 2000 };
            for (int i = 0; ;)
            {
                if (Interlocked.Exchange(ref _again, 0) == 1) i = 0;
                bool found = Attach();
                Changed?.Invoke();
                if (Volatile.Read(ref _again) == 1) { await Task.Delay(150); continue; }
                if (found || i >= waits.Length) return;
                await Task.Delay(waits[i++]);
            }
        }
        catch (Exception quiet) { _working = false; ErrorLog.Note(quiet); }
        finally
        {
            One.Release();
            if (Volatile.Read(ref _again) == 1) _ = Task.Run(AttachAsync);
        }
    }

    private static bool Attach()
    {
        if (_devices == null)
        {
            _devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            Marshal.ThrowExceptionForHR(_devices.RegisterEndpointNotificationCallback(Events));
        }
        foreach (var (endpoint, events) in Watched)
            try { endpoint.UnregisterControlChangeNotify(events); } catch (Exception quiet) { ErrorLog.Note(quiet); }   // the device is gone
        Watched.Clear();

        bool output = _devices.GetDefaultAudioEndpoint(0, 1, out var device) == 0 && Watch(device, microphone: false);
        if (_devices.EnumAudioEndpoints(1 /*recording*/, 1 /*switched on*/, out var microphones) == 0 && microphones.GetCount(out uint n) == 0)
            for (uint i = 0; i < n; i++)
                if (microphones.Item(i, out var microphone) == 0) Watch(microphone, microphone: true);
        Read(output);
        _working = true;
        return output;
    }

    private static bool Watch(IMMDevice device, bool microphone)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        if (device == null || device.Activate(ref iid, 23, IntPtr.Zero, out object o) != 0 || o is not IAudioEndpointVolume endpoint) return false;
        var events = new VolumeEvents(microphone);
        if (endpoint.RegisterControlChangeNotify(events) != 0) return false;
        Watched.Add((endpoint, events));
        return true;
    }

    private static void Read(bool output)
    {
        var sound = (-1f, false);
        int microphones = 0, muted = 0;
        foreach (var (endpoint, events) in Watched)
        {
            endpoint.GetMute(out bool mute);
            events.Muted = mute;
            if (events.Microphone) { microphones++; if (mute) muted++; }
            else if (output && endpoint.GetMasterVolumeLevelScalar(out float v) == 0) sound = (v, mute);
        }
        lock (Gate) (_sound, _micMute) = (sound, microphones > 0 && muted == microphones);
    }

    // ---------------------------------------------------------------- what Windows calls
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceEvents : IMMNotificationClient
    {
        private static int Again() { _ = Task.Run(AttachAsync); return 0; }
        public int OnDeviceStateChanged(IntPtr id, uint state) => Again();
        public int OnDeviceAdded(IntPtr id) => 0;     // followed by its state
        public int OnDeviceRemoved(IntPtr id) => 0;
        public int OnDefaultDeviceChanged(int flow, int role, IntPtr id) => flow == 0 && role == 1 ? Again() : 0;
        public int OnPropertyValueChanged(IntPtr id, PropertyKey key) => 0;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class VolumeEvents(bool microphone) : IAudioEndpointVolumeCallback
    {
        public readonly bool Microphone = microphone;
        public volatile bool Muted;

        public int OnNotify(IntPtr data)
        {
            try
            {
                // AUDIO_VOLUME_NOTIFICATION_DATA: a GUID, the mute switch, the volume.
                bool mute = Marshal.ReadInt32(data, 16) != 0;
                float volume = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, 20));
                if (Microphone)
                {
                    if (Muted == mute) return 0;   // only its level
                    Muted = mute;
                    _ = Task.Run(AttachAsync);     // the answer is about all of them together
                    return 0;
                }
                lock (Gate)
                {
                    if (_sound == (volume, mute)) return 0;
                    _sound = (volume, mute);
                }
                Changed?.Invoke();
            }
            catch (Exception quiet) { ErrorLog.Note(quiet); }
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] public struct PropertyKey { public Guid Format; public uint Id; }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged(IntPtr id, uint state);
        [PreserveSig] int OnDeviceAdded(IntPtr id);
        [PreserveSig] int OnDeviceRemoved(IntPtr id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, IntPtr id);
        [PreserveSig] int OnPropertyValueChanged(IntPtr id, PropertyKey key);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr data);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float levelDb, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
