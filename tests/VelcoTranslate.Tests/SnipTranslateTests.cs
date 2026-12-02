using System.Collections.Generic;
using VelcoTranslate.Core.Interop;
using Xunit;

namespace VelcoTranslate.Tests;

public class SnipTranslateTests
{
    [Fact]
    public void GlobalHotkeyService_F7SnipTranslate_WorksAcrossAllThreeLayersWithDebounce()
    {
        long ticks = 0;
        const long freq = 1000;
        bool f7Down = false;

        using var service = new GlobalHotkeyService(
            keyStateReader: vk => vk == (int)NativeMethods.VK_F7 && f7Down ? unchecked((short)0x8000) : (short)0,
            timestampProvider: () => ticks,
            timestampFrequency: freq,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // Layer 1: WM_HOTKEY
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdF7));
        Assert.Single(triggered);
        Assert.Equal(GlobalHotkeyAction.SnipTranslate, triggered[0]);

        // Debounced within 250ms
        ticks = 100;
        Assert.False(service.HandleLowLevelKeyDown(NativeMethods.VK_F7));

        // Layer 2 after debounce
        ticks = 300;
        Assert.True(service.HandleLowLevelKeyDown(NativeMethods.VK_F7));
        Assert.Equal(2, triggered.Count);

        // Layer 3 rising edge
        ticks = 600;
        f7Down = true;
        service.PollKeyStates();
        Assert.Equal(3, triggered.Count);
        Assert.All(triggered, a => Assert.Equal(GlobalHotkeyAction.SnipTranslate, a));
    }
}
