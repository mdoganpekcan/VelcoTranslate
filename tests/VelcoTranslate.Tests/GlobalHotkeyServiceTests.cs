using VelcoTranslate.Core.Interop;
using Xunit;

namespace VelcoTranslate.Tests;

public class GlobalHotkeyServiceTests
{
    private const long FrequencyMs = 1000L; // 1 tick == 1 ms for deterministic tests

    [Fact]
    public void SharedDebounce_SameKeyFromAllThreeLayersWithin250ms_TriggersStrictlyOnce()
    {
        long nowMs = 1000;
        var keyStates = new Dictionary<int, short>
        {
            [(int)NativeMethods.VK_F8] = unchecked((short)0x8000)
        };

        using var service = new GlobalHotkeyService(
            vk => keyStates.TryGetValue(vk, out var state) ? state : (short)0,
            () => nowMs,
            FrequencyMs,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // Layer 1: WM_HOTKEY at t=1000ms
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdF8));

        // Layer 2: WH_KEYBOARD_LL at t=1010ms
        nowMs = 1010;
        Assert.False(service.HandleLowLevelKeyDown(NativeMethods.VK_F8));

        // Layer 3: GetAsyncKeyState rising edge at t=1050ms
        nowMs = 1050;
        service.PollKeyStates();

        // Still within 250ms at t=1249ms
        nowMs = 1249;
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdF8));

        Assert.Single(triggered);
        Assert.Equal(GlobalHotkeyAction.ToggleEngine, triggered[0]);
    }

    [Fact]
    public void PollKeyStates_HoldingKeyDownAcrossMultiplePolls_TriggersOnlyOnInitialRisingEdge()
    {
        long nowMs = 1000;
        short f8State = 0;

        using var service = new GlobalHotkeyService(
            vk => vk == (int)NativeMethods.VK_F8 ? f8State : (short)0,
            () => nowMs,
            FrequencyMs,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // Key is initially up
        service.PollKeyStates();
        Assert.Empty(triggered);

        // Key pressed down (rising edge)
        f8State = unchecked((short)0x8000);
        service.PollKeyStates();
        Assert.Single(triggered);

        // Key remains held down well past 250ms debounce window
        nowMs = 1100;
        service.PollKeyStates();
        nowMs = 1500;
        service.PollKeyStates();
        nowMs = 2500;
        service.PollKeyStates();

        Assert.Single(triggered);
        Assert.Equal(GlobalHotkeyAction.ToggleEngine, triggered[0]);
    }

    [Fact]
    public void PollKeyStates_ReleaseAndPressAgainAfter250ms_TriggersAgain()
    {
        long nowMs = 1000;
        short f9State = 0;

        using var service = new GlobalHotkeyService(
            vk => vk == (int)NativeMethods.VK_F9 ? f9State : (short)0,
            () => nowMs,
            FrequencyMs,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // First press at t=1000ms
        f9State = unchecked((short)0x8000);
        service.PollKeyStates();
        Assert.Single(triggered);

        // Release at t=1050ms
        nowMs = 1050;
        f9State = 0;
        service.PollKeyStates();

        // Press again too early (t=1200ms < 1250ms) -> debounced
        nowMs = 1200;
        f9State = unchecked((short)0x8000);
        service.PollKeyStates();
        Assert.Single(triggered);

        // Release at t=1220ms
        nowMs = 1220;
        f9State = 0;
        service.PollKeyStates();

        // Press again at t=1250ms (>= 250ms after t=1000ms) -> triggers again
        nowMs = 1250;
        f9State = unchecked((short)0x8000);
        service.PollKeyStates();

        Assert.Equal(2, triggered.Count);
        Assert.All(triggered, a => Assert.Equal(GlobalHotkeyAction.SelectRoi, a));
    }

    [Fact]
    public void DistinctKeys_F8ThenF9Within50ms_BothTriggerIndependently()
    {
        long nowMs = 5000;
        var keyStates = new Dictionary<int, short>();

        using var service = new GlobalHotkeyService(
            vk => keyStates.TryGetValue(vk, out var state) ? state : (short)0,
            () => nowMs,
            FrequencyMs,
            debounceMs: 250);

        var triggered = new List<GlobalHotkeyAction>();
        service.HotkeyTriggered += action => triggered.Add(action);

        // F8 pressed at t=5000ms
        keyStates[(int)NativeMethods.VK_F8] = unchecked((short)0x8000);
        service.PollKeyStates();

        // F9 pressed 50ms later at t=5050ms
        nowMs = 5050;
        keyStates[(int)NativeMethods.VK_F9] = unchecked((short)0x8000);
        service.PollKeyStates();

        // F10 pressed 20ms later via WH_KEYBOARD_LL at t=5070ms
        nowMs = 5070;
        Assert.True(service.HandleLowLevelKeyDown(NativeMethods.VK_F10));

        Assert.Equal(
            new[]
            {
                GlobalHotkeyAction.ToggleEngine,
                GlobalHotkeyAction.SelectRoi,
                GlobalHotkeyAction.ToggleOverlay
            },
            triggered);
    }

    [Fact]
    public void ProfileHotkeys_ExactModifierMatchAndSharedDebounceAcrossAllThreeLayers()
    {
        long nowMs = 2000;
        var keyStates = new Dictionary<int, short>();

        using var service = new GlobalHotkeyService(
            vk => keyStates.TryGetValue(vk, out var state) ? state : (short)0,
            () => nowMs,
            FrequencyMs,
            debounceMs: 250);

        service.SetProfileHotkeys(new[]
        {
            ("prof-alt1", (uint)NativeMethods.MOD_ALT, 0x31u),    // Alt+1 (ID 9100)
            ("prof-num1", 0u, 0x61u)                               // Numpad1 (ID 9101)
        });

        var triggeredProfiles = new List<string>();
        service.ProfileHotkeyTriggered += id => triggeredProfiles.Add(id);

        // Pressing '1' WITHOUT Alt must NOT trigger Alt+1
        keyStates[0x31] = unchecked((short)0x8000);
        service.PollKeyStates();
        Assert.Empty(triggeredProfiles);

        // Pressing Alt+Shift+1 (extra modifier) must NOT trigger Alt+1
        keyStates[(int)NativeMethods.VK_MENU] = unchecked((short)0x8000);
        keyStates[(int)NativeMethods.VK_SHIFT] = unchecked((short)0x8000);
        service.PollKeyStates();
        Assert.Empty(triggeredProfiles);

        // Releasing Shift so exact Alt+1 is held -> triggers via Layer 3 polling
        keyStates[(int)NativeMethods.VK_SHIFT] = 0;
        service.PollKeyStates();
        Assert.Single(triggeredProfiles);
        Assert.Equal("prof-alt1", triggeredProfiles[0]);

        // Layer 1 (WM_HOTKEY 9100) & Layer 2 (WH_KEYBOARD_LL) within 250ms are debounced
        nowMs = 2100;
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdProfileBase));
        Assert.False(service.HandleLowLevelKeyDown(0x31));
        Assert.Single(triggeredProfiles);

        // After 250ms, Layer 2 triggers again
        nowMs = 2260;
        Assert.True(service.HandleLowLevelKeyDown(0x31));
        Assert.Equal(2, triggeredProfiles.Count);
        Assert.Equal("prof-alt1", triggeredProfiles[1]);

        // Distinct profile hotkey (Numpad1, ID 9101) triggers independently via Layer 1
        Assert.True(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdProfileBase + 1));
        Assert.Equal(3, triggeredProfiles.Count);
        Assert.Equal("prof-num1", triggeredProfiles[2]);

        // Replacing profile hotkeys clears old bindings
        service.SetProfileHotkeys(Array.Empty<(string, uint, uint)>());
        Assert.False(service.TryHandleWmHotkey(GlobalHotkeyService.HotkeyIdProfileBase));
    }
}
