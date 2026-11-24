using System.Runtime.InteropServices;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Modern screen capture provider backed by Windows 10/11 WinRT Windows.Graphics.Capture (WGC)
/// and Direct3D 11 staging texture readback.
/// Captures hardware-accelerated (DX11/DX12/Vulkan/OpenGL) and borderless fullscreen windows
/// with zero per-frame heap allocations on the hot loop.
/// </summary>
public sealed class WgcScreenCaptureProvider : IScreenCaptureProvider
{
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidDxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
    private static readonly Guid IidDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IidD3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid IidGraphicsCaptureSession3 = new("F2CDD966-22AE-5EA1-9596-3A289344C3BE");

    private const int D3DDriverTypeHardware = 1;
    private const uint D3D11CreateDeviceBgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;
    private const uint DxgiFormatB8G8R8A8Unorm = 87;
    private const uint D3D11UsageStaging = 3;
    private const uint D3D11CpuAccessRead = 0x20000;
    private const uint D3D11MapRead = 1;

    private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);

    private const int FirstFrameTimeoutMs = 150;

    private readonly object _lock = new();
    private readonly ManualResetEventSlim _frameReadyEvent = new(false);

    // D3D11 native COM resources
    private nint _d3dDevicePtr;
    private nint _d3dContextPtr;
    private nint _stagingTexturePtr;
    private int _stagingWidth;
    private int _stagingHeight;
    private IDirect3DDevice? _winrtDevice;

    // Cached COM vtable delegates (allocated once per device/vtable, zero per-frame allocations)
    private CreateTexture2DDelegate? _createTexture2D;
    private MapDelegate? _map;
    private UnmapDelegate? _unmap;
    private CopyResourceDelegate? _copyResource;
    private nint _cachedGetInterfaceFnPtr;
    private GetInterfaceDelegate? _cachedGetInterface;
    private nint _cachedGetDescFnPtr;
    private GetTexture2DDescDelegate? _cachedGetDesc;

    // WGC session resources
    private nint _targetHwnd;
    private GraphicsCaptureItem? _captureItem;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _lastContentSize;
    private volatile bool _sessionClosed;
    private bool _hasFrame;
    private volatile bool _disposed;

    // Reused CPU readback buffers (zero per-frame allocations once sized)
    private byte[] _pixelBuffer = Array.Empty<byte>();
    private byte[] _cropBuffer = Array.Empty<byte>();

    private static readonly Lazy<bool> SupportedLazy = new(CheckIsSupported);

    public string ProviderName => "WGC";

    public bool IsSupported => SupportedLazy.Value;

    private static bool CheckIsSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            return false;
        }

        try
        {
            return GraphicsCaptureSession.IsSupported();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Desktop region capture is handled directly by GDI; WGC focuses on target window capture.
    /// </summary>
    public byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;
        return null;
    }

    public byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (_disposed || !IsSupported || !IsValidCaptureTarget(hwnd))
        {
            return null;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            if (!EnsureLatestFrameLocked(hwnd))
            {
                return null;
            }

            int width = _stagingWidth;
            int height = _stagingHeight;
            if (width <= 0 || height <= 0 || _stagingTexturePtr == 0)
            {
                return null;
            }

            int requiredBytes = width * height * 4;
            if (_pixelBuffer.Length != requiredBytes)
            {
                _pixelBuffer = new byte[requiredBytes];
            }

            if (!ReadStagingRegionLocked(0, 0, width, height, _pixelBuffer))
            {
                return null;
            }

            actualWidth = width;
            actualHeight = height;
            return _pixelBuffer;
        }
    }

    public byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (_disposed || !IsSupported || !region.IsValid || !IsValidCaptureTarget(hwnd))
        {
            return null;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            if (!EnsureLatestFrameLocked(hwnd))
            {
                return null;
            }

            int texWidth = _stagingWidth;
            int texHeight = _stagingHeight;
            if (texWidth <= 0 || texHeight <= 0 || _stagingTexturePtr == 0)
            {
                return null;
            }

            if (!NativeMethods.GetClientRect(hwnd, out var clientRect))
            {
                return null;
            }

            int clientWidth = clientRect.Right - clientRect.Left;
            int clientHeight = clientRect.Bottom - clientRect.Top;
            if (clientWidth <= 0 || clientHeight <= 0)
            {
                return null;
            }

            // Per-Monitor DPI V2 client origin in screen coordinates.
            NativeMethods.POINT clientOrigin = new() { X = 0, Y = 0 };
            if (!NativeMethods.ClientToScreen(hwnd, ref clientOrigin))
            {
                return null;
            }

            // Map screen-space ROI to client coordinates using the shared canonical mapper.
            SubtitleRegion clientRoi = ScreenCaptureService.MapScreenRoiToClient(
                region,
                clientOrigin.X,
                clientOrigin.Y,
                clientWidth,
                clientHeight);

            if (!clientRoi.IsValid)
            {
                return null;
            }

            // WGC CreateForWindow captures the full window visual (including title bar / borders).
            // Offset client coordinates into the captured texture when the texture includes non-client chrome.
            int clientOffsetX = 0;
            int clientOffsetY = 0;
            if (texWidth > clientWidth || texHeight > clientHeight)
            {
                var winRect = WindowHelper.GetActualWindowRect(hwnd);
                clientOffsetX = Math.Max(0, clientOrigin.X - winRect.Left);
                clientOffsetY = Math.Max(0, clientOrigin.Y - winRect.Top);
            }

            int cropX = Math.Clamp(clientOffsetX + clientRoi.X, 0, texWidth);
            int cropY = Math.Clamp(clientOffsetY + clientRoi.Y, 0, texHeight);
            int cropRight = Math.Clamp(clientOffsetX + clientRoi.X + clientRoi.Width, 0, texWidth);
            int cropBottom = Math.Clamp(clientOffsetY + clientRoi.Y + clientRoi.Height, 0, texHeight);

            int cropWidth = cropRight - cropX;
            int cropHeight = cropBottom - cropY;
            if (cropWidth <= 0 || cropHeight <= 0)
            {
                return null;
            }

            int requiredCropBytes = cropWidth * cropHeight * 4;
            if (_cropBuffer.Length != requiredCropBytes)
            {
                _cropBuffer = new byte[requiredCropBytes];
            }

            if (!ReadStagingRegionLocked(cropX, cropY, cropWidth, cropHeight, _cropBuffer))
            {
                return null;
            }

            actualWidth = cropWidth;
            actualHeight = cropHeight;
            return _cropBuffer;
        }
    }

    private static bool IsValidCaptureTarget(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || WindowHelper.IsIconic(hwnd))
        {
            return false;
        }

        if (!NativeMethods.GetClientRect(hwnd, out var rect))
        {
            return false;
        }

        return rect.Width > 0 && rect.Height > 0;
    }

    private bool EnsureLatestFrameLocked(nint hwnd)
    {
        try
        {
            if (_sessionClosed || _session == null || _framePool == null || _targetHwnd != hwnd)
            {
                if (!InitializeSessionLocked(hwnd))
                {
                    return false;
                }
            }

            // Drain queued frames to acquire the most recent composited frame.
            Direct3D11CaptureFrame? latestFrame = TryAcquireLatestFrameLocked();

            if (latestFrame == null && !_hasFrame)
            {
                // First frame after session creation: wait briefly for FrameArrived.
                _frameReadyEvent.Wait(FirstFrameTimeoutMs);
                if (_sessionClosed)
                {
                    CleanupSessionLocked();
                    return false;
                }

                latestFrame = TryAcquireLatestFrameLocked();
            }

            if (latestFrame != null)
            {
                using (latestFrame)
                {
                    if (!CopyFrameToStagingLocked(latestFrame))
                    {
                        return false;
                    }

                    _hasFrame = true;
                }
            }

            return _hasFrame && _stagingTexturePtr != 0 && !_sessionClosed;
        }
        catch (COMException ex) when (IsDeviceLost(ex.HResult))
        {
            Log.Warn("CAPTURE", $"WGC device lost during capture (HRESULT=0x{ex.HResult:X8}). Resetting WGC state.");
            CleanupSessionLocked();
            CleanupDeviceLocked();
            return false;
        }
        catch (Exception ex)
        {
            Log.Warn("CAPTURE", $"WGC capture error for hwnd=0x{hwnd:X}: {ex.Message}");
            CleanupSessionLocked();
            return false;
        }
    }

    private Direct3D11CaptureFrame? TryAcquireLatestFrameLocked()
    {
        if (_framePool == null || _sessionClosed)
        {
            return null;
        }

        Direct3D11CaptureFrame? latest = null;
        while (true)
        {
            Direct3D11CaptureFrame? next = _framePool.TryGetNextFrame();
            if (next == null)
            {
                break;
            }

            latest?.Dispose();
            latest = next;
        }

        if (latest != null)
        {
            _frameReadyEvent.Reset();
        }

        return latest;
    }

    private bool InitializeSessionLocked(nint hwnd)
    {
        CleanupSessionLocked();

        if (!EnsureD3D11DeviceLocked())
        {
            return false;
        }

        GraphicsCaptureItem? item = CreateCaptureItemForWindow(hwnd);
        if (item == null || item.Size.Width <= 0 || item.Size.Height <= 0)
        {
            return false;
        }

        try
        {
            _captureItem = item;
            _captureItem.Closed += OnCaptureItemClosed;
            _lastContentSize = item.Size;
            _sessionClosed = false;
            _hasFrame = false;
            _frameReadyEvent.Reset();

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice!,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                _lastContentSize);
            _framePool.FrameArrived += OnFrameArrived;

            _session = _framePool.CreateCaptureSession(_captureItem);

            // Disable yellow capture border on Windows 11+ (IGraphicsCaptureSession3) when supported.
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
            {
                TryDisableCaptureBorder(_session);
            }

            // Disable cursor capture so mouse pointer never corrupts OCR.
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
            {
                try
                {
                    _session.IsCursorCaptureEnabled = false;
                }
                catch
                {
                    // Ignore on restricted/older builds.
                }
            }

            _session.StartCapture();
            _targetHwnd = hwnd;
            Log.Info("CAPTURE", $"WGC session started for hwnd=0x{hwnd:X} ({_lastContentSize.Width}x{_lastContentSize.Height})");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("CAPTURE", $"WGC session initialization failed for hwnd=0x{hwnd:X}: {ex.Message}");
            CleanupSessionLocked();
            return false;
        }
    }

    private bool EnsureD3D11DeviceLocked()
    {
        if (_d3dDevicePtr != 0 && _d3dContextPtr != 0 && _winrtDevice != null)
        {
            return true;
        }

        CleanupDeviceLocked();

        int hr = D3D11CreateDevice(
            0,
            D3DDriverTypeHardware,
            0,
            D3D11CreateDeviceBgraSupport,
            0,
            0,
            D3D11SdkVersion,
            out nint devicePtr,
            out _,
            out nint contextPtr);

        if (hr < 0 || devicePtr == 0 || contextPtr == 0)
        {
            Log.Warn("CAPTURE", $"D3D11CreateDevice failed (HRESULT=0x{hr:X8}).");
            if (devicePtr != 0) Marshal.Release(devicePtr);
            if (contextPtr != 0) Marshal.Release(contextPtr);
            return false;
        }

        nint dxgiDevicePtr = 0;
        nint winrtDevicePtr = 0;
        try
        {
            Guid iidDxgi = IidDxgiDevice;
            hr = Marshal.QueryInterface(devicePtr, ref iidDxgi, out dxgiDevicePtr);
            if (hr < 0 || dxgiDevicePtr == 0)
            {
                Log.Warn("CAPTURE", $"QueryInterface(IDXGIDevice) failed (HRESULT=0x{hr:X8}).");
                Marshal.Release(contextPtr);
                Marshal.Release(devicePtr);
                return false;
            }

            hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevicePtr, out winrtDevicePtr);
            if (hr < 0 || winrtDevicePtr == 0)
            {
                Log.Warn("CAPTURE", $"CreateDirect3D11DeviceFromDXGIDevice failed (HRESULT=0x{hr:X8}).");
                Marshal.Release(contextPtr);
                Marshal.Release(devicePtr);
                return false;
            }

            _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevicePtr);
            _d3dDevicePtr = devicePtr;
            _d3dContextPtr = contextPtr;

            // Bind vtable delegates once per device/context lifetime.
            _createTexture2D = GetVTableDelegate<CreateTexture2DDelegate>(_d3dDevicePtr, 5);
            _map = GetVTableDelegate<MapDelegate>(_d3dContextPtr, 14);
            _unmap = GetVTableDelegate<UnmapDelegate>(_d3dContextPtr, 15);
            _copyResource = GetVTableDelegate<CopyResourceDelegate>(_d3dContextPtr, 47);

            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("CAPTURE", $"Failed to initialize WGC D3D11 device: {ex.Message}");
            if (_d3dDevicePtr == 0 && devicePtr != 0) Marshal.Release(devicePtr);
            if (_d3dContextPtr == 0 && contextPtr != 0) Marshal.Release(contextPtr);
            CleanupDeviceLocked();
            return false;
        }
        finally
        {
            if (winrtDevicePtr != 0) Marshal.Release(winrtDevicePtr);
            if (dxgiDevicePtr != 0) Marshal.Release(dxgiDevicePtr);
        }
    }

    private static GraphicsCaptureItem? CreateCaptureItemForWindow(nint hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        nint hString = 0;
        nint factoryPtr = 0;
        nint itemPtr = 0;

        try
        {
            int hr = WindowsCreateString(className, (uint)className.Length, out hString);
            if (hr < 0 || hString == 0)
            {
                return null;
            }

            Guid iidInterop = IidGraphicsCaptureItemInterop;
            hr = RoGetActivationFactory(hString, ref iidInterop, out factoryPtr);
            if (hr < 0 || factoryPtr == 0)
            {
                return null;
            }

            var createForWindow = GetVTableDelegate<CreateForWindowDelegate>(factoryPtr, 3);
            Guid iidItem = IidGraphicsCaptureItem;
            hr = createForWindow(factoryPtr, hwnd, ref iidItem, out itemPtr);
            if (hr < 0 || itemPtr == 0)
            {
                return null;
            }

            return GraphicsCaptureItem.FromAbi(itemPtr);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (itemPtr != 0) Marshal.Release(itemPtr);
            if (factoryPtr != 0) Marshal.Release(factoryPtr);
            if (hString != 0) WindowsDeleteString(hString);
        }
    }

    private bool CopyFrameToStagingLocked(Direct3D11CaptureFrame frame)
    {
        SizeInt32 contentSize = frame.ContentSize;
        if (contentSize.Width <= 0 || contentSize.Height <= 0)
        {
            return false;
        }

        if (contentSize.Width != _lastContentSize.Width || contentSize.Height != _lastContentSize.Height)
        {
            _lastContentSize = contentSize;
            _framePool?.Recreate(
                _winrtDevice!,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                _lastContentSize);
        }

        nint surfacePtr = 0;
        nint accessPtr = 0;
        nint frameTexturePtr = 0;

        try
        {
            surfacePtr = MarshalInterface<IDirect3DSurface>.FromManaged(frame.Surface);
            if (surfacePtr == 0)
            {
                return false;
            }

            Guid iidAccess = IidDirect3DDxgiInterfaceAccess;
            int hr = Marshal.QueryInterface(surfacePtr, ref iidAccess, out accessPtr);
            if (hr < 0 || accessPtr == 0)
            {
                return false;
            }

            var getInterface = GetCachedVTableDelegate(accessPtr, 3, ref _cachedGetInterfaceFnPtr, ref _cachedGetInterface);
            Guid iidTex2D = IidD3D11Texture2D;
            hr = getInterface(accessPtr, ref iidTex2D, out frameTexturePtr);
            if (hr < 0 || frameTexturePtr == 0)
            {
                return false;
            }

            var getDesc = GetCachedVTableDelegate(frameTexturePtr, 10, ref _cachedGetDescFnPtr, ref _cachedGetDesc);
            getDesc(frameTexturePtr, out D3D11_TEXTURE2D_DESC srcDesc);

            int texWidth = (int)srcDesc.Width;
            int texHeight = (int)srcDesc.Height;
            if (texWidth <= 0 || texHeight <= 0)
            {
                return false;
            }

            if (!EnsureStagingTextureLocked(texWidth, texHeight))
            {
                return false;
            }

            _copyResource!(_d3dContextPtr, _stagingTexturePtr, frameTexturePtr);
            return true;
        }
        finally
        {
            if (frameTexturePtr != 0) Marshal.Release(frameTexturePtr);
            if (accessPtr != 0) Marshal.Release(accessPtr);
            if (surfacePtr != 0) Marshal.Release(surfacePtr);
        }
    }

    private bool EnsureStagingTextureLocked(int width, int height)
    {
        if (_stagingTexturePtr != 0 && _stagingWidth == width && _stagingHeight == height)
        {
            return true;
        }

        if (_stagingTexturePtr != 0)
        {
            Marshal.Release(_stagingTexturePtr);
            _stagingTexturePtr = 0;
            _stagingWidth = 0;
            _stagingHeight = 0;
        }

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11UsageStaging,
            BindFlags = 0,
            CPUAccessFlags = D3D11CpuAccessRead,
            MiscFlags = 0
        };

        int hr = _createTexture2D!(_d3dDevicePtr, ref desc, 0, out nint stagingPtr);
        if (hr < 0 || stagingPtr == 0)
        {
            if (IsDeviceLost(hr))
            {
                Log.Warn("CAPTURE", $"WGC staging texture creation failed with device lost (HRESULT=0x{hr:X8}).");
                CleanupSessionLocked();
                CleanupDeviceLocked();
            }
            return false;
        }

        _stagingTexturePtr = stagingPtr;
        _stagingWidth = width;
        _stagingHeight = height;
        return true;
    }

    private bool ReadStagingRegionLocked(int cropX, int cropY, int cropWidth, int cropHeight, byte[] destination)
    {
        if (_d3dContextPtr == 0 || _stagingTexturePtr == 0 || _map == null || _unmap == null)
        {
            return false;
        }

        int hr = _map(_d3dContextPtr, _stagingTexturePtr, 0, D3D11MapRead, 0, out D3D11_MAPPED_SUBRESOURCE mapped);
        if (hr < 0 || mapped.pData == 0)
        {
            if (IsDeviceLost(hr))
            {
                Log.Warn("CAPTURE", $"WGC Map failed with device lost (HRESULT=0x{hr:X8}).");
                CleanupSessionLocked();
                CleanupDeviceLocked();
            }
            return false;
        }

        try
        {
            int rowPitch = (int)mapped.RowPitch;
            int copyBytesPerRow = cropWidth * 4;
            int xByteOffset = cropX * 4;

            for (int row = 0; row < cropHeight; row++)
            {
                nint srcRowPtr = mapped.pData + ((cropY + row) * rowPitch) + xByteOffset;
                Marshal.Copy(srcRowPtr, destination, row * copyBytesPerRow, copyBytesPerRow);
            }

            return true;
        }
        finally
        {
            _unmap(_d3dContextPtr, _stagingTexturePtr, 0);
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        SignalFrameReadySafely();
    }

    private void OnCaptureItemClosed(GraphicsCaptureItem sender, object args)
    {
        _sessionClosed = true;
        SignalFrameReadySafely();
    }

    private void SignalFrameReadySafely()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _frameReadyEvent.Set();
        }
        catch (ObjectDisposedException)
        {
            // Dispose() raced with an in-flight WinRT threadpool callback; safe to ignore.
        }
    }

    private void CleanupSessionLocked()
    {
        if (_session != null)
        {
            try { _session.Dispose(); } catch { }
            _session = null;
        }

        if (_framePool != null)
        {
            try { _framePool.FrameArrived -= OnFrameArrived; } catch { }
            try { _framePool.Dispose(); } catch { }
            _framePool = null;
        }

        if (_captureItem != null)
        {
            try { _captureItem.Closed -= OnCaptureItemClosed; } catch { }
            _captureItem = null;
        }

        _targetHwnd = 0;
        _hasFrame = false;
        _sessionClosed = false;
        _frameReadyEvent.Reset();
    }

    private void CleanupDeviceLocked()
    {
        if (_stagingTexturePtr != 0)
        {
            Marshal.Release(_stagingTexturePtr);
            _stagingTexturePtr = 0;
        }
        _stagingWidth = 0;
        _stagingHeight = 0;

        if (_winrtDevice != null)
        {
            try { _winrtDevice.Dispose(); } catch { }
            _winrtDevice = null;
        }

        if (_d3dContextPtr != 0)
        {
            Marshal.Release(_d3dContextPtr);
            _d3dContextPtr = 0;
        }

        if (_d3dDevicePtr != 0)
        {
            Marshal.Release(_d3dDevicePtr);
            _d3dDevicePtr = 0;
        }

        _createTexture2D = null;
        _map = null;
        _unmap = null;
        _copyResource = null;
        _cachedGetInterfaceFnPtr = 0;
        _cachedGetInterface = null;
        _cachedGetDescFnPtr = 0;
        _cachedGetDesc = null;
    }

    private static void TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        nint sessionPtr = 0;
        nint session3Ptr = 0;
        try
        {
            sessionPtr = MarshalInspectable<GraphicsCaptureSession>.FromManaged(session);
            if (sessionPtr == 0) return;

            Guid iidSession3 = IidGraphicsCaptureSession3;
            int hr = Marshal.QueryInterface(sessionPtr, ref iidSession3, out session3Ptr);
            if (hr < 0 || session3Ptr == 0) return;

            // IGraphicsCaptureSession3 inherits IInspectable (6 slots):
            // slot 6 = get_IsBorderRequired, slot 7 = put_IsBorderRequired
            var putIsBorderRequired = GetVTableDelegate<PutBoolDelegate>(session3Ptr, 7);
            _ = putIsBorderRequired(session3Ptr, 0);
        }
        catch
        {
            // Ignore on restricted or pre-Windows 11 builds.
        }
        finally
        {
            if (session3Ptr != 0) Marshal.Release(session3Ptr);
            if (sessionPtr != 0) Marshal.Release(sessionPtr);
        }
    }

    private static bool IsDeviceLost(int hr) => hr == DxgiErrorDeviceRemoved || hr == DxgiErrorDeviceReset;

    private static TDelegate GetVTableDelegate<TDelegate>(nint comPtr, int slotIndex) where TDelegate : Delegate
    {
        nint vtable = Marshal.ReadIntPtr(comPtr);
        nint fnPtr = Marshal.ReadIntPtr(vtable, slotIndex * nint.Size);
        return Marshal.GetDelegateForFunctionPointer<TDelegate>(fnPtr);
    }

    private static TDelegate GetCachedVTableDelegate<TDelegate>(
        nint comPtr,
        int slotIndex,
        ref nint cachedFnPtr,
        ref TDelegate? cachedDelegate) where TDelegate : Delegate
    {
        nint vtable = Marshal.ReadIntPtr(comPtr);
        nint fnPtr = Marshal.ReadIntPtr(vtable, slotIndex * nint.Size);
        if (fnPtr != cachedFnPtr || cachedDelegate == null)
        {
            cachedFnPtr = fnPtr;
            cachedDelegate = Marshal.GetDelegateForFunctionPointer<TDelegate>(fnPtr);
        }

        return cachedDelegate;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CleanupSessionLocked();
            CleanupDeviceLocked();
            _pixelBuffer = Array.Empty<byte>();
            _cropBuffer = Array.Empty<byte>();
            _frameReadyEvent.Dispose();
        }
    }

    #region Native Interop Declarations

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE
    {
        public nint pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForWindowDelegate(nint thisPtr, nint window, ref Guid iid, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetInterfaceDelegate(nint thisPtr, ref Guid iid, out nint result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(nint thisPtr, ref D3D11_TEXTURE2D_DESC desc, nint initialData, out nint texture2D);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapDelegate(nint thisPtr, nint resource, uint subresource, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mappedResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapDelegate(nint thisPtr, nint resource, uint subresource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(nint thisPtr, nint dstResource, nint srcResource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetTexture2DDescDelegate(nint thisPtr, out D3D11_TEXTURE2D_DESC desc);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutBoolDelegate(nint thisPtr, byte value);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(
        nint pAdapter,
        int driverType,
        nint software,
        uint flags,
        nint pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out uint pFeatureLevel,
        out nint ppImmediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(
        nint dxgiDevice,
        out nint graphicsDevice);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    #endregion
}
