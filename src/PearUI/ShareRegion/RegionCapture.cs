using System.Runtime.InteropServices;
using PearUI.Core;
using PearUI.Tiling;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace PearUI.ShareRegion;

/// <summary>
/// Copies one part of a screen into a window, on the graphics card, at most 30 times a second (60 before Windows 11 24H2) and only when something on that screen changed.
/// It uses Windows' own screen capture, so windows that keep themselves out of captures (protected video, password managers) stay out of this too.
/// </summary>
internal sealed unsafe class RegionCapture : IDisposable
{
    private const long Pace = 330_000;   // 100 ns between two pictures

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapChainDesc { public uint Width, Height, Format; public int Stereo; public uint SampleCount, SampleQuality, Usage, Buffers, Scaling, Effect, Alpha, Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, IntPtr level, out IntPtr context);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string text, int length, out IntPtr made);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr text);

    private static readonly Guid Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private readonly object _gate = new();
    private readonly Box _box;
    private readonly SizeInt32 _screen;
    private IntPtr _device, _context, _chain;
    private IDirect3DDevice _winrt;
    private GraphicsCaptureItem _item;
    private Direct3D11CaptureFramePool _frames;
    private GraphicsCaptureSession _session;

    /// <summary>The screen went, changed its size or the graphics driver restarted. Once, on any thread.</summary>
    public event Action Ended;
    /// <summary>Nobody sees the window (minimised): the pictures are not copied.</summary>
    public volatile bool Idle;
    /// <summary>Pictures copied so far.</summary>
    public int Pictures;

    /// <param name="region">In pixels from the corner of that screen.</param>
    public RegionCapture(IntPtr screen, TileRect region, IntPtr window)
    {
        try
        {
            _item = ItemFor(screen);
            _screen = _item.Size;
            _box = new() { Left = (uint)region.X, Top = (uint)region.Y, Right = (uint)region.Right, Bottom = (uint)region.Bottom, Back = 1 };
            if (region.X < 0 || region.Y < 0 || region.Right > _screen.Width || region.Bottom > _screen.Height) throw new ArgumentOutOfRangeException(nameof(region));
            MakeDevice();
            _chain = MakeChain(window, (uint)region.W, (uint)region.H);
            _frames = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrt, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _screen);
            _session = _frames.CreateCaptureSession(_item);
            try { _session.IsBorderRequired = false; } catch { }   // Windows then draws its yellow line around the whole screen
            SetPace();
            _item.Closed += OnGone;
            _frames.FrameArrived += OnFrame;
            _session.StartCapture();
        }
        catch { Dispose(); throw; }
    }

    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    private static void* Slot(IntPtr com, int index) => (*(void***)com)[index];

    private static IntPtr Query(IntPtr com, string iid)
    {
        var id = new Guid(iid);
        Check(Marshal.QueryInterface(com, in id, out IntPtr other));
        return other;
    }

    private static void Release(ref IntPtr com)
    {
        if (com != IntPtr.Zero) Marshal.Release(com);
        com = IntPtr.Zero;
    }

    private static GraphicsCaptureItem ItemFor(IntPtr screen)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Check(WindowsCreateString(name, name.Length, out IntPtr text));
        try
        {
            Check(RoGetActivationFactory(text, new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356") /* IGraphicsCaptureItemInterop */, out IntPtr factory));
            try
            {
                var iid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");   // IGraphicsCaptureItem
                IntPtr item;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Slot(factory, 4))(factory, screen, &iid, &item));   // CreateForMonitor
                try { return GraphicsCaptureItem.FromAbi(item); } finally { Marshal.Release(item); }
            }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(text); }
    }

    /// <summary>A device of its own: the glass of the popups keeps the one it has.</summary>
    private void MakeDevice()
    {
        Check(D3D11CreateDevice(IntPtr.Zero, 1 /* hardware */, IntPtr.Zero, 0x20 /* BGRA */, IntPtr.Zero, 0, 7, out _device, IntPtr.Zero, out _context));
        IntPtr both = Query(_context, "9B7E4E00-342C-4106-A19F-4F2704F689F0");   // ID3D11Multithread: the capture uses the device too
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(both, 5))(both, 1);
        Marshal.Release(both);
        IntPtr dxgi = Query(_device, "54EC77FA-1377-44E6-8C32-88FD5F44C84C"), winrt = IntPtr.Zero;
        try
        {
            Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out winrt));
            _winrt = MarshalInterface<IDirect3DDevice>.FromAbi(winrt);
        }
        finally { Release(ref winrt); Marshal.Release(dxgi); }
    }

    private IntPtr MakeChain(IntPtr window, uint width, uint height)
    {
        IntPtr dxgi = Query(_device, "54EC77FA-1377-44E6-8C32-88FD5F44C84C"), adapter = IntPtr.Zero, factory = IntPtr.Zero, chain;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dxgi, 7))(dxgi, &adapter));   // GetAdapter
            var iid = new Guid("50C83A1C-E072-4C48-87B0-3630FA36A6D0");   // IDXGIFactory2
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(adapter, 6))(adapter, &iid, &factory));   // GetParent
            var desc = new SwapChainDesc { Width = width, Height = height, Format = 87 /* BGRA8 */, SampleCount = 1, Usage = 0x20 /* render target */, Buffers = 2, Scaling = 0 /* stretch */, Effect = 4 /* flip, discard */, Alpha = 3 /* ignore */ };
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, SwapChainDesc*, void*, IntPtr, IntPtr*, int>)Slot(factory, 15))(factory, _device, window, &desc, null, IntPtr.Zero, &chain));
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Slot(factory, 8))(factory, window, 2 /* no Alt+Enter */);
            return chain;
        }
        finally { Release(ref factory); Release(ref adapter); Marshal.Release(dxgi); }
    }

    private void SetPace()
    {
        var iid = new Guid("67C0EA62-1F85-5061-925A-239BE0AC09CB");   // IGraphicsCaptureSession5, Windows 11 24H2
        if (Marshal.QueryInterface(((IWinRTObject)_session).NativeObject.ThisPtr, in iid, out IntPtr s) < 0) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(s, 7))(s, Pace);   // put_MinUpdateInterval
        Marshal.Release(s);
    }

    private void OnFrame(Direct3D11CaptureFramePool pool, object args)
    {
        bool gone = false;
        lock (_gate)
        {
            if (pool != _frames || _chain == IntPtr.Zero) return;
            try
            {
                Direct3D11CaptureFrame frame = null;
                while (pool.TryGetNextFrame() is { } next) { frame?.Dispose(); frame = next; }   // only the newest
                if (frame == null) return;
                using (frame)
                {
                    if (frame.ContentSize.Width != _screen.Width || frame.ContentSize.Height != _screen.Height) gone = true;
                    else if (!Idle) gone = !Copy(frame);
                }
            }
            catch (Exception ex) { ErrorLog.Note(ex); gone = true; }
        }
        if (gone) OnGone(null, null);
    }

    /// <returns>False when the graphics driver was restarted.</returns>
    private bool Copy(Direct3D11CaptureFrame frame)
    {
        using var surface = frame.Surface;
        IntPtr access = Query(((IWinRTObject)surface).NativeObject.ThisPtr, "A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), from = IntPtr.Zero, to = IntPtr.Zero;   // IDirect3DDxgiInterfaceAccess
        try
        {
            var iid = Texture2D;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(access, 3))(access, &iid, &from));
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(_chain, 9))(_chain, 0, &iid, &to));   // GetBuffer
            fixed (Box* box = &_box)
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Slot(_context, 46))(_context, to, 0, 0, 0, 0, from, 0, box);   // CopySubresourceRegion
            Pictures++;
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)Slot(_chain, 8))(_chain, 0, 0) >= 0;   // Present
        }
        finally { Release(ref to); Release(ref from); Marshal.Release(access); }
    }

    private int _told;
    private void OnGone(GraphicsCaptureItem item, object args) { if (Interlocked.Exchange(ref _told, 1) == 0) Ended?.Invoke(); }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_frames != null) _frames.FrameArrived -= OnFrame;
            if (_item != null) _item.Closed -= OnGone;
            _session?.Dispose();
            _frames?.Dispose();
            (_session, _frames, _item, _winrt) = (null, null, null, null);
            Release(ref _chain);
            Release(ref _context);
            Release(ref _device);
        }
    }
}
