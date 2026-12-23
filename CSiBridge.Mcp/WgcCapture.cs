using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CSiBridge.Mcp;

/// <summary>
/// Captures a single HWND via Windows Graphics Capture (D3D11 + pure WinRT vtable calls, no CsWinRT
/// or InterfaceIsIInspectable) without reading desktop screen pixels. Works on hardware-accelerated
/// DirectX/OpenGL viewports (e.g. ETABS 22) where PrintWindow returns empty panes.
/// </summary>
internal static class WgcCapture
{
    private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint D3D11_USAGE_STAGING = 3;
    private const uint D3D11_CPU_ACCESS_READ = 0x20000;
    private const uint D3D11_MAP_READ = 1;
    private const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;

    private static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IDirect3D11CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IID_IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt32 { public int Width; public int Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public uint SampleCount, SampleQuality;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter, uint DriverType, IntPtr Software, uint Flags,
        IntPtr pFeatureLevels, uint FeatureLevels, uint SDKVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern void RoUninitialize();

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    // Pure vtable delegates (IUnknown = 0..2, IInspectable = 3..5, WinRT methods start at 6)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForWindowDelegate(IntPtr interop, IntPtr window, in Guid iid, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSizeDelegate(IntPtr item, out SizeInt32 size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateFreeThreadedDelegate(IntPtr statics, IntPtr device, int pixelFormat, int numberOfBuffers, SizeInt32 size, out IntPtr pool);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TryGetNextFrameDelegate(IntPtr pool, out IntPtr frame);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateCaptureSessionDelegate(IntPtr pool, IntPtr item, out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StartCaptureDelegate(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSurfaceDelegate(IntPtr frame, out IntPtr surface);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDxgiInterfaceDelegate(IntPtr access, in Guid iid, out IntPtr result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseDelegate(IntPtr closable);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(IntPtr device, ref D3D11_TEXTURE2D_DESC desc, IntPtr initialData, out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetDescDelegate(IntPtr texture, out D3D11_TEXTURE2D_DESC desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(IntPtr context, IntPtr dst, IntPtr src);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapDelegate(IntPtr context, IntPtr resource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapDelegate(IntPtr context, IntPtr resource, uint subresource);

    private static T Slot<T>(IntPtr comPtr, int index) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comPtr);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtbl, index * IntPtr.Size));
    }

    private static IntPtr GetFactory(string className, in Guid iid)
    {
        if (WindowsCreateString(className, className.Length, out var hstr) != 0) return IntPtr.Zero;
        try
        {
            return RoGetActivationFactory(hstr, in iid, out var factory) == 0 ? factory : IntPtr.Zero;
        }
        finally { WindowsDeleteString(hstr); }
    }

    /// <summary>Returns null if WGC is unavailable or times out without producing a frame.</summary>
    internal static Bitmap? TryCapture(IntPtr hwnd, int timeoutMs = 2000)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return null;
        Bitmap? result = null;
        // Run on a dedicated MTA thread initialized for WinRT so CreateFreeThreaded works even from COM STA threads.
        var thread = new Thread(() =>
        {
            int roHr = RoInitialize(1); // RO_INIT_MULTITHREADED
            try { result = TryCaptureOnMta(hwnd, timeoutMs); }
            finally { if (roHr is 0 or 1) RoUninitialize(); }
        })
        { IsBackground = true, Name = "csix-wgc" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join(timeoutMs + 1500);
        return result;
    }

    private static Bitmap? TryCaptureOnMta(IntPtr hwnd, int timeoutMs)
    {
        IntPtr d3dDevice = IntPtr.Zero, d3dContext = IntPtr.Zero, dxgiDevice = IntPtr.Zero, winrtDevice = IntPtr.Zero;
        IntPtr itemFactory = IntPtr.Zero, poolFactory = IntPtr.Zero;
        IntPtr item = IntPtr.Zero, pool = IntPtr.Zero, session = IntPtr.Zero, frame = IntPtr.Zero;
        IntPtr surface = IntPtr.Zero, dxgiAccess = IntPtr.Zero, tex = IntPtr.Zero, staging = IntPtr.Zero;
        try
        {
            if (D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                IntPtr.Zero, 0, D3D11_SDK_VERSION, out d3dDevice, out _, out d3dContext) != 0)
                return null;

            if (Marshal.QueryInterface(d3dDevice, in IID_IDXGIDevice, out dxgiDevice) != 0) return null;
            if (CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out winrtDevice) != 0) return null;

            itemFactory = GetFactory("Windows.Graphics.Capture.GraphicsCaptureItem", in IID_IGraphicsCaptureItemInterop);
            if (itemFactory == IntPtr.Zero) return null;
            if (Slot<CreateForWindowDelegate>(itemFactory, 3)(itemFactory, hwnd, in IID_IGraphicsCaptureItem, out item) != 0 || item == IntPtr.Zero)
                return null;
            if (Slot<GetSizeDelegate>(item, 7)(item, out var size) != 0 || size.Width <= 0 || size.Height <= 0)
                return null;

            poolFactory = GetFactory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", in IID_IDirect3D11CaptureFramePoolStatics2);
            if (poolFactory == IntPtr.Zero) return null;
            if (Slot<CreateFreeThreadedDelegate>(poolFactory, 6)(poolFactory, winrtDevice, DXGI_FORMAT_B8G8R8A8_UNORM, 1, size, out pool) != 0 || pool == IntPtr.Zero)
                return null;

            if (Slot<CreateCaptureSessionDelegate>(pool, 10)(pool, item, out session) != 0 || session == IntPtr.Zero)
                return null;
            if (Slot<StartCaptureDelegate>(session, 6)(session) != 0)
                return null;

            var deadline = Environment.TickCount64 + timeoutMs;
            var tryNext = Slot<TryGetNextFrameDelegate>(pool, 7);
            while (Environment.TickCount64 < deadline)
            {
                if (tryNext(pool, out frame) == 0 && frame != IntPtr.Zero) break;
                Thread.Sleep(25);
            }
            if (frame == IntPtr.Zero) return null;

            if (Slot<GetSurfaceDelegate>(frame, 6)(frame, out surface) != 0 || surface == IntPtr.Zero) return null;
            if (Marshal.QueryInterface(surface, in IID_IDirect3DDxgiInterfaceAccess, out dxgiAccess) != 0 || dxgiAccess == IntPtr.Zero) return null;
            if (Slot<GetDxgiInterfaceDelegate>(dxgiAccess, 3)(dxgiAccess, in IID_ID3D11Texture2D, out tex) != 0 || tex == IntPtr.Zero) return null;

            Slot<GetDescDelegate>(tex, 10)(tex, out var desc);
            if (desc.Width == 0 || desc.Height == 0) return null;
            var stagingDesc = new D3D11_TEXTURE2D_DESC
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = desc.Format,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3D11_USAGE_STAGING,
                BindFlags = 0,
                CPUAccessFlags = D3D11_CPU_ACCESS_READ,
                MiscFlags = 0
            };
            if (Slot<CreateTexture2DDelegate>(d3dDevice, 5)(d3dDevice, ref stagingDesc, IntPtr.Zero, out staging) != 0)
                return null;

            Slot<CopyResourceDelegate>(d3dContext, 47)(d3dContext, staging, tex);
            if (Slot<MapDelegate>(d3dContext, 14)(d3dContext, staging, 0, D3D11_MAP_READ, 0, out var mapped) != 0)
                return null;
            try
            {
                int w = (int)desc.Width, h = (int)desc.Height;
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = w * 4;
                    var rowBuf = new byte[rowBytes];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(mapped.pData, (int)(y * mapped.RowPitch)), rowBuf, 0, rowBytes);
                        Marshal.Copy(rowBuf, 0, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                    }
                }
                finally { bmp.UnlockBits(data); }
                return bmp;
            }
            finally { Slot<UnmapDelegate>(d3dContext, 15)(d3dContext, staging, 0); }
        }
        catch { return null; }
        finally
        {
            static void CloseAndRelease(IntPtr p)
            {
                if (p == IntPtr.Zero) return;
                if (Marshal.QueryInterface(p, in IID_IClosable, out var closable) == 0 && closable != IntPtr.Zero)
                {
                    try { Slot<CloseDelegate>(closable, 6)(closable); } catch { }
                    try { Marshal.Release(closable); } catch { }
                }
                try { Marshal.Release(p); } catch { }
            }
            static void Release(IntPtr p) { if (p != IntPtr.Zero) try { Marshal.Release(p); } catch { } }
            Release(staging);
            Release(tex);
            Release(dxgiAccess);
            Release(surface);
            CloseAndRelease(frame);
            CloseAndRelease(session);
            CloseAndRelease(pool);
            Release(item);
            Release(poolFactory);
            Release(itemFactory);
            Release(winrtDevice);
            Release(dxgiDevice);
            Release(d3dContext);
            Release(d3dDevice);
        }
    }
}
