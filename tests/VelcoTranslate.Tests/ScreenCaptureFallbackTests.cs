using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class ScreenCaptureFallbackTests
{
    private static readonly SubtitleRegion ValidRegion = new(100, 100, 64, 32);
    private const nint TargetHwnd1 = 0x1234;
    private const nint TargetHwnd2 = 0x5678;

    private static byte[] CreateNonBlackFrame(int width, int height, byte b = 10, byte g = 20, byte r = 200, byte a = 255)
    {
        var buffer = new byte[width * height * 4];
        buffer[0] = b;
        buffer[1] = g;
        buffer[2] = r;
        buffer[3] = a;
        return buffer;
    }

    private static byte[] CreateBlackFrame(int width, int height)
    {
        // All RGB channels zero (even with alpha = 255, frame is considered black).
        var buffer = new byte[width * height * 4];
        for (int i = 3; i < buffer.Length; i += 4)
        {
            buffer[i] = 255;
        }
        return buffer;
    }

    private sealed class FakeCaptureProvider : IScreenCaptureProvider
    {
        public string ProviderName { get; }
        public bool IsSupported { get; set; } = true;

        public int RegionCalls { get; private set; }
        public int WindowCalls { get; private set; }
        public int WindowRegionCalls { get; private set; }
        public bool Disposed { get; private set; }

        public Func<SubtitleRegion, (byte[]? Buffer, int Width, int Height)>? OnCaptureRegion { get; set; }
        public Func<nint, (byte[]? Buffer, int Width, int Height)>? OnCaptureWindow { get; set; }
        public Func<nint, SubtitleRegion, (byte[]? Buffer, int Width, int Height)>? OnCaptureWindowRegion { get; set; }

        public FakeCaptureProvider(string name)
        {
            ProviderName = name;
        }

        public byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight)
        {
            RegionCalls++;
            if (OnCaptureRegion != null)
            {
                var res = OnCaptureRegion(region);
                actualWidth = res.Width;
                actualHeight = res.Height;
                return res.Buffer;
            }

            actualWidth = region.Width;
            actualHeight = region.Height;
            return CreateNonBlackFrame(region.Width, region.Height);
        }

        public byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight)
        {
            WindowCalls++;
            if (OnCaptureWindow != null)
            {
                var res = OnCaptureWindow(hwnd);
                actualWidth = res.Width;
                actualHeight = res.Height;
                return res.Buffer;
            }

            actualWidth = 64;
            actualHeight = 32;
            return CreateNonBlackFrame(64, 32);
        }

        public byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int actualWidth, out int actualHeight)
        {
            WindowRegionCalls++;
            if (OnCaptureWindowRegion != null)
            {
                var res = OnCaptureWindowRegion(hwnd, region);
                actualWidth = res.Width;
                actualHeight = res.Height;
                return res.Buffer;
            }

            actualWidth = region.Width;
            actualHeight = region.Height;
            return CreateNonBlackFrame(region.Width, region.Height);
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    [Fact]
    public void AutoMode_UsesWgcFirst_ForTargetWindowRegionCapture()
    {
        var wgcFrame = CreateNonBlackFrame(64, 32, r: 222);
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (_, _) => (wgcFrame, 64, 32)
        };
        var gdi = new FakeCaptureProvider("GDI");

        using var service = new ScreenCaptureService(wgc, gdi);
        Assert.Equal(ScreenCaptureMode.AutoWgcWithGdiFallback, service.Mode);

        byte[]? result = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out int w, out int h);

        Assert.Same(wgcFrame, result);
        Assert.Equal(64, w);
        Assert.Equal(32, h);
        Assert.Equal(1, wgc.WindowRegionCalls);
        Assert.Equal(0, gdi.WindowRegionCalls);
        Assert.False(service.IsWgcFallbackActive);
        Assert.Equal("WGC", service.ActiveWindowProviderName);
    }

    [Fact]
    public void DesktopRegionCapture_AlwaysUsesGdiDirectly_NeverCallsWgc()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, g: 180);
        var wgc = new FakeCaptureProvider("WGC");
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureRegion = _ => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        byte[]? result = service.CaptureRegionBgra(ValidRegion, out int w, out int h);

        Assert.Same(gdiFrame, result);
        Assert.Equal(64, w);
        Assert.Equal(32, h);
        Assert.Equal(0, wgc.RegionCalls);
        Assert.Equal(1, gdi.RegionCalls);
    }

    [Fact]
    public void GdiOnlyMode_BypassesWgcCompletely()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, b: 190);
        var wgc = new FakeCaptureProvider("WGC") { IsSupported = true };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32),
            OnCaptureWindow = _ => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi)
        {
            Mode = ScreenCaptureMode.GdiOnly
        };

        Assert.Equal("GDI", service.ActiveWindowProviderName);

        byte[]? roiResult = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out int rw, out int rh);
        byte[]? winResult = service.CaptureWindowBgra(TargetHwnd1, out int ww, out int wh);

        Assert.Same(gdiFrame, roiResult);
        Assert.Same(gdiFrame, winResult);
        Assert.Equal(64, rw);
        Assert.Equal(32, rh);
        Assert.Equal(64, ww);
        Assert.Equal(32, wh);
        Assert.Equal(0, wgc.WindowRegionCalls);
        Assert.Equal(0, wgc.WindowCalls);
        Assert.Equal(1, gdi.WindowRegionCalls);
        Assert.Equal(1, gdi.WindowCalls);
    }

    [Fact]
    public void AutoMode_FallsBackImmediately_WhenWgcIsUnsupported()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, r: 150);
        var wgc = new FakeCaptureProvider("WGC") { IsSupported = false };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        byte[]? result = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out int w, out int h);

        Assert.Same(gdiFrame, result);
        Assert.Equal(64, w);
        Assert.Equal(32, h);
        Assert.Equal(0, wgc.WindowRegionCalls);
        Assert.Equal(1, gdi.WindowRegionCalls);
        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal("GDI", service.ActiveWindowProviderName);
    }

    [Fact]
    public void AutoMode_FallsBackToGdi_AfterThreeConsecutiveBlackFrames()
    {
        var blackFrame = CreateBlackFrame(64, 32);
        var gdiFrame = CreateNonBlackFrame(64, 32, g: 240);

        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (_, _) => (blackFrame, 64, 32)
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        // Frames 1 & 2: WGC attempted, returns black -> GDI used for frame, fallback not latched yet.
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.False(service.IsWgcFallbackActive);
        Assert.Equal(1, wgc.WindowRegionCalls);

        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.False(service.IsWgcFallbackActive);
        Assert.Equal(2, wgc.WindowRegionCalls);

        // Frame 3: 3rd consecutive black frame latches GDI fallback.
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal("GDI", service.ActiveWindowProviderName);
        Assert.Equal(3, wgc.WindowRegionCalls);

        // Frame 4: WGC is no longer called; GDI serves directly.
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Equal(3, wgc.WindowRegionCalls);
        Assert.Equal(4, gdi.WindowRegionCalls);
    }

    [Fact]
    public void AutoMode_FallsBackToGdi_AfterThreeConsecutiveEmptyFrames()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, b: 255);
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (_, _) => (null, 0, 0)
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        for (int i = 0; i < 3; i++)
        {
            Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        }

        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal(3, wgc.WindowRegionCalls);

        // Next call skips WGC completely.
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Equal(3, wgc.WindowRegionCalls);
        Assert.Equal(4, gdi.WindowRegionCalls);
    }

    [Fact]
    public void AutoMode_ResetsFailureCounter_WhenValidWgcFrameArrives()
    {
        var validWgcFrame = CreateNonBlackFrame(64, 32, r: 255);
        var gdiFrame = CreateNonBlackFrame(64, 32, g: 255);

        int callIndex = 0;
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (_, _) =>
            {
                callIndex++;
                // Calls 1, 2 null; call 3 valid; calls 4, 5 null -> never 3 consecutive.
                return callIndex == 3 ? (validWgcFrame, 64, 32) : (null, 0, 0);
            }
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Same(validWgcFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));

        Assert.False(service.IsWgcFallbackActive);
        Assert.Equal(5, wgc.WindowRegionCalls);
    }

    [Fact]
    public void AutoMode_DarkRoiAfterVerifiedWgcFrame_DoesNotFallbackToGdi_WhileNullAndInitialBlackStillDo()
    {
        var validWgcFrame = CreateNonBlackFrame(64, 32, r: 230);
        var blackFrame = CreateBlackFrame(64, 32);
        var gdiFrame = CreateNonBlackFrame(64, 32, g: 230);

        int step = 0;
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (hwnd, _) =>
            {
                if (hwnd == TargetHwnd2)
                {
                    // New target HWND returns black frames before any valid non-black frame.
                    return (blackFrame, 64, 32);
                }

                step++;
                if (step == 1) return (validWgcFrame, 64, 32);
                if (step <= 6) return (blackFrame, 64, 32); // 5 consecutive black ROI frames
                return (null, 0, 0); // 3 consecutive null frames -> should trigger fallback
            }
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        // 1. Deliver initial valid non-black frame for TargetHwnd1 -> WGC verified active.
        Assert.Same(validWgcFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out int w0, out int h0));
        Assert.Equal(64, w0);
        Assert.Equal(32, h0);
        Assert.False(service.IsWgcFallbackActive);

        // 2. Five consecutive black ROI frames must return WGC blackFrame directly without GDI fallback.
        for (int i = 0; i < 5; i++)
        {
            byte[]? darkResult = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out int dw, out int dh);
            Assert.Same(blackFrame, darkResult);
            Assert.Equal(64, dw);
            Assert.Equal(32, dh);
            Assert.False(service.IsWgcFallbackActive);
            Assert.Equal("WGC", service.ActiveWindowProviderName);
        }
        Assert.Equal(0, gdi.WindowRegionCalls);

        // 3. Three consecutive null frames on TargetHwnd1 still trigger GDI fallback.
        for (int i = 0; i < 3; i++)
        {
            Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _));
        }
        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal("GDI", service.ActiveWindowProviderName);

        // 4. Switching to TargetHwnd2 resets state; 3 initial black frames before any valid frame still trigger GDI fallback.
        for (int i = 0; i < 3; i++)
        {
            Assert.Same(gdiFrame, service.CaptureWindowRegionBgra(TargetHwnd2, ValidRegion, out _, out _));
        }
        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal("GDI", service.ActiveWindowProviderName);
    }

    [Fact]
    public void AutoMode_FallsBackImmediately_WhenWgcThrowsException()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, r: 120);
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (_, _) => throw new InvalidOperationException("Simulated DXGI_ERROR_DEVICE_REMOVED")
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        byte[]? first = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _);
        byte[]? second = service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _);

        Assert.Same(gdiFrame, first);
        Assert.Same(gdiFrame, second);
        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal(1, wgc.WindowRegionCalls);
        Assert.Equal(2, gdi.WindowRegionCalls);
    }

    [Fact]
    public void AutoMode_RetriesWgc_WhenTargetWindowChanges()
    {
        var blackFrame = CreateBlackFrame(64, 32);
        var validWgcFrame = CreateNonBlackFrame(64, 32, r: 210);
        var gdiFrame = CreateNonBlackFrame(64, 32, g: 210);

        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindowRegion = (hwnd, _) => hwnd == TargetHwnd1
                ? (blackFrame, 64, 32)
                : (validWgcFrame, 64, 32)
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindowRegion = (_, _) => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        // Trigger fallback on TargetHwnd1
        for (int i = 0; i < 3; i++)
        {
            service.CaptureWindowRegionBgra(TargetHwnd1, ValidRegion, out _, out _);
        }
        Assert.True(service.IsWgcFallbackActive);

        // Switch to TargetHwnd2 -> WGC is retried and succeeds
        byte[]? result = service.CaptureWindowRegionBgra(TargetHwnd2, ValidRegion, out _, out _);
        Assert.Same(validWgcFrame, result);
        Assert.False(service.IsWgcFallbackActive);
        Assert.Equal("WGC", service.ActiveWindowProviderName);
    }

    [Fact]
    public void AutoMode_CaptureWindowBgra_AlsoFallsBackToGdiOnFailure()
    {
        var gdiFrame = CreateNonBlackFrame(64, 32, b: 140);
        var wgc = new FakeCaptureProvider("WGC")
        {
            OnCaptureWindow = _ => (null, 0, 0)
        };
        var gdi = new FakeCaptureProvider("GDI")
        {
            OnCaptureWindow = _ => (gdiFrame, 64, 32)
        };

        using var service = new ScreenCaptureService(wgc, gdi);

        for (int i = 0; i < 4; i++)
        {
            Assert.Same(gdiFrame, service.CaptureWindowBgra(TargetHwnd1, out int w, out int h));
            Assert.Equal(64, w);
            Assert.Equal(32, h);
        }

        Assert.True(service.IsWgcFallbackActive);
        Assert.Equal(3, wgc.WindowCalls);
        Assert.Equal(4, gdi.WindowCalls);
    }

    [Fact]
    public void WgcProvider_HandlesInvalidOrZeroHwnd_WithoutThrowing()
    {
        using var wgc = new WgcScreenCaptureProvider();

        Assert.Null(wgc.CaptureWindowBgra(0, out int w1, out int h1));
        Assert.Equal(0, w1);
        Assert.Equal(0, h1);

        Assert.Null(wgc.CaptureWindowRegionBgra(0, ValidRegion, out int w2, out int h2));
        Assert.Equal(0, w2);
        Assert.Equal(0, h2);

        // Invalid non-existent HWND should fail gracefully and return null
        Assert.Null(wgc.CaptureWindowRegionBgra(new nint(0x7FFF0001), ValidRegion, out int w3, out int h3));
        Assert.Equal(0, w3);
        Assert.Equal(0, h3);
    }

    [Fact]
    public void Dispose_DisposesBothProviders()
    {
        var wgc = new FakeCaptureProvider("WGC");
        var gdi = new FakeCaptureProvider("GDI");
        var service = new ScreenCaptureService(wgc, gdi);

        service.Dispose();

        Assert.True(wgc.Disposed);
        Assert.True(gdi.Disposed);
    }
}
