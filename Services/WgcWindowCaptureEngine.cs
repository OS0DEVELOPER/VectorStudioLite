using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace VectorStudioLite.Services
{
    /// <summary>
    /// True OBS-grade Isolated Specific Window Capture using Windows.Graphics.Capture (WGC) + Direct3D 11.
    /// Captures ONLY the selected window's private DWM composition surface:
    /// - Other windows or popups dragged over Chrome/Game NEVER appear in the recorded video.
    /// - Captures hardware-accelerated browsers (Chrome/Edge), Electron apps, and DirectX/Vulkan games at 60+ FPS.
    /// - Streams locked-CFR raw bgr0 frames into FFmpeg over a 1ms wall-clock paced Windows Named Pipe.
    /// </summary>
    public sealed unsafe class WgcWindowCaptureEngine : IDisposable
    {
        private static Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        private static Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        private static Guid IID_IDXGIDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
        private static Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

        private const uint D3D_DRIVER_TYPE_HARDWARE = 1;
        private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
        private const uint D3D11_SDK_VERSION = 7;
        private const uint D3D11_USAGE_STAGING = 3;
        private const uint D3D11_CPU_ACCESS_READ = 0x20000;
        private const uint D3D11_MAP_READ = 1;
        private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D11_TEXTURE2D_DESC
        {
            public uint Width;
            public uint Height;
            public uint MipLevels;
            public uint ArraySize;
            public uint Format;
            public uint SampleCount;
            public uint SampleQuality;
            public uint Usage;
            public uint BindFlags;
            public uint CPUAccessFlags;
            public uint MiscFlags;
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
            IntPtr pAdapter,
            uint DriverType,
            IntPtr Software,
            uint Flags,
            IntPtr pFeatureLevels,
            uint FeatureLevels,
            uint SDKVersion,
            out IntPtr ppDevice,
            out uint pFeatureLevel,
            out IntPtr ppImmediateContext);

        [DllImport("d3d11.dll")]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(
            IntPtr dxgiDevice,
            out IntPtr graphicsDevice);

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CharSet = CharSet.Unicode)]
        private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("api-ms-win-core-winrt-l1-1-0.dll")]
        private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private IntPtr _d3dDevice = IntPtr.Zero;
        private IntPtr _d3dContext = IntPtr.Zero;
        private IntPtr _stagingTex = IntPtr.Zero;
        private uint _stagingW;
        private uint _stagingH;

        private IDirect3DDevice? _winrtDevice;
        private GraphicsCaptureItem? _captureItem;
        private Direct3D11CaptureFramePool? _framePool;
        private GraphicsCaptureSession? _session;
        private SizeInt32 _poolSize;

        private readonly object _frameLock = new();
        private readonly object _d3dLock = new();
        private byte[] _frontFrame = Array.Empty<byte>();
        private byte[] _backFrame = Array.Empty<byte>();
        private readonly ManualResetEventSlim _firstFrameReady = new(false);

        private CancellationTokenSource? _pipeCts;
        private Task? _pipeTask;
        private volatile bool _isStopped = true;

        public int OutputWidth { get; private set; }
        public int OutputHeight { get; private set; }

        /// <summary>
        /// Initializes isolated WGC capture for the target HWND and starts streaming frames over the named pipe.
        /// Returns the locked even (Width, Height) dimensions of the rawvideo stream.
        /// </summary>
        public (int Width, int Height) Start(IntPtr hWnd, int fps, bool drawCursor, string pipeName)
        {
            Stop();

            if (!GraphicsCaptureSession.IsSupported())
                throw new NotSupportedException("Windows Graphics Capture is not supported on this Windows build (requires Windows 10 1903+ or Windows 11).");

            // 1. Create Direct3D 11 Hardware Device + WinRT IDirect3DDevice wrapper
            int hr = D3D11CreateDevice(
                IntPtr.Zero,
                D3D_DRIVER_TYPE_HARDWARE,
                IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                IntPtr.Zero,
                0,
                D3D11_SDK_VERSION,
                out _d3dDevice,
                out _,
                out _d3dContext);

            if (hr < 0 || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero)
                throw new InvalidOperationException($"Failed to initialize Direct3D 11 GPU device (HRESULT 0x{hr:X8}).");

            IntPtr dxgiDev = IntPtr.Zero;
            IntPtr winrtDevPtr = IntPtr.Zero;
            try
            {
                Guid dxgiGuid = IID_IDXGIDevice;
                hr = Marshal.QueryInterface(_d3dDevice, ref dxgiGuid, out dxgiDev);
                if (hr < 0 || dxgiDev == IntPtr.Zero)
                    throw new InvalidOperationException($"Failed to query IDXGIDevice (HRESULT 0x{hr:X8}).");

                hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDev, out winrtDevPtr);
                if (hr < 0 || winrtDevPtr == IntPtr.Zero)
                    throw new InvalidOperationException($"CreateDirect3D11DeviceFromDXGIDevice failed (HRESULT 0x{hr:X8}).");

                _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevPtr);
            }
            finally
            {
                if (winrtDevPtr != IntPtr.Zero) Marshal.Release(winrtDevPtr);
                if (dxgiDev != IntPtr.Zero) Marshal.Release(dxgiDev);
            }

            // 2. Create GraphicsCaptureItem bound exclusively to target HWND via IGraphicsCaptureItemInterop
            _captureItem = CreateCaptureItemForWindow(hWnd);
            _poolSize = _captureItem.Size;

            int evenW = _poolSize.Width - (_poolSize.Width % 2);
            int evenH = _poolSize.Height - (_poolSize.Height % 2);
            if (evenW < 64 || evenH < 64)
                throw new InvalidOperationException("Target window is too small or minimized. Restore the window before recording.");

            OutputWidth = evenW;
            OutputHeight = evenH;

            int frameByteSize = OutputWidth * OutputHeight * 4;
            _frontFrame = new byte[frameByteSize];
            _backFrame = new byte[frameByteSize];
            _firstFrameReady.Reset();

            // 3. Create Free-Threaded FramePool & CaptureSession (no UI DispatcherQueue dependency)
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                _poolSize);

            _framePool.FrameArrived += FramePool_FrameArrived;
            _session = _framePool.CreateCaptureSession(_captureItem);

            try
            {
                if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
                {
                    _session.IsCursorCaptureEnabled = drawCursor;
                }
            }
            catch { }

            try
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) &&
                    ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
                {
                    _session.IsBorderRequired = false;
                }
            }
            catch { }

            _isStopped = false;
            _session.StartCapture();

            // Wait briefly for first GPU frame so frame #0 is immediately visible (not black)
            _firstFrameReady.Wait(600);

            // 4. Start 1ms Wall-Clock Paced Raw Video Named Pipe Writer
            StartPipeWriter(pipeName, fps);

            return (OutputWidth, OutputHeight);
        }

        private static GraphicsCaptureItem CreateCaptureItemForWindow(IntPtr hWnd)
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            IntPtr hstr = IntPtr.Zero;
            IntPtr factoryPtr = IntPtr.Zero;
            IntPtr itemPtr = IntPtr.Zero;

            try
            {
                int hr = WindowsCreateString(className, (uint)className.Length, out hstr);
                if (hr < 0) throw new InvalidOperationException($"WindowsCreateString failed (0x{hr:X8}).");

                Guid interopIid = IID_IGraphicsCaptureItemInterop;
                hr = RoGetActivationFactory(hstr, ref interopIid, out factoryPtr);
                if (hr < 0 || factoryPtr == IntPtr.Zero)
                    throw new InvalidOperationException($"RoGetActivationFactory failed (0x{hr:X8}).");

                // IGraphicsCaptureItemInterop inherits IUnknown: vtable[3] = CreateForWindow(HWND, REFIID, void**)
                IntPtr* vtable = *(IntPtr**)factoryPtr;
                var createForWindow = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[3];

                Guid itemIid = IID_IGraphicsCaptureItem;
                hr = createForWindow(factoryPtr, hWnd, &itemIid, &itemPtr);
                if (hr < 0 || itemPtr == IntPtr.Zero)
                {
                    throw new InvalidOperationException(
                        $"Windows denied isolated capture for this window (0x{hr:X8}). If the target game runs as Administrator, run Vector Studio Lite as Administrator too.");
                }

                return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
            }
            finally
            {
                if (itemPtr != IntPtr.Zero) Marshal.Release(itemPtr);
                if (factoryPtr != IntPtr.Zero) Marshal.Release(factoryPtr);
                if (hstr != IntPtr.Zero) WindowsDeleteString(hstr);
            }
        }

        private void FramePool_FrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            if (_isStopped) return;

            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;

            var contentSize = frame.ContentSize;
            bool resized = contentSize.Width != _poolSize.Width || contentSize.Height != _poolSize.Height;

            try
            {
                CopySurfaceToBackBuffer(frame.Surface);
            }
            catch
            {
                // Ignore transient surface loss during window minimize/restore
            }

            if (resized && contentSize.Width > 0 && contentSize.Height > 0 && !_isStopped && _winrtDevice != null)
            {
                _poolSize = contentSize;
                try
                {
                    sender.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
                }
                catch { }
            }
        }

        private void CopySurfaceToBackBuffer(IDirect3DSurface surface)
        {
            IntPtr surfaceAbi = IntPtr.Zero;
            IntPtr accessPtr = IntPtr.Zero;
            IntPtr srcTexPtr = IntPtr.Zero;

            try
            {
                surfaceAbi = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
                if (surfaceAbi == IntPtr.Zero) return;

                Guid accessIid = IID_IDirect3DDxgiInterfaceAccess;
                int hr = Marshal.QueryInterface(surfaceAbi, ref accessIid, out accessPtr);
                if (hr < 0 || accessPtr == IntPtr.Zero) return;

                // IDirect3DDxgiInterfaceAccess inherits IUnknown: vtable[3] = GetInterface(REFIID, void**)
                IntPtr* accessVtbl = *(IntPtr**)accessPtr;
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)accessVtbl[3];

                Guid texIid = IID_ID3D11Texture2D;
                hr = getInterface(accessPtr, &texIid, &srcTexPtr);
                if (hr < 0 || srcTexPtr == IntPtr.Zero) return;

                lock (_d3dLock)
                {
                    if (_isStopped || _d3dDevice == IntPtr.Zero || _d3dContext == IntPtr.Zero) return;

                    // ID3D11Texture2D::GetDesc = vtable[10]
                    D3D11_TEXTURE2D_DESC srcDesc;
                    IntPtr* texVtbl = *(IntPtr**)srcTexPtr;
                    var getDesc = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)texVtbl[10];
                    getDesc(srcTexPtr, &srcDesc);

                    if (srcDesc.Width == 0 || srcDesc.Height == 0) return;

                    EnsureStagingTexture(srcDesc.Width, srcDesc.Height);
                    if (_stagingTex == IntPtr.Zero) return;

                    IntPtr* ctxVtbl = *(IntPtr**)_d3dContext;

                    // ID3D11DeviceContext::CopyResource = vtable[47]
                    var copyResource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)ctxVtbl[47];
                    copyResource(_d3dContext, _stagingTex, srcTexPtr);

                    // ID3D11DeviceContext::Map = vtable[14]
                    D3D11_MAPPED_SUBRESOURCE mapped;
                    var map = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)ctxVtbl[14];
                    hr = map(_d3dContext, _stagingTex, 0, D3D11_MAP_READ, 0, &mapped);
                    if (hr < 0 || mapped.pData == IntPtr.Zero) return;

                    try
                    {
                        int outW = OutputWidth;
                        int outH = OutputHeight;
                        int dstStride = outW * 4;
                        int copyW = Math.Min(outW, (int)srcDesc.Width);
                        int copyH = Math.Min(outH, (int)srcDesc.Height);
                        int copyRowBytes = copyW * 4;

                        // Clear borders if window was shrunk smaller than recording output size
                        if (copyW < outW || copyH < outH)
                        {
                            Array.Clear(_backFrame, 0, _backFrame.Length);
                        }

                        byte* srcBase = (byte*)mapped.pData;
                        fixed (byte* dstBase = _backFrame)
                        {
                            for (int y = 0; y < copyH; y++)
                            {
                                Buffer.MemoryCopy(
                                    srcBase + (long)y * mapped.RowPitch,
                                    dstBase + (long)y * dstStride,
                                    dstStride,
                                    copyRowBytes);
                            }
                        }

                        // Atomic swap of front/back buffers
                        lock (_frameLock)
                        {
                            (_frontFrame, _backFrame) = (_backFrame, _frontFrame);
                        }
                        _firstFrameReady.Set();
                    }
                    finally
                    {
                        // ID3D11DeviceContext::Unmap = vtable[15]
                        var unmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)ctxVtbl[15];
                        unmap(_d3dContext, _stagingTex, 0);
                    }
                }
            }
            finally
            {
                if (srcTexPtr != IntPtr.Zero) Marshal.Release(srcTexPtr);
                if (accessPtr != IntPtr.Zero) Marshal.Release(accessPtr);
                if (surfaceAbi != IntPtr.Zero) Marshal.Release(surfaceAbi);
            }
        }

        private void EnsureStagingTexture(uint width, uint height)
        {
            if (_stagingTex != IntPtr.Zero && _stagingW == width && _stagingH == height)
                return;

            if (_stagingTex != IntPtr.Zero)
            {
                Marshal.Release(_stagingTex);
                _stagingTex = IntPtr.Zero;
            }

            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleCount = 1,
                SampleQuality = 0,
                Usage = D3D11_USAGE_STAGING,
                BindFlags = 0,
                CPUAccessFlags = D3D11_CPU_ACCESS_READ,
                MiscFlags = 0
            };

            // ID3D11Device::CreateTexture2D = vtable[5]
            IntPtr* devVtbl = *(IntPtr**)_d3dDevice;
            var createTex2D = (delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)devVtbl[5];
            IntPtr newTex = IntPtr.Zero;
            int hr = createTex2D(_d3dDevice, &desc, IntPtr.Zero, &newTex);
            if (hr >= 0 && newTex != IntPtr.Zero)
            {
                _stagingTex = newTex;
                _stagingW = width;
                _stagingH = height;
            }
        }

    private void StartPipeWriter(string pipeName, int fps)
        {
            _pipeCts = new CancellationTokenSource();
            var token = _pipeCts.Token;
            double frameMs = 1000.0 / Math.Max(1, fps);
            int frameBytes = OutputWidth * OutputHeight * 4;

            const string pipePrefix = @"\\.\pipe\";
            string cleanPipeName = pipeName.StartsWith(pipePrefix, StringComparison.OrdinalIgnoreCase)
                ? pipeName.Substring(pipePrefix.Length)
                : pipeName;

            // Create the Named Pipe SYNCHRONOUSLY before returning so it is guaranteed
            // to exist in \Device\NamedPipe\ before MainWindow launches ffmpeg.exe.
            var pipe = new NamedPipeServerStream(
                cleanPipeName,
                PipeDirection.Out,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                1024 * 1024,
                1024 * 1024);

            try
            {
                _pipeTask = Task.Run(() =>
                {
                    timeBeginPeriod(1);
                    byte[] sendBuffer = new byte[frameBytes];
                    try
                    {
                        using (pipe)
                        {
                            pipe.WaitForConnectionAsync(token).GetAwaiter().GetResult();

                            var sw = Stopwatch.StartNew();
                            long framesSent = 0;

                            while (!token.IsCancellationRequested && pipe.IsConnected)
                            {
                                lock (_frameLock)
                                {
                                    Buffer.BlockCopy(_frontFrame, 0, sendBuffer, 0, frameBytes);
                                }

                                pipe.WriteAsync(sendBuffer, 0, frameBytes, token).GetAwaiter().GetResult();
                                framesSent++;

                                double targetMs = framesSent * frameMs;
                                while (!token.IsCancellationRequested)
                                {
                                    double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
                                    if (remaining <= 0.4) break;
                                    if (remaining > 2.0)
                                        Thread.Sleep(1);
                                    else
                                        Thread.SpinWait(50);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception) { }
                    finally
                    {
                        timeEndPeriod(1);
                    }
                });
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        public void Stop()
        {
            _isStopped = true;

            try
            {
                _pipeCts?.Cancel();
                _pipeTask?.Wait(1200);
            }
            catch { }
            finally
            {
                _pipeCts?.Dispose();
                _pipeCts = null;
                _pipeTask = null;
            }

            try { _session?.Dispose(); } catch { }
            _session = null;

            if (_framePool != null)
            {
                try { _framePool.FrameArrived -= FramePool_FrameArrived; } catch { }
                try { _framePool.Dispose(); } catch { }
                _framePool = null;
            }

            _captureItem = null;

            try { _winrtDevice?.Dispose(); } catch { }
            _winrtDevice = null;

            lock (_d3dLock)
            {
                if (_stagingTex != IntPtr.Zero)
                {
                    Marshal.Release(_stagingTex);
                    _stagingTex = IntPtr.Zero;
                }
                if (_d3dContext != IntPtr.Zero)
                {
                    Marshal.Release(_d3dContext);
                    _d3dContext = IntPtr.Zero;
                }
                if (_d3dDevice != IntPtr.Zero)
                {
                    Marshal.Release(_d3dDevice);
                    _d3dDevice = IntPtr.Zero;
                }
                _stagingW = 0;
                _stagingH = 0;
            }
        }

        public void Dispose()
        {
            Stop();
            _firstFrameReady.Dispose();
        }
    }
}
