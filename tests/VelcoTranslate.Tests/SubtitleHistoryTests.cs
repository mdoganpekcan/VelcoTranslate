using System;
using System.Collections.Generic;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Text;
using Xunit;

namespace VelcoTranslate.Tests;

public class SubtitleHistoryTests
{
    [Fact]
    public void SubtitleHistoryBuffer_EnforcesCapacityDeduplicatesAndSearches()
    {
        var buffer = new SubtitleHistoryBuffer(capacity: 3);
        int changedCount = 0;
        buffer.Changed += () => changedCount++;

        buffer.Add("Hello!", "Merhaba!", "Gemini", 120, false);
        // Back-to-back duplicate should be suppressed
        buffer.Add("Hello!", "Merhaba!", "Gemini", 120, false);
        Assert.Equal(1, buffer.Count);
        Assert.Equal(1, changedCount);

        buffer.Add("Open the door.", "Kapıyı aç.", "Gemini", 140, false);
        buffer.Add("Watch out!", "Dikkat et!", "Gemini", 110, false);
        buffer.Add("Run away!", "Kaç!", "Gemini", 100, false); // Evicts Hello!

        Assert.Equal(3, buffer.Count);

        var newest = buffer.GetSnapshot(newestFirst: true);
        Assert.Equal("Run away!", newest[0].SourceText);
        Assert.Equal("Open the door.", newest[2].SourceText);

        var searchByTarget = buffer.Search("kapı", newestFirst: true);
        Assert.Single(searchByTarget);
        Assert.Equal("Open the door.", searchByTarget[0].SourceText);

        var searchBySource = buffer.Search("watch", newestFirst: true);
        Assert.Single(searchBySource);
        Assert.Equal("Dikkat et!", searchBySource[0].TranslatedText);

        buffer.Clear();
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void GlobalHotkeyService_F11ToggleHistory_WorksAcrossAllThreeLayersWithDebounce()
    {
        long ticks = 0;
        const long freq = 1000; // 1 tick = 1 ms
        bool f11Down = false;

        using var service = new GlobalHotkeyService(
            keyStateReader: vk => vk == (int)NativeMethods.VK_F11 && f11Down ? unchecked((short)0x8000) : (short)0,
            timestampProvider: () => ticks,
            timestampFrequency: freq,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // Layer 1: WM_HOTKEY
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdF11));
        Assert.Single(triggered);
        Assert.Equal(GlobalHotkeyAction.ToggleHistory, triggered[0]);

        // Debounced within 250ms on Layer 2
        ticks = 100;
        Assert.False(service.HandleLowLevelKeyDown(NativeMethods.VK_F11));
        Assert.Single(triggered);

        // Layer 2 after debounce
        ticks = 300;
        Assert.True(service.HandleLowLevelKeyDown(NativeMethods.VK_F11));
        Assert.Equal(2, triggered.Count);

        // Layer 3 polling rising edge after debounce
        ticks = 600;
        f11Down = true;
        service.PollKeyStates();
        Assert.Equal(3, triggered.Count);
        Assert.All(triggered, a => Assert.Equal(GlobalHotkeyAction.ToggleHistory, a));
    }
}
