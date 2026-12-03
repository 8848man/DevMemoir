using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;

namespace DevMemoir.App.Capture;

internal sealed class WgcCapture
{
    private static readonly Guid CaptureItemId = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid DxgiDeviceId = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private const uint BgraSupport = 0x20;
    private const uint D3d11SdkVersion = 7;
    private const int HardwareDriver = 1;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device,
        out int featureLevel, out IntPtr immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, uint length, out IntPtr hString);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hString);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr hString, in Guid iid, out IntPtr factory);

    [ComImport, Guid("3628e81b-3cac-4c60-b7f4-23ce0e0c3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(IntPtr window, in Guid iid, out IntPtr item);
        [PreserveSig] int CreateForMonitor(IntPtr monitor, in Guid iid, out IntPtr item);
    }

    private static IDirect3DDevice CreateDevice()
    {
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, HardwareDriver, IntPtr.Zero, BgraSupport,
            IntPtr.Zero, 0, D3d11SdkVersion, out var d3d, out _, out var context));
        try
        {
            if (context != IntPtr.Zero) Marshal.Release(context);
            var iid = DxgiDeviceId;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in iid, out var dxgi));
            try
            {
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out var inspectable));
                try { return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable); }
                finally { Marshal.Release(inspectable); }
            }
            finally { Marshal.Release(dxgi); }
        }
        finally { Marshal.Release(d3d); }
    }

    private static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out var hString));
        try
        {
            var interopId = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hString, in interopId, out var factory));
            try
            {
                var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
                Marshal.ThrowExceptionForHR(interop.CreateForWindow(hwnd, in CaptureItemId, out var itemPointer));
                try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPointer); }
                finally { Marshal.Release(itemPointer); }
            }
            finally { Marshal.Release(factory); }
        }
        finally { WindowsDeleteString(hString); }
    }

    public async Task<byte[]> CapturePngAsync(IntPtr hwnd, CancellationToken cancellationToken)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Windows Graphics Capture is unavailable.");
        using var device = CreateDevice();
        var item = CreateItem(hwnd);
        if (item.Size.Width <= 0 || item.Size.Height <= 0) throw new InvalidOperationException("The target window has no visible content.");
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        using var session = pool.CreateCaptureSession(item);
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var processingFrame = 0;
        async void OnFrame(Direct3D11CaptureFramePool sender, object args)
        {
            if (Interlocked.Exchange(ref processingFrame, 1) != 0) return;
            try
            {
                using var frame = sender.TryGetNextFrame();
                if (frame is null) { Interlocked.Exchange(ref processingFrame, 0); return; }
                using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
                using var stream = new InMemoryRandomAccessStream();
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync();
                stream.Seek(0);
                var size = checked((uint)stream.Size);
                using var reader = new DataReader(stream.GetInputStreamAt(0));
                await reader.LoadAsync(size);
                var bytes = new byte[size];
                reader.ReadBytes(bytes);
                completion.TrySetResult(bytes);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }
        pool.FrameArrived += OnFrame;
        item.Closed += (_, _) => completion.TrySetException(new InvalidOperationException("Capture target closed."));
        try
        {
            session.StartCapture();
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
        }
        finally { pool.FrameArrived -= OnFrame; }
    }

    public static PixelAnalysis PixelIdentity(byte[] png)
    {
        using var source = new MemoryStream(png, writable: false);
        var bitmap = new PngBitmapDecoder(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var converted = new FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels)).ToLowerInvariant();
        var (gridWidth, gridHeight, cells) = PayloadFingerprint.FromBgra(pixels, converted.PixelWidth, converted.PixelHeight);
        return new PixelAnalysis(hash, converted.PixelWidth, converted.PixelHeight, gridWidth, gridHeight, cells);
    }
}
