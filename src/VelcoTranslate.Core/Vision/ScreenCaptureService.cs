using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

public enum ScreenCaptureMode
{
    AutoWgcWithGdiFallback = 0,
    GdiOnly = 1
}

/// <summary>
/// Public screen capture facade coordinating modern Windows.Graphics.Capture (WGC)
/// with automatic fallback to GDI BitBlt/PrintWindow.
/// Preserves all legacy public signatures for full backward compatibility.
/// </summary>
public class ScreenCaptureService : IDisposable
{
    internal const int ConsecutiveFailureFallbackThreshold = 3;

    private readonly IScreenCaptureProvider _wgcProvider;
    private readonly IScreenCaptureProvider _gdiProvider;
    private readonly object _stateLock = new();

    private ScreenCaptureMode _mode = ScreenCaptureMode.AutoWgcWithGdiFallback;
    private nint _lastTargetHwnd;
    private int _consecutiveWgcFailures;
    private bool _wgcFallbackActive;
    private bool _loggedUnsupportedWgc;
    private bool _loggedWgcActiveForTarget;
    private bool _disposed;

    public ScreenCaptureService()
        : this(new WgcScreenCaptureProvider(), new GdiScreenCaptureProvider())
    {
    }

    public ScreenCaptureService(IScreenCaptureProvider wgcProvider, IScreenCaptureProvider gdiProvider)
    {
        _wgcProvider = wgcProvider ?? throw new ArgumentNullException(nameof(wgcProvider));
        _gdiProvider = gdiProvider ?? throw new ArgumentNullException(nameof(gdiProvider));
    }

    public ScreenCaptureMode Mode
    {
        get
        {
            lock (_stateLock)
            {
                return _mode;
            }
        }
        set
        {
            lock (_stateLock)
            {
                if (_mode == value) return;
                _mode = value;
                if (_mode == ScreenCaptureMode.AutoWgcWithGdiFallback)
                {
                    _wgcFallbackActive = false;
                    _consecutiveWgcFailures = 0;
                    _loggedWgcActiveForTarget = false;
                }

                Log.Info("CAPTURE", $"ScreenCaptureMode changed to {_mode}");
            }
        }
    }

    public bool IsWgcFallbackActive
    {
        get
        {
            lock (_stateLock)
            {
                return _wgcFallbackActive;
            }
        }
    }

    public string ActiveWindowProviderName
    {
        get
        {
            lock (_stateLock)
            {
                if (_mode == ScreenCaptureMode.GdiOnly || _wgcFallbackActive || !_wgcProvider.IsSupported)
                {
                    return _gdiProvider.ProviderName;
                }

                return _wgcProvider.ProviderName;
            }
        }
    }

    public void ResetFallback()
    {
        lock (_stateLock)
        {
            _wgcFallbackActive = false;
            _consecutiveWgcFailures = 0;
            _loggedWgcActiveForTarget = false;
        }
    }

    /// <summary>
    /// Captures the specified desktop region directly into a 32-bit BGRA byte array via GDI.
    /// Desktop region capture (hwnd == 0) always uses GDI directly.
    /// </summary>
    public byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        if (_disposed)
        {
            actualWidth = 0;
            actualHeight = 0;
            return null;
        }

        return _gdiProvider.CaptureRegionBgra(region, out actualWidth, out actualHeight);
    }

    /// <summary>
    /// Captures the target window into a 32-bit BGRA byte array.
    /// Uses WGC first when Mode == AutoWgcWithGdiFallback, automatically falling back to GDI on failure.
    /// </summary>
    public byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (_disposed || hwnd == 0)
        {
            return null;
        }

        if (ShouldUseWgc(hwnd))
        {
            try
            {
                byte[]? wgcFrame = _wgcProvider.CaptureWindowBgra(hwnd, out int wgcWidth, out int wgcHeight);
                if (wgcFrame != null && wgcWidth > 0 && wgcHeight > 0)
                {
                    if (!IsFrameBlack(wgcFrame, wgcWidth, wgcHeight))
                    {
                        RecordWgcSuccess(hwnd);
                        actualWidth = wgcWidth;
                        actualHeight = wgcHeight;
                        return wgcFrame;
                    }

                    if (HasVerifiedWgcForTarget(hwnd))
                    {
                        ResetConsecutiveWgcFailures();
                        actualWidth = wgcWidth;
                        actualHeight = wgcHeight;
                        return wgcFrame;
                    }

                    RecordWgcFailure(hwnd, "initial black frame");
                }
                else
                {
                    RecordWgcFailure(hwnd, "empty or null frame");
                }
            }
            catch (Exception ex)
            {
                TriggerImmediateWgcFallback(hwnd, $"exception: {ex.Message}");
            }
        }

        return _gdiProvider.CaptureWindowBgra(hwnd, out actualWidth, out actualHeight);
    }

    /// <summary>
    /// Captures the target window and crops to the screen-space subtitle ROI mapped via ClientToScreen.
    /// Uses WGC first when Mode == AutoWgcWithGdiFallback, automatically falling back to GDI if WGC
    /// is unsupported, fails to initialize, loses device, or returns 3 consecutive null/empty or initial black frames.
    /// Once WGC has delivered at least one non-black frame for the target HWND, black cropped ROIs are treated
    /// as normal dark scenes/letterboxes and returned directly without triggering GDI fallback.
    /// </summary>
    public byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int w, out int h)
    {
        w = 0;
        h = 0;

        if (_disposed || hwnd == 0 || !region.IsValid)
        {
            return null;
        }

        if (ShouldUseWgc(hwnd))
        {
            try
            {
                byte[]? wgcFrame = _wgcProvider.CaptureWindowRegionBgra(hwnd, region, out int wgcWidth, out int wgcHeight);
                if (wgcFrame != null && wgcWidth > 0 && wgcHeight > 0)
                {
                    if (!IsFrameBlack(wgcFrame, wgcWidth, wgcHeight))
                    {
                        RecordWgcSuccess(hwnd);
                        w = wgcWidth;
                        h = wgcHeight;
                        return wgcFrame;
                    }

                    if (HasVerifiedWgcForTarget(hwnd))
                    {
                        ResetConsecutiveWgcFailures();
                        w = wgcWidth;
                        h = wgcHeight;
                        return wgcFrame;
                    }

                    RecordWgcFailure(hwnd, "initial black frame");
                }
                else
                {
                    RecordWgcFailure(hwnd, "empty or null frame");
                }
            }
            catch (Exception ex)
            {
                TriggerImmediateWgcFallback(hwnd, $"exception: {ex.Message}");
            }
        }

        return _gdiProvider.CaptureWindowRegionBgra(hwnd, region, out w, out h);
    }

    /// <summary>
    /// Maps a screen-space subtitle ROI to client-area coordinates using the window's client origin
    /// (retrieved via Win32 ClientToScreen), then clamps to the client bounds. This correctly handles
    /// negative monitor coordinates (multi-monitor setups) and title-bar / border offsets.
    /// </summary>
    public static SubtitleRegion MapScreenRoiToClient(
        SubtitleRegion screenRoi,
        int clientOriginX,
        int clientOriginY,
        int clientWidth,
        int clientHeight)
    {
        int relX = screenRoi.X - clientOriginX;
        int relY = screenRoi.Y - clientOriginY;

        int clampedX = Math.Clamp(relX, 0, clientWidth);
        int clampedY = Math.Clamp(relY, 0, clientHeight);

        int right = Math.Clamp(screenRoi.X + screenRoi.Width - clientOriginX, 0, clientWidth);
        int bottom = Math.Clamp(screenRoi.Y + screenRoi.Height - clientOriginY, 0, clientHeight);

        int cropWidth = right - clampedX;
        int cropHeight = bottom - clampedY;

        return new SubtitleRegion(clampedX, clampedY, Math.Max(0, cropWidth), Math.Max(0, cropHeight));
    }

    /// <summary>
    /// Centralized BitBlt helper enforcing SRCCOPY-only raster operation so transparent layered
    /// overlay windows (e.g. SubtitleOverlayWindow) are never captured into the OCR buffer.
    /// </summary>
    internal static bool BitBltSrcCopy(
        nint hdcDest,
        int xDest,
        int yDest,
        int width,
        int height,
        nint hdcSrc,
        int xSrc,
        int ySrc)
    {
        return NativeMethods.BitBlt(
            hdcDest,
            xDest,
            yDest,
            width,
            height,
            hdcSrc,
            xSrc,
            ySrc,
            NativeMethods.SRCCOPY);
    }

    internal static bool IsFrameBlack(byte[]? buffer, int width, int height)
    {
        if (buffer == null || width <= 0 || height <= 0 || buffer.Length < width * height * 4)
        {
            return true;
        }

        int stride = width * 4;
        for (int y = 0; y < height; y++)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < stride; x += 4)
            {
                // BGRA layout: B, G, R, A — any non-zero channel means the frame is not black.
                if (buffer[rowOffset + x] != 0 ||
                    buffer[rowOffset + x + 1] != 0 ||
                    buffer[rowOffset + x + 2] != 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool ShouldUseWgc(nint hwnd)
    {
        lock (_stateLock)
        {
            if (_mode == ScreenCaptureMode.GdiOnly)
            {
                return false;
            }

            if (hwnd != _lastTargetHwnd)
            {
                _lastTargetHwnd = hwnd;
                _wgcFallbackActive = false;
                _consecutiveWgcFailures = 0;
                _loggedWgcActiveForTarget = false;
            }

            if (!_wgcProvider.IsSupported)
            {
                if (!_loggedUnsupportedWgc)
                {
                    _loggedUnsupportedWgc = true;
                    Log.Warn("CAPTURE", $"[TRACE][CAPTURE] WGC unsupported, switching to {_gdiProvider.ProviderName}");
                }

                _wgcFallbackActive = true;
                return false;
            }

            return !_wgcFallbackActive;
        }
    }

    private bool HasVerifiedWgcForTarget(nint hwnd)
    {
        lock (_stateLock)
        {
            return _loggedWgcActiveForTarget && _lastTargetHwnd == hwnd;
        }
    }

    private void ResetConsecutiveWgcFailures()
    {
        lock (_stateLock)
        {
            _consecutiveWgcFailures = 0;
        }
    }

    private void RecordWgcSuccess(nint hwnd)
    {
        lock (_stateLock)
        {
            _consecutiveWgcFailures = 0;
            if (!_loggedWgcActiveForTarget)
            {
                _loggedWgcActiveForTarget = true;
                Log.Info("CAPTURE", $"[TRACE][CAPTURE] WGC activated: provider={_wgcProvider.ProviderName} hwnd=0x{hwnd:X}");
            }
        }
    }

    private void RecordWgcFailure(nint hwnd, string reason)
    {
        lock (_stateLock)
        {
            _consecutiveWgcFailures++;
            if (_consecutiveWgcFailures >= ConsecutiveFailureFallbackThreshold && !_wgcFallbackActive)
            {
                _wgcFallbackActive = true;
                Log.Warn(
                    "CAPTURE",
                    $"[TRACE][CAPTURE] WGC->GDI fallback: failures={_consecutiveWgcFailures}/{ConsecutiveFailureFallbackThreshold} reason={reason} hwnd=0x{hwnd:X} provider={_gdiProvider.ProviderName}");
            }
            else if (!_wgcFallbackActive)
            {
                Log.Warn(
                    "CAPTURE",
                    $"[TRACE][CAPTURE] WGC failure {_consecutiveWgcFailures}/{ConsecutiveFailureFallbackThreshold} ({reason}) hwnd=0x{hwnd:X}");
            }
        }
    }

    private void TriggerImmediateWgcFallback(nint hwnd, string reason)
    {
        lock (_stateLock)
        {
            _consecutiveWgcFailures = ConsecutiveFailureFallbackThreshold;
            if (!_wgcFallbackActive)
            {
                _wgcFallbackActive = true;
                Log.Warn(
                    "CAPTURE",
                    $"[TRACE][CAPTURE] WGC->GDI immediate fallback: reason={reason} hwnd=0x{hwnd:X} provider={_gdiProvider.ProviderName}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wgcProvider.Dispose();
        _gdiProvider.Dispose();
    }
}
